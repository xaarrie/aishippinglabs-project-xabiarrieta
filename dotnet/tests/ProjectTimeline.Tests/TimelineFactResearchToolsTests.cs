using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises research tool binding, bounded evidence accounting and final validation without a model.</summary>
public sealed class TimelineFactResearchToolsTests
{
    /// <summary>Builds a run scoped to the fixture owner and timeline with optional limits and cancellation.</summary>
    private static Task<TimelineFactInformationTools> Tools(TimelineFactReviewFixture f,
        TimelineFactResearchOptions? options = null, CancellationToken ct = default) =>
        TimelineFactInformationTools.CreateAsync(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false, options, ct);

    /// <summary>Checks the public standalone function list and returns its sole registered search tool.</summary>
    private static AIFunction S1SearchFunction(TimelineFactInformationTools tools)
    {
        var property = typeof(TimelineFactInformationTools).GetProperty("SearchFunctions", BindingFlags.Instance | BindingFlags.Public);
        Assert.True(property is not null, "TimelineFactInformationTools must expose public SearchFunctions.");
        var functions = Assert.IsAssignableFrom<IEnumerable<AIFunction>>(property!.GetValue(tools));
        var function = Assert.Single(functions);
        Assert.Equal("search_accepted_facts", function.Name);
        return function;
    }

    /// <summary>Invokes the SDK function with the model-facing argument names and without a default limit override.</summary>
    private static async Task<JsonElement> S1Invoke(AIFunction function, string query, int? limit = null)
    {
        var arguments = new AIFunctionArguments { ["query"] = query };
        if (limit.HasValue) arguments["limit"] = limit.Value;
        return Assert.IsType<JsonElement>(await function.InvokeAsync(arguments));
    }

    /// <summary>Requires the minimal budget marker with no previously emitted fact identity.</summary>
    private static void S1AssertDenied(JsonElement result, Guid factId)
    {
        var text = result.GetRawText();
        Assert.DoesNotContain(factId.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("{\"Status\":\"BudgetExceeded\"}", text);
    }

    /// <summary>Standalone search exposes separate context evidence anchored to an accepted fact without hidden provenance.</summary>
    [Fact]
    public async Task S1_context_standalone_emits_separate_validated_source_context()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f);
        var function = S1SearchFunction(tools);
        Assert.DoesNotContain(function.JsonSchema.GetProperty("properties").EnumerateObject(),
            property => property.Name.Contains("entry", StringComparison.OrdinalIgnoreCase));
        var payload = await S1Invoke(function, "alice");
        Assert.Equal(fact.Id, Assert.Single(payload.GetProperty("Results")[0].GetProperty("Facts").EnumerateArray()).GetProperty("Id").GetGuid());
        var wire = Assert.Single(payload.GetProperty("Contexts").EnumerateArray());
        Assert.Empty(payload.GetProperty("OmittedEntryIds").EnumerateArray());
        var ledger = await tools.ValidateLedgerAsync();
        var context = Assert.Single(ledger.Contexts);
        Assert.Equal(new[] { "EvidenceId", "EntryNumber", "AnchorFactIds", "Text", "Truncated", "EvidenceKind" }, wire.EnumerateObject().Select(x => x.Name));
        Assert.Equal(context.EvidenceId, wire.GetProperty("EvidenceId").GetGuid());
        Assert.NotEqual(fact.Id, context.EvidenceId);
        Assert.Equal(f.Entry.Id, context.EntryId);
        Assert.Equal(f.Entry.EntryNumber, wire.GetProperty("EntryNumber").GetInt32());
        Assert.Equal(new[] { fact.Id }, wire.GetProperty("AnchorFactIds").EnumerateArray().Select(x => x.GetGuid()));
        Assert.Equal(new[] { fact.Id }, context.AnchorFactIds);
        Assert.Equal(context.Text, wire.GetProperty("Text").GetString());
        Assert.Equal(f.Entry.Title + "\n" + f.Entry.Content, context.Text);
        Assert.Equal(context.Truncated, wire.GetProperty("Truncated").GetBoolean());
        Assert.Equal("SeparateSourceEntryContextNotFactProof", wire.GetProperty("EvidenceKind").GetString());
        Assert.Equal(context.EvidenceKind, wire.GetProperty("EvidenceKind").GetString());
        foreach (var field in new[] { "AuthorId", "SourceFingerprint", "CreationReviewId", "ExtractionJobId" })
            Assert.DoesNotContain(field, payload.GetRawText());
    }

    /// <summary>Rediscovery reuses the context identity but counts each serialized reply against the budget.</summary>
    [Fact]
    public async Task S1_context_rediscovery_reuses_emitted_context_and_counts_both_payloads()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f);
        var function = S1SearchFunction(tools);
        var first = await S1Invoke(function, "alice");
        var second = await S1Invoke(function, "delivery");
        Assert.Equal(fact.Id, Assert.Single(first.GetProperty("Results")[0].GetProperty("Facts").EnumerateArray()).GetProperty("Id").GetGuid());
        Assert.Equal(fact.Id, Assert.Single(second.GetProperty("Results")[0].GetProperty("Facts").EnumerateArray()).GetProperty("Id").GetGuid());
        var a = Assert.Single(first.GetProperty("Contexts").EnumerateArray());
        var b = Assert.Single(second.GetProperty("Contexts").EnumerateArray());
        Assert.Equal(a.GetProperty("EvidenceId").GetGuid(), b.GetProperty("EvidenceId").GetGuid());
        Assert.Equal(a.GetProperty("Text").GetString(), b.GetProperty("Text").GetString());
        Assert.Equal(a.GetProperty("AnchorFactIds").EnumerateArray().Select(x => x.GetGuid()),
            b.GetProperty("AnchorFactIds").EnumerateArray().Select(x => x.GetGuid()));
        var ledger = await tools.ValidateLedgerAsync();
        var context = Assert.Single(ledger.Contexts);
        Assert.Equal(a.GetProperty("EvidenceId").GetGuid(), context.EvidenceId);
        Assert.Equal(new[] { fact.Id }, context.AnchorFactIds);
        Assert.Equal(fact.Id, Assert.Single(ledger.Facts).Id);
        Assert.Equal(first.GetRawText().Length + second.GetRawText().Length, ledger.EmittedEvidenceChars);
    }

    /// <summary>When evidence cannot fit, the current contract emits a terminal budget marker rather than a partial ledger.</summary>
    [Fact]
    public async Task S1_context_budget_preserves_fact_and_explicitly_omits_unfittable_context()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        f.Entry.Content += new string('x', 4000); await f.Db.SaveChangesAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var probe = await Tools(f);
        var full = await S1Invoke(S1SearchFunction(probe), "alice");
        Assert.Single(full.GetProperty("Contexts").EnumerateArray());
        var omission = JsonSerializer.SerializeToElement(new
        {
            Status = "Partial", Results = full.GetProperty("Results"),
            RemainingSearchQueries = full.GetProperty("RemainingSearchQueries"), Truncated = true,
            Contexts = Array.Empty<object>(), OmittedEntryIds = new[] { fact.EntryId }
        });
        var budget = omission.GetRawText().Length;
        using var tools = await Tools(f, new(maxTotalSerializedToolEvidenceChars: budget));
        var payload = await S1Invoke(S1SearchFunction(tools), "alice");
        S1AssertDenied(payload, fact.Id);
        Assert.InRange(payload.GetRawText().Length, 1, budget);
        var error = await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync());
        Assert.Equal("BudgetExceeded", error.Code);
    }

    /// <summary>A previously emitted context cannot be validated after its source content changes.</summary>
    [Fact]
    public async Task S1_context_source_mutation_invalidates_emitted_context()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f);
        var payload = await S1Invoke(S1SearchFunction(tools), "alice");
        var emittedId = Assert.Single(payload.GetProperty("Contexts").EnumerateArray()).GetProperty("EvidenceId").GetGuid();
        Assert.Equal(emittedId, Assert.Single((await tools.ValidateLedgerAsync()).Contexts).EvidenceId);
        await using (var raw = f.Unguarded())
        {
            (await raw.Set<TimelineEntry>().SingleAsync()).Content += " changed";
            await raw.SaveChangesAsync();
        }
        var error = await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync());
        Assert.Contains(error.Code, new[] { "SourceContextUnavailable", "EvidenceChanged", "FactRevisionChanged" });
    }

    /// <summary>A terminal marker fits only when its serialized length fits the same remaining budget as evidence.</summary>
    [Fact]
    public async Task S1_context_evidence_and_terminal_control_share_exact_boundary()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var probe = await Tools(f, new(maxToolCalls: 1));
        var probeFunction = S1SearchFunction(probe);
        var success = await S1Invoke(probeFunction, "alice");
        Assert.Single(success.GetProperty("Contexts").EnumerateArray());
        var control = await S1Invoke(probeFunction, "alice");
        Assert.Equal("BudgetExceeded", control.GetProperty("Status").GetString());
        // Measure both wire replies to test the exact shared budget and one character below it.
        var successLength = success.GetRawText().Length;
        var controlLength = control.GetRawText().Length;
        foreach (var delta in new[] { -1, 0 })
        {
            using var tools = await Tools(f, new(maxToolCalls: 1,
                maxTotalSerializedToolEvidenceChars: successLength + controlLength + delta));
            var function = S1SearchFunction(tools);
            var actual = await S1Invoke(function, "alice");
            Assert.Equal(successLength, actual.GetRawText().Length);
            var wire = Assert.Single(actual.GetProperty("Contexts").EnumerateArray());
            var snapshot = await tools.ValidateLedgerAsync();
            Assert.Equal(fact.Id, Assert.Single(snapshot.Facts).Id);
            Assert.Equal(wire.GetProperty("EvidenceId").GetGuid(), Assert.Single(snapshot.Contexts).EvidenceId);
            Assert.Equal(actual.GetRawText().Length, snapshot.EmittedEvidenceChars);
            if (delta == 0)
            {
                var denial = await S1Invoke(function, "alice");
                Assert.Equal("BudgetExceeded", denial.GetProperty("Status").GetString());
                Assert.Equal(controlLength, denial.GetRawText().Length);
                Assert.Equal(successLength + controlLength, actual.GetRawText().Length + denial.GetRawText().Length);
                var error = await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync());
                Assert.Equal("BudgetExceeded", error.Code);
                Assert.Equal(wire.GetProperty("EvidenceId").GetGuid(), Assert.Single(snapshot.Contexts).EvidenceId);
            }
            else
            {
                var error = await Assert.ThrowsAsync<TimelineFactResearchException>(() => S1Invoke(function, "alice"));
                Assert.Equal("BudgetExceeded", error.Code);
                Assert.Same(error, await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync()));
                Assert.Equal(wire.GetProperty("EvidenceId").GetGuid(), Assert.Single(snapshot.Contexts).EvidenceId);
            }
        }
    }

    /// <summary>Standalone attempts are limited by the lower of the configuration and the four-call ceiling.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(20)]
    public async Task S1_direct_search_attempts_respect_configured_and_four_call_caps(int configured)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f, new(maxToolCalls: configured));
        var function = S1SearchFunction(tools);
        Assert.Equal(new[] { "search_facts_batch", "fetch_source_entry" }, tools.Functions.Select(x => x.Name));
        var allowed = Math.Min(4, configured);
        for (var i = 0; i < allowed; i++)
        {
            var result = await S1Invoke(function, "alice", i == 0 ? null : 10);
            Assert.Contains(fact.Id.ToString(), result.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
        var ledger = await tools.ValidateLedgerAsync();
        Assert.Equal(fact.Id, Assert.Single(ledger.Facts).Id);
        Assert.Equal(fact.EntryId, Assert.Single(ledger.Contexts).EntryId);
        S1AssertDenied(await S1Invoke(function, "alice"), fact.Id);
        Assert.Equal("BudgetExceeded", (await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync())).Code);
        Assert.Equal(fact.Id, Assert.Single(ledger.Facts).Id);
    }

    /// <summary>Attempt accounting occurs before SDK binding can reject malformed arguments.</summary>
    [Fact]
    public async Task S1_direct_malformed_binding_debits_an_attempt_before_binding()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f);
        var function = S1SearchFunction(tools);
        var error = await Record.ExceptionAsync(async () => await function.InvokeAsync(new AIFunctionArguments()));
        Assert.NotNull(error);
        for (var i = 0; i < 3; i++)
        {
            var result = await S1Invoke(function, "alice");
            Assert.Contains(fact.Id.ToString(), result.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
        var snapshot = await tools.ValidateLedgerAsync();
        S1AssertDenied(await S1Invoke(function, "alice"), fact.Id);
        Assert.Equal("BudgetExceeded", (await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync())).Code);
        Assert.Equal(fact.Id, Assert.Single(snapshot.Facts).Id);
    }

    /// <summary>Parallel callers share one serialized attempt budget and can admit at most four searches.</summary>
    [Fact]
    public async Task S1_direct_parallel_searches_are_serialized_and_admit_only_four()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f);
        var function = S1SearchFunction(tools);
        var gate = (SemaphoreSlim)typeof(TimelineFactInformationTools)
            .GetField("gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tools)!;
        await gate.WaitAsync();
        Task<JsonElement>[] calls;
        try
        {
            calls = Enumerable.Range(0, 5).Select(_ => S1Invoke(function, "alice")).ToArray();
            Assert.All(calls, call => Assert.False(call.IsCompleted));
        }
        finally { gate.Release(); }
        var results = await Task.WhenAll(calls);
        var admitted = results.Where(x => x.GetRawText().Contains(fact.Id.ToString(), StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.Equal(4, admitted.Length);
        var denied = Assert.Single(results, x => !x.GetRawText().Contains(fact.Id.ToString(), StringComparison.OrdinalIgnoreCase));
        S1AssertDenied(denied, fact.Id);
        Assert.All(admitted, result => Assert.Equal(fact.Id, result.GetProperty("Results")[0].GetProperty("Facts")[0].GetProperty("Id").GetGuid()));
        Assert.Equal("BudgetExceeded", (await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync())).Code);
    }

    /// <summary>Once standalone search selects the run mode, neither legacy tool can execute.</summary>
    [Theory]
    [InlineData("batch")]
    [InlineData("fetch")]
    public async Task S1_direct_search_mode_rejects_legacy_functions(string legacy)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f);
        await S1Invoke(S1SearchFunction(tools), "alice");
        var function = tools.Functions[legacy == "batch" ? 0 : 1];
        var args = legacy == "batch"
            ? new AIFunctionArguments { ["queries"] = new[] { "alice" } }
            : new AIFunctionArguments { ["entryIds"] = new[] { fact.EntryId } };
        Assert.NotNull(await Record.ExceptionAsync(async () => await function.InvokeAsync(args)));
    }

    /// <summary>Completing a legacy batch prevents switching the same run to standalone search.</summary>
    [Fact]
    public async Task S1_direct_search_mode_cannot_follow_legacy_batch()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f);
        var function = S1SearchFunction(tools);
        await tools.Functions[0].InvokeAsync(new AIFunctionArguments { ["queries"] = new[] { "alice" } });
        Assert.NotNull(await Record.ExceptionAsync(async () => await S1Invoke(function, "alice")));
    }

    /// <summary>Only the first denial returns a marker; later calls remain fatal and cannot mutate a captured snapshot.</summary>
    [Fact]
    public async Task S1_control_second_denial_is_fatal_and_does_not_rewrite_a_snapshot()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f, new(maxToolCalls: 1));
        var function = S1SearchFunction(tools);
        var result = await S1Invoke(function, "alice");
        var before = await tools.ValidateLedgerAsync();
        Assert.Equal(fact.Id, Assert.Single(before.Facts).Id);
        Assert.Equal(result.GetRawText().Length, before.EmittedEvidenceChars);
        Assert.Equal(1, before.ToolCalls);

        var denial = await S1Invoke(function, "alice");
        Assert.Equal("BudgetExceeded", denial.GetProperty("Status").GetString());
        S1AssertDenied(denial, fact.Id);
        var after = await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync());
        Assert.Equal("BudgetExceeded", after.Code);
        Assert.Equal(1, before.SearchQueries);
        Assert.Equal(1, before.ToolCalls);

        var fatal = await Assert.ThrowsAsync<TimelineFactResearchException>(() => S1Invoke(function, "alice"));
        Assert.Equal("BudgetExceeded", fatal.Code);
        Assert.Same(fatal, await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync()));
        Assert.Equal(1, before.ToolCalls);
        Assert.Equal(fact.Id, Assert.Single(before.Facts).Id);
        Assert.Equal(result.GetRawText().Length, before.EmittedEvidenceChars);
    }

    /// <summary>Insufficient space for the terminal marker fails closed even with no fact payload.</summary>
    [Fact]
    public async Task S1_control_that_cannot_fit_is_fatal_even_with_no_facts()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        using var tools = await Tools(f, new(maxTotalSerializedToolEvidenceChars: 1));
        var function = S1SearchFunction(tools);
        var fatal = await Assert.ThrowsAsync<TimelineFactResearchException>(() => S1Invoke(function, "alice"));
        Assert.Equal("BudgetExceeded", fatal.Code);
        Assert.Same(fatal, await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync()));
    }

    /// <summary>Checks that the same character budget admits the control at its exact size and rejects one character less.</summary>
    [Fact]
    public async Task S1_control_shares_total_budget_at_exact_and_one_below_boundaries()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var probe = await Tools(f, new(maxToolCalls: 1));
        var probeFunction = S1SearchFunction(probe);
        var success = await S1Invoke(probeFunction, "alice");
        var denial = await S1Invoke(probeFunction, "alice");
        Assert.Equal("BudgetExceeded", denial.GetProperty("Status").GetString());
        var successLength = success.GetRawText().Length;
        var denialLength = denial.GetRawText().Length;
        Assert.Contains(fact.Id.ToString(), success.GetRawText(), StringComparison.OrdinalIgnoreCase);

        using var below = await Tools(f, new(maxToolCalls: 1,
            maxTotalSerializedToolEvidenceChars: successLength + denialLength - 1));
        var belowFunction = S1SearchFunction(below);
        var belowSuccess = await S1Invoke(belowFunction, "alice");
        Assert.Equal(successLength, belowSuccess.GetRawText().Length);
        Assert.Contains(fact.Id.ToString(), belowSuccess.GetRawText(), StringComparison.OrdinalIgnoreCase);
        var snapshot = await below.ValidateLedgerAsync();
        Assert.Equal(successLength, snapshot.EmittedEvidenceChars);
        var fatal = await Assert.ThrowsAsync<TimelineFactResearchException>(() => S1Invoke(belowFunction, "alice"));
        Assert.Equal("BudgetExceeded", fatal.Code);
        Assert.Same(fatal, await Assert.ThrowsAsync<TimelineFactResearchException>(() => below.ValidateLedgerAsync()));
        Assert.Equal(fact.Id, Assert.Single(snapshot.Facts).Id);

        using var exact = await Tools(f, new(maxToolCalls: 1,
            maxTotalSerializedToolEvidenceChars: successLength + denialLength));
        var exactFunction = S1SearchFunction(exact);
        var exactSuccess = await S1Invoke(exactFunction, "alice");
        Assert.Equal(successLength, exactSuccess.GetRawText().Length);
        Assert.Contains(fact.Id.ToString(), exactSuccess.GetRawText(), StringComparison.OrdinalIgnoreCase);
        var ledger = await exact.ValidateLedgerAsync();
        Assert.Equal(fact.Id, Assert.Single(ledger.Facts).Id);
        Assert.Equal(successLength, ledger.EmittedEvidenceChars);
        Assert.Equal(1, ledger.ToolCalls);
        Assert.Equal(denial.GetRawText(), (await S1Invoke(exactFunction, "alice")).GetRawText());
        Assert.Equal("BudgetExceeded", (await Assert.ThrowsAsync<TimelineFactResearchException>(() => exact.ValidateLedgerAsync())).Code);
        Assert.Equal(successLength, ledger.EmittedEvidenceChars); // Immutable snapshot excludes the control.
    }

    /// <summary>Evidence exhaustion and call exhaustion both make the same run terminal.</summary>
    [Fact]
    public async Task S1_control_is_terminal_across_budget_and_call_limit_reasons()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var denialLength = JsonSerializer.SerializeToElement(new { Status = "BudgetExceeded" }).GetRawText().Length;
        var emptyEnvelopeLength = JsonSerializer.SerializeToElement(new
        {
            Status = "Available", Results = Array.Empty<object>(), RemainingSearchQueries = (int?)null, Truncated = false
        }).GetRawText().Length;
        Assert.True(denialLength < emptyEnvelopeLength);
        using var tools = await Tools(f, new(maxToolCalls: 1, maxTotalSerializedToolEvidenceChars: denialLength));
        var function = S1SearchFunction(tools);
        var denial = await S1Invoke(function, "alice");
        Assert.Equal("BudgetExceeded", denial.GetProperty("Status").GetString());
        Assert.Equal(denialLength, denial.GetRawText().Length);
        Assert.Single(denial.EnumerateObject()); // Empty evidence is not proof of absence.
        var fatal = await Assert.ThrowsAsync<TimelineFactResearchException>(() => S1Invoke(function, "alice"));
        Assert.Equal("BudgetExceeded", fatal.Code);
        Assert.Same(fatal, await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync()));
    }

    /// <summary>Even unsuccessful standalone binding selects standalone mode and rules out legacy calls.</summary>
    [Fact]
    public async Task S1_control_malformed_binding_alone_selects_standalone_mode()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        using var tools = await Tools(f);
        var function = S1SearchFunction(tools);
        Assert.NotNull(await Record.ExceptionAsync(async () => await function.InvokeAsync(new AIFunctionArguments())));
        var ledger = await tools.ValidateLedgerAsync();
        Assert.Empty(ledger.Facts); // No successful search and no claim of absence.
        Assert.Empty(ledger.Contexts);
        Assert.Equal(0, ledger.EmittedEvidenceChars);
        Assert.Equal(0, ledger.SearchQueries);
        Assert.Equal(1, ledger.ToolCalls);
    }

    /// <summary>Tool metadata describes the effective configured limits rather than outdated hard-coded caps.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tool_descriptions_advertise_effective_limits_not_obsolete_context_caps(bool reduced)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var limits = reduced ? new TimelineFactResearchOptions(maxDistinctFacts: 7, maxHitsPerSearch: 4) : new();
        using var tools = await Tools(f, limits);
        Assert.Contains("no expression count ceiling", tools.Functions[0].Description);
        Assert.Contains($"at most {limits.MaxHitsPerSearch} hits per query", tools.Functions[0].Description);
        Assert.Contains("complete distinct entryIds", tools.Functions[1].Description);
        Assert.Contains("Duplicate source EntryIds are normalized", tools.Functions[1].Description);
        Assert.Contains("remaining global output/time budgets", tools.Functions[1].Description);
        Assert.Equal(limits.MaxDistinctFacts, limits.MaxSourceContexts);
        Assert.Equal(limits.MaxTotalSerializedToolEvidenceChars, limits.MaxCharsPerContext);
        Assert.Equal(limits.MaxTotalSerializedToolEvidenceChars, limits.MaxTotalSourceContextChars);
    }

    /// <summary>The wire contract hides internal provenance and restricts entry IDs to facts while the ledger retains identity for validation.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Model_wire_exposes_entryId_only_on_facts_and_ledger_retains_hidden_provenance(bool source)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f);
        var batch = await tools.search_facts_batch(["alice"]);
        var payload = await tools.fetch_source_entry([fact.EntryId]);
        var json = (source ? payload : batch).GetRawText();
        foreach (var field in new[] { "SourceFingerprint", "AuthorId", "CreationReviewId", "ExtractionJobId" })
            Assert.DoesNotContain(field, json);
        Assert.DoesNotContain(fact.SourceFingerprint, json);
        var ledger = await tools.ValidateLedgerAsync();
        var original = Assert.Single(ledger.Facts);
        Assert.Equal(fact.Id, original.Id); Assert.Equal(fact.EntryId, original.EntryId);
        Assert.Equal(fact.SourceFingerprint, original.SourceFingerprint);
        Assert.NotNull(fact.CreationReviewId);
        Assert.Equal(fact.CreationReviewId, original.CreationReviewId);
        Assert.Equal(fact.ExtractionJobId, original.ExtractionJobId);
        if (source)
        {
            var wire = Assert.Single(payload.GetProperty("Contexts").EnumerateArray());
            var context = Assert.Single(ledger.Contexts);
            Assert.Equal(new[] { "EvidenceId", "EntryNumber", "AnchorFactIds", "Text", "Truncated", "EvidenceKind" }, wire.EnumerateObject().Select(x => x.Name));
            Assert.Equal(context.EvidenceId, wire.GetProperty("EvidenceId").GetGuid());
            Assert.NotEqual(fact.Id, context.EvidenceId);
            Assert.Equal(f.Entry.EntryNumber, wire.GetProperty("EntryNumber").GetInt32());
            Assert.Equal(fact.Id, wire.GetProperty("AnchorFactIds")[0].GetGuid());
            Assert.Equal(context.Text, wire.GetProperty("Text").GetString());
            Assert.Equal(context.Truncated, wire.GetProperty("Truncated").GetBoolean());
            Assert.Equal(context.EvidenceKind, wire.GetProperty("EvidenceKind").GetString());
            Assert.Equal(f.Entry.Id, context.EntryId); Assert.Equal(f.Actor.Id, context.AuthorId);
            Assert.Equal(fact.SourceFingerprint, context.SourceFingerprint);
        }
        else
        {
            var wire = Assert.Single(batch.GetProperty("Results")[0].GetProperty("Facts").EnumerateArray());
            Assert.Equal(new[] { "Id", "EntryId", "EntryNumber", "Claim", "EntityKey", "EntityType", "SourceQuote", "SourceKind", "ClarificationEvidence" }, wire.EnumerateObject().Select(x => x.Name));
            Assert.Equal(original.Id, wire.GetProperty("Id").GetGuid());
            Assert.Equal(original.EntryId, wire.GetProperty("EntryId").GetGuid());
            Assert.Equal(original.Claim, wire.GetProperty("Claim").GetString());
            Assert.Equal(original.EntityKey, wire.GetProperty("EntityKey").GetString());
            Assert.Equal(original.EntityType, wire.GetProperty("EntityType").GetString());
            Assert.Equal(original.SourceQuote, wire.GetProperty("SourceQuote").GetString());
            Assert.Equal(original.SourceKind, wire.GetProperty("SourceKind").GetString());
            Assert.Equal(original.ClarificationEvidence, wire.GetProperty("ClarificationEvidence").GetString());
        }
    }

    /// <summary>Lexical match outranks recency, and the relational query translates with bounded ranking and projection.</summary>
    [Fact]
    public async Task Ranking_prefers_matched_terms_over_entry_recency_and_translates_to_bounded_SQL()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var older = await f.AcceptAsync("Alice owns delivery.", "alice-delivery");
        await f.NewSourceAsync();
        await f.AcceptAsync("Bob owns testing.", "bob");
        using var tools = await Tools(f);
        var payload = await tools.search_facts_batch(["alice delivery testing"]);
        Assert.Equal(older.Id, payload.GetProperty("Results")[0].GetProperty("Facts")[0].GetProperty("Id").GetGuid());
        using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseNpgsql("Host=localhost;Database=offline_translation_only", o => o.UseVector()).Options);
        var search = new TimelineFactInformationSearch(db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false);
        var query = (IQueryable<TimelineFactSearchHit>)typeof(TimelineFactInformationSearch)
            .GetMethod("ResearchQuery", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(search, [new[] { "alice", "delivery" }, 10])!;
        var sql = query.ToQueryString();
        Assert.Contains("@@", sql); Assert.Contains("ts_rank(", sql);
        Assert.Contains("LIMIT", sql); Assert.Contains("ORDER BY", sql);
        Assert.DoesNotContain("\"Content\"", sql); Assert.DoesNotContain("Embedding", sql);
    }

    /// <summary>Evidence is withheld when source, fact, review, revision or access changes after retrieval.</summary>
    [Theory]
    [InlineData("entry")]
    [InlineData("invalid")]
    [InlineData("pending")]
    [InlineData("revision")]
    [InlineData("revoked")]
    public async Task Current_mutations_prevent_final_evidence_release(string mutation)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f);
        await tools.search_facts_batch(["alice"]);
        await tools.fetch_source_entry([fact.EntryId]);
        await using (var raw = f.Unguarded())
        {
            if (mutation == "entry") (await raw.Set<TimelineEntry>().SingleAsync()).Content = "PRIVATE_CHANGED_BODY";
            if (mutation == "invalid") (await raw.Set<TimelineFact>().SingleAsync()).Valid = false;
            if (mutation == "pending") (await raw.Set<TimelineFactProposal>().SingleAsync()).Status = "Pending";
            if (mutation == "revision") (await raw.Set<Timeline>().SingleAsync()).FactRevision++;
            if (mutation == "revoked") (await raw.Set<User>().SingleAsync()).IsActive = false;
            await raw.SaveChangesAsync();
        }
        var error = await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync());
        Assert.Equal(mutation switch { "entry" => "SourceContextUnavailable", "revision" => "FactRevisionChanged", "revoked" => "AccessDenied", _ => "EvidenceChanged" }, error.Code);
        Assert.DoesNotContain("PRIVATE", error.Message);
    }

    /// <summary>A clarification quote derives its proof from the review answer, not from the raw source entry.</summary>
    [Fact]
    public async Task Clarification_quote_is_review_answer_evidence_not_raw_entry_proof()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var service = new TimelineFactService(f.Db);
        var proposal = await service.PrepareAsync(f.Scope, f.Actor.Id, false, 0,
            new([new("Carol approved", "carol", "Person", "Carol approved", "Clarification")], [], [new("Who approved?", "Carol approved")]));
        await service.AcceptAsync(f.Scope, proposal.Id, f.Actor.Id, false);
        using var tools = await Tools(f);
        var result = await tools.search_facts_batch(["carol"]);
        var fact = result.GetProperty("Results")[0].GetProperty("Facts")[0];
        Assert.Equal("Clarification", fact.GetProperty("SourceKind").GetString());
        Assert.Contains("Carol approved", fact.GetProperty("ClarificationEvidence").GetString());
        var context = (await tools.fetch_source_entry([fact.GetProperty("EntryId").GetGuid()])).GetProperty("Contexts")[0];
        Assert.DoesNotContain("Carol approved", context.GetProperty("Text").GetString());
        Assert.Equal("SeparateSourceEntryContextNotFactProof", context.GetProperty("EvidenceKind").GetString());
        Assert.Single((await tools.ValidateLedgerAsync()).Contexts);
    }

    /// <summary>Invalid facts and facts with pending or foreign provenance cannot enter the emitted evidence ledger.</summary>
    [Theory]
    [InlineData("invalid")]
    [InlineData("pending")]
    [InlineData("foreignSource")]
    [InlineData("foreignReview")]
    public async Task Ineligible_or_foreign_facts_never_enter_the_ledger(string change)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        await using (var raw = f.Unguarded())
        {
            var current = await raw.Set<TimelineFact>().SingleAsync();
            var review = await raw.Set<TimelineFactProposal>().SingleAsync();
            var foreignProject = new Project { Code = "FOREIGN", Name = "Other", OwnerId = f.Actor.Id };
            var foreignTimeline = new Timeline { Code = "FOREIGN", Name = "Other", ProjectId = foreignProject.Id };
            var foreignEntry = new TimelineEntry { TimelineId = foreignTimeline.Id, AuthorId = f.Actor.Id, Content = "PRIVATE_SENTINEL" };
            raw.AddRange(foreignProject, foreignTimeline, foreignEntry);
            if (change == "invalid") current.Valid = false;
            if (change == "pending") review.Status = "Pending";
            if (change == "foreignSource") current.EntryId = foreignEntry.Id;
            if (change == "foreignReview") review.EntryId = foreignEntry.Id;
            await raw.SaveChangesAsync();
        }
        using var tools = await Tools(f);
        Assert.Empty((await tools.search_facts_batch(["alice"])).GetProperty("Results")[0].GetProperty("Facts").EnumerateArray());
        Assert.Empty((await tools.ValidateLedgerAsync()).Facts);
    }

    /// <summary>Truncated results still permit the source phase, and captured ledger snapshots cannot be mutated.</summary>
    [Fact]
    public async Task Hit_cap_marks_partial_but_still_allows_fetch_and_immutable_ledger_snapshots()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        await f.AcceptAsync("Bob owns testing.", "bob");
        using var tools = await Tools(f, new(maxHitsPerSearch: 1));
        var payload = await tools.search_facts_batch(["owns"]);
        Assert.True(payload.GetProperty("Truncated").GetBoolean());
        var id = payload.GetProperty("Results")[0].GetProperty("Facts")[0].GetProperty("EntryId").GetGuid();
        await tools.fetch_source_entry([id]);
        var snapshot = await tools.ValidateLedgerAsync();
        Assert.Single(snapshot.Facts); Assert.Single(snapshot.Contexts);
        await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.fetch_source_entry([id]));
        Assert.Equal(2, snapshot.ToolCalls); // A returned immutable snapshot is never rewritten.
        await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync());
    }

    /// <summary>A failed SDK argument bind spends the phase attempt and cannot be retried.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Malformed_SDK_binding_consumes_phase_before_binding_and_forbids_retries(bool source)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f);
        if (source) await tools.search_facts_batch(["alice"]);
        var function = tools.Functions[source ? 1 : 0];
        var error = await Assert.ThrowsAsync<TimelineFactResearchException>(async () =>
            await function.InvokeAsync(source ? new AIFunctionArguments { ["entryIds"] = new[] { "PRIVATE_not_a_guid" } } : new AIFunctionArguments()));
        Assert.Equal("EvidenceReadFailed", error.Code); Assert.DoesNotContain("PRIVATE", error.Message);
        Assert.NotNull(error.InnerException);
        var retry = await Assert.ThrowsAsync<TimelineFactResearchException>(async () => await function.InvokeAsync(source
            ? new AIFunctionArguments { ["entryIds"] = new[] { fact.EntryId } } : new AIFunctionArguments { ["queries"] = new[] { "alice" } }));
        Assert.Equal(error.Code, retry.Code);
        Assert.Equal(error.Code, (await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync())).Code);
    }

    /// <summary>Duplicates do not hide malformed trailing source IDs from validation or preserve a retry.</summary>
    [Theory]
    [InlineData("sdk-array")]
    [InlineData("sdk-list")]
    [InlineData("sdk-json")]
    public async Task Malformed_source_tail_after_duplicates_is_not_filtered_and_consumes_phase(string binding)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f, new(maxDistinctFacts: 3));
        await tools.search_facts_batch(["alice"]);
        var id = fact.EntryId.ToString();
        var ids = new[] { id, id, id, id, "PRIVATE_INVALID_GUID" }; // Invalid tail is beyond the raw-count cap.
        var args = new AIFunctionArguments { ["entryIds"] = binding switch
        { "sdk-list" => ids.ToList(), "sdk-json" => JsonSerializer.SerializeToElement(ids), _ => ids } };
        var error = await Assert.ThrowsAsync<TimelineFactResearchException>(async () => await tools.Functions[1].InvokeAsync(args));
        Assert.Equal("EvidenceReadFailed", error.Code);
        Assert.DoesNotContain("PRIVATE", error.Message);
        Assert.Equal(error.Code, (await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.fetch_source_entry([fact.EntryId]))).Code);
        Assert.Equal(error.Code, (await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync())).Code);
    }

    /// <summary>A malformed or oversized expression terminates the legacy batch phase rather than allowing a corrected retry.</summary>
    [Theory]
    [InlineData("!?")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("oversized")]
    public async Task Invalid_expression_is_fatal_and_cannot_earn_a_second_batch(string? query)
    {
        if (query == "oversized") query = new string('x', 301);
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        using var tools = await Tools(f);
        var error = await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.search_facts_batch([query!]));
        Assert.Equal("InvalidQuery", error.Code);
        Assert.IsAssignableFrom<ArgumentException>(error.InnerException);
        await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.search_facts_batch(["alice"]));
        await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync());
    }

    /// <summary>Tools recheck current role, participant access and timeline scope instead of retaining old authority.</summary>
    [Fact]
    public async Task Current_admin_role_project_access_and_timeline_ownership_are_not_captured_authority()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        var role = new UserRole { RoleName = "Admin" };
        var user = new User { Email = "research-admin@example.test", PasswordHash = "test", IDUserRole = role.Id, UserRole = role };
        f.Db.AddRange(role, user); await f.Db.SaveChangesAsync();
        using var tools = await TimelineFactInformationTools.CreateAsync(f.Db, new(f.Project.Id, f.Timeline.Id), user.Id, true);
        await tools.search_facts_batch(["alice"]);
        role.RoleName = "User"; await f.Db.SaveChangesAsync();
        Assert.Equal("AccessDenied", (await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync())).Code);
        await Assert.ThrowsAsync<TimelineFactResearchException>(() => TimelineFactInformationTools.CreateAsync(f.Db, new(f.Project.Id, f.Timeline.Id), user.Id, true));
        using var owner = await Tools(f);
        await owner.search_facts_batch(["alice"]);
        await using (var raw = f.Unguarded())
        {
            (await raw.Set<Timeline>().SingleAsync()).ProjectId = Guid.NewGuid();
            await raw.SaveChangesAsync();
        }
        Assert.Equal("ScopeUnavailable", (await Assert.ThrowsAsync<TimelineFactResearchException>(() => owner.ValidateLedgerAsync())).Code);
    }

    /// <summary>Options validate server bounds at construction and derive context metadata from those limits.</summary>
    [Fact]
    public void Options_are_immutable_validated_server_bounds_with_derived_context_metadata()
    {
        var options = new TimelineFactResearchOptions();
        Assert.Equal((20, 20, 40, 10, 40, 32000, 32000, 32000, 1500),
            (options.MaxModelCalls, options.MaxToolCalls, options.MaxDistinctFacts, options.MaxHitsPerSearch,
                options.MaxSourceContexts, options.MaxCharsPerContext, options.MaxTotalSourceContextChars,
                options.MaxTotalSerializedToolEvidenceChars, options.MaxOutputTokens));
        Assert.Equal(4, options.MaxSearchQueries);
        Assert.Equal(2, new TimelineFactResearchOptions(maxToolCalls: 2).MaxSearchQueries);
        Assert.Equal(TimeSpan.FromSeconds(60), options.Deadline);
        Assert.All(typeof(TimelineFactResearchOptions).GetProperties(), p => Assert.Null(p.SetMethod));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TimelineFactResearchOptions(maxToolCalls: 21));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TimelineFactResearchOptions(maxDistinctFacts: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TimelineFactResearchOptions(maxTotalSerializedToolEvidenceChars: 32001));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TimelineFactResearchOptions(deadline: TimeSpan.FromSeconds(61)));
    }

    /// <summary>The standalone attempt ceiling does not shrink the legacy batch expression allowance.</summary>
    [Fact]
    public async Task Legacy_batch_keeps_more_than_four_search_expressions()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f, new(maxToolCalls: 2));
        var queries = new[] { "alice", "delivery", "owns", "alice owns", "alice delivery" };
        var payload = await tools.search_facts_batch(queries);
        Assert.Equal(queries, payload.GetProperty("Results").EnumerateArray().Select(x => x.GetProperty("Query").GetString()));
        await tools.fetch_source_entry([fact.EntryId]);
        Assert.Equal(queries.Length, (await tools.ValidateLedgerAsync()).SearchQueries);
    }

    /// <summary>Positive model-call budgets up to and including twenty are accepted.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(10)]
    [InlineData(20)]
    public void Model_call_budget_accepts_positive_values_through_twenty(int maxModelCalls) =>
        Assert.Equal(maxModelCalls, new TimelineFactResearchOptions(maxModelCalls: maxModelCalls).MaxModelCalls);

    /// <summary>Zero and the first value above the ceiling are rejected at options construction.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    public void Model_call_budget_rejects_values_outside_server_bounds(int maxModelCalls) =>
        Assert.Equal("maxModelCalls", Assert.Throws<ArgumentOutOfRangeException>(() => new TimelineFactResearchOptions(maxModelCalls: maxModelCalls)).ParamName);

    /// <summary>Search, source fetch and validation serialize while queued fetches retain their original bound arguments.</summary>
    [Theory]
    [InlineData("direct")]
    [InlineData("sdk-array")]
    [InlineData("sdk-list")]
    [InlineData("sdk-json")]
    public async Task Gate_serializes_search_fetch_binding_snapshots_and_final_validation(string binding)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var first = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var second = await f.AcceptAsync("Bob owns testing.", "bob");
        using var probe = new BlockingQuery();
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        await using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>(options)
            .EnableServiceProviderCaching(false).AddInterceptors(probe).Options);
        using var tools = await TimelineFactInformationTools.CreateAsync(db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false,
            new(maxDistinctFacts: 2));
        probe.Armed = true;
        var search = Task.Run(() => tools.search_facts_batch(["owns"]));
        Task<JsonElement>? fetch = null;
        try
        {
            Assert.True(await Task.Run(() => probe.Started.Wait(TimeSpan.FromSeconds(10))));
            var ids = new[] { second.EntryId, first.EntryId, second.EntryId, first.EntryId };
            var list = ids.ToList();
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(ids));
            fetch = binding == "direct" ? tools.fetch_source_entry(ids) : Invoke();

            // Exercise the SDK bind as well as the direct-call snapshot path.
            async Task<JsonElement> Invoke() => (JsonElement)(await tools.Functions[1].InvokeAsync(new AIFunctionArguments
                { ["entryIds"] = binding switch { "sdk-list" => list, "sdk-json" => json.RootElement, _ => ids } }))!;

            // Mutate or dispose the caller's inputs before the queued fetch can run.
            ids[1] = Guid.NewGuid();
            list[1] = Guid.NewGuid();
            json.Dispose();
            using var cts = new CancellationTokenSource();
            var cancelled = tools.fetch_source_entry([first.EntryId], cts.Token);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
            var validation = tools.ValidateLedgerAsync();
            Assert.False(fetch.IsCompleted); Assert.False(validation.IsCompleted);
            probe.Release.Set();
            var batchOutput = await search;
            var fetchOutput = await fetch;
            var ledger = await validation;
            Assert.Equal(2, ledger.Contexts.Length); Assert.Equal(3, ledger.ToolCalls);
            Assert.Equal(new[] { second.EntryId, first.EntryId }, fetchOutput.GetProperty("Contexts").EnumerateArray()
                .Select(x => ledger.Contexts.Single(c => c.EvidenceId == x.GetProperty("EvidenceId").GetGuid()).EntryId));
            Assert.Equal(batchOutput.GetRawText().Length + fetchOutput.GetRawText().Length, ledger.EmittedEvidenceChars);
            Assert.Equal(ledger.Contexts.Sum(x => x.Text.Length), ledger.SourceContextChars);
            Assert.Empty(db.ChangeTracker.Entries());
        }
        finally { probe.Release.Set(); await search; if (fetch is not null) await fetch; }
    }

    /// <summary>The gate preserves phase order: search can precede fetch but fetch cannot precede search.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_phase_calls_enforce_both_orderings(bool fetchFirst)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var probe = new BlockingQuery();
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        await using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>(options)
            .EnableServiceProviderCaching(false).AddInterceptors(probe).Options);
        using var tools = await TimelineFactInformationTools.CreateAsync(db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false);
        var operationGate = (SemaphoreSlim)typeof(TimelineFactInformationTools).GetField("gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tools)!;
        await operationGate.WaitAsync();
        var first = Record.ExceptionAsync(() => fetchFirst ? tools.fetch_source_entry([fact.EntryId]) : tools.search_facts_batch(["alice"]));
        var second = Record.ExceptionAsync(() => fetchFirst ? tools.search_facts_batch(["alice"]) : tools.fetch_source_entry([fact.EntryId]));
        Assert.False(first.IsCompleted); Assert.False(second.IsCompleted);
        operationGate.Release();
        try
        {
            if (fetchFirst)
            {
                Assert.IsType<TimelineFactResearchException>(await first);
                Assert.IsType<TimelineFactResearchException>(await second);
                await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync());
            }
            else { Assert.Null(await first); Assert.Null(await second); Assert.Equal(2, (await tools.ValidateLedgerAsync()).ToolCalls); }
        }
        finally { await first; await second; }
    }

    /// <summary>Two queued calls to the same legacy phase yield only one successful attempt.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_repeat_calls_allow_at_most_one_attempted_phase(bool source)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f);
        if (source) await tools.search_facts_batch(["alice"]);
        // Both queued attempts must address the same phase.
        Task<JsonElement> Invoke() => source ? tools.fetch_source_entry([fact.EntryId]) : tools.search_facts_batch(["alice"]);
        var operationGate = (SemaphoreSlim)typeof(TimelineFactInformationTools).GetField("gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tools)!;
        await operationGate.WaitAsync();
        var first = Record.ExceptionAsync(Invoke);
        var second = Record.ExceptionAsync(Invoke);
        Assert.False(first.IsCompleted); Assert.False(second.IsCompleted);
        operationGate.Release();
        var results = await Task.WhenAll(first, second);
        Assert.Single(results, x => x is null);
        Assert.Equal("InvalidResearchPhase", Assert.IsType<TimelineFactResearchException>(Assert.Single(results, x => x is not null)).Code);
        await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync());
    }

    /// <summary>The source phase remains mandatory for final validation even when the tool budget prevents it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Final_validation_requires_both_phases_and_lowered_tool_budget_cannot_skip_fetch(bool toolLimit)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await Tools(f, new(maxToolCalls: toolLimit ? 1 : 20));
        Assert.Equal("MissingResearchPhase", (await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync())).Code);
        await tools.search_facts_batch(["alice"]);
        Assert.Equal("MissingResearchPhase", (await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync())).Code);
        if (toolLimit)
        {
            Assert.Equal("ToolCallBudgetExhausted", (await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.fetch_source_entry([fact.EntryId]))).Code);
            await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync());
        }
        else { await tools.fetch_source_entry([fact.EntryId]); Assert.Single((await tools.ValidateLedgerAsync()).Contexts); }
    }

    /// <summary>Caller cancellation prevents both evidence retrieval and final release.</summary>
    [Fact]
    public async Task Cancelled_operation_never_releases_evidence()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        using var cts = new CancellationTokenSource();
        using var tools = await Tools(f, ct: cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tools.search_facts_batch(["alice"]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tools.ValidateLedgerAsync());
    }

    /// <summary>Safe tool error codes preserve cause identity and retain the fatal error for final validation.</summary>
    [Theory]
    [InlineData("authorization", "AccessDenied", false)]
    [InlineData("scope", "ScopeUnavailable", false)]
    [InlineData("read", "EvidenceReadFailed", false)]
    [InlineData("authorization", "AccessDenied", true)]
    [InlineData("scope", "ScopeUnavailable", true)]
    [InlineData("read", "EvidenceReadFailed", true)]
    public async Task Safe_translation_preserves_identical_original_and_fatal_ledger_error(string kind, string code, bool serverFetch)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        if (serverFetch) await f.AcceptAsync("Alice owns delivery.", "alice");
        Exception original = kind switch
        {
            "authorization" => new UnauthorizedAccessException("PRIVATE_TOOL_CAUSE"),
            "scope" => new KeyNotFoundException("PRIVATE_TOOL_CAUSE"),
            _ => new InvalidOperationException("PRIVATE_TOOL_CAUSE")
        };
        var probe = new ThrowingQuery(original);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        await using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>(options)
            .EnableServiceProviderCaching(false).AddInterceptors(probe).Options);
        using var tools = await TimelineFactInformationTools.CreateAsync(db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false);
        if (serverFetch) await tools.search_facts_batch(["alice"]);
        probe.Armed = true;
        var error = await Assert.ThrowsAsync<TimelineFactResearchException>(() => serverFetch
            ? tools.FetchEmittedSourcesAsync() : tools.search_facts_batch(["alice"]));
        Assert.Equal(code, error.Code);
        Assert.Same(original, error.InnerException);
        probe.Armed = false;
        Assert.Same(error, await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync()));
    }

    /// <summary>Injects a known exception into query compilation after setup is complete.</summary>
    private sealed class ThrowingQuery(Exception error) : IQueryExpressionInterceptor
    {
        public bool Armed;

        /// <summary>Allows unarmed setup queries to complete and preserves the identity of the injected failure.</summary>
        public Expression QueryCompilationStarting(Expression expression, QueryExpressionEventData eventData) => Armed ? throw error : expression;
    }

    /// <summary>Pauses the first armed query at a deterministic point while other operations queue.</summary>
    private sealed class BlockingQuery : IQueryExpressionInterceptor, IDisposable
    {
        public bool Armed;

        /// <summary>Signals that the first armed query holds the operation open.</summary>
        public ManualResetEventSlim Started { get; } = new();

        /// <summary>Lets the test resume the paused query after arranging contention.</summary>
        public ManualResetEventSlim Release { get; } = new();

        /// <summary>Disarms before blocking and uses a bounded wait if the test cannot release it.</summary>
        public Expression QueryCompilationStarting(Expression expression, QueryExpressionEventData eventData)
        {
            if (Armed)
            {
                Armed = false;
                Started.Set();
                if (!Release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test query barrier timed out.");
            }
            return expression;
        }

        /// <summary>Releases the synchronization handles after the queued operations complete.</summary>
        public void Dispose()
        {
            Started.Dispose();
            Release.Dispose();
        }
    }
}
