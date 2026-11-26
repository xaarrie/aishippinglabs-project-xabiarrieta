using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests scoped fact tool reads, cancellation and budget accounting, and literal evidence delivery for adjudication.</summary>
public sealed class TimelineFactReviewToolsTests
{
    /// <summary>Checks that batch replies keep each caller query and limit while normalized duplicates reuse the same hits.</summary>
    [Fact]
    public async Task Groups_preserve_query_identity_independent_rank_limits_and_scalar_cache()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        await f.AcceptAsync("Bob owns testing.", "bob");
        var tools = new TimelineFactReviewTools(f.Search);
        var queries = new[] { "ALICE", "bob", "  alice  ", "ALIC" };
        var groups = await tools.search_facts_batch(queries, 1);
        Assert.Equal(queries, groups.Select(x => x.Query));
        for (var i = 0; i < queries.Length; i++)
            Assert.Equal(await f.Search.SearchAsync(queries[i], 1), groups[i].Hits);
        Assert.Same(groups[0].Hits, groups[2].Hits);
        Assert.Empty(groups[3].Hits);
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.search_facts("Alice", 1));
        var fresh = new TimelineFactReviewTools(f.Search);
        var first = await fresh.search_facts("alice", 1);
        Assert.Same(first, await fresh.search_facts("Alice", 1));
        var overlap = await fresh.search_facts("alice delivery", 1);
        Assert.Same(overlap, await fresh.search_facts(" Alice\tDELIVERY\n", 1));
        Assert.NotSame(first, overlap); // Overlapping terms are not duplicate queries.
        Assert.NotSame(first, await new TimelineFactReviewTools(f.Search).search_facts("alice", 2));
        Assert.NotSame(first, await new TimelineFactReviewTools(f.Search).search_facts("alice", 1));
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    /// <summary>Checks that cached queries do not spend backend reads and that an unaffordable batch fails before doing partial work.</summary>
    [Fact]
    public async Task Batch_counts_each_uncached_read_and_preflights_remaining_budget_without_partial_work()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var tools = new TimelineFactReviewTools(f.Search);
        Assert.Equal(60, tools.RemainingReads);
        Assert.Equal(20, TimelineFactReviewTools.MaximumBatchQueries);
        for (var i = 0; i < 57; i++) await tools.fetch_facts([]);
        var groups = await tools.search_facts_batch(["one", "two", "ONE"]);
        Assert.Same(groups[0].Hits, groups[2].Hits);
        Assert.Equal(1, tools.RemainingReads);
        Assert.Same(groups[0].Hits, await tools.search_facts("one"));
        Assert.Equal(1, tools.RemainingReads); // Cached attempt still counts as a search, not a read.
        await tools.fetch_facts([]);
        Assert.Equal(0, tools.RemainingReads);
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.search_facts("four"));
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.fetch_facts([]));

        var preflight = new TimelineFactReviewTools(f.Search);
        for (var i = 0; i < 58; i++) await preflight.fetch_facts([]);
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => preflight.search_facts_batch(["one", "two", "three"]));
        Assert.Equal(2, preflight.RemainingReads); // No partial backend reads or cache release.
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => preflight.search_facts("one"));
    }

    /// <summary>Checks invalid query arrays, query text, and limits while verifying that the subsequent read budget remains intact.</summary>
    [Theory]
    [InlineData("nullBatch")]
    [InlineData("empty")]
    [InlineData("oversize")]
    [InlineData("nullQuery")]
    [InlineData("longQuery")]
    [InlineData("zeroLimit")]
    [InlineData("largeLimit")]
    public async Task Invalid_batches_fail_before_any_backend_work(string kind)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var tools = new TimelineFactReviewTools(f.Search);
        string[] queries = kind switch {
            "nullBatch" => null!, "empty" => [],
            "oversize" => Enumerable.Repeat("alice", TimelineFactReviewTools.MaximumBatchQueries + 1).ToArray(),
            "nullQuery" => ["alice", null!], "longQuery" => ["alice", new string('x', 301)],
            _ => ["alice"]
        };
        var limit = kind == "zeroLimit" ? 0 : kind == "largeLimit" ? 51 : 20;
        await Assert.ThrowsAnyAsync<ArgumentException>(() => tools.search_facts_batch(queries, limit));
        for (var i = 0; i < TimelineFactReviewTools.MaximumCalls; i++) await tools.fetch_facts([]);
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.fetch_facts([]));
    }

    /// <summary>Checks that batching preserves scalar search behavior for blank queries and queries whose matching term is beyond the term cap.</summary>
    [Fact]
    public async Task Backend_term_truncation_and_blank_query_semantics_are_unchanged()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        // Put the only matching word after the terms that the backend keeps.
        const string terms = "aa bb cc dd ee ff gg hh ii jj kk ll alice";
        var tools = new TimelineFactReviewTools(f.Search);
        var groups = await tools.search_facts_batch([terms, "", "alice"], 50);
        Assert.Empty(groups[0].Hits);
        Assert.Empty(groups[1].Hits);
        Assert.Single(groups[2].Hits);
        Assert.Equal(await f.Search.SearchAsync(terms, 50), groups[0].Hits);
    }

    /// <summary>Checks that an unauthorized read spends budget without caching a result for a later authorized read.</summary>
    [Fact]
    public async Task Failed_reads_are_not_cached_and_still_consume_backend_budget()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var accepted = await f.AcceptAsync("Alice owns delivery.", "alice");
        var tools = new TimelineFactReviewTools(f.Search);
        f.Actor.IsActive = false;
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.search_facts_batch(["alice"]));
        f.Actor.IsActive = true;
        await f.Db.SaveChangesAsync();
        Assert.Equal(accepted.Id, Assert.Single(await tools.search_facts("alice")).Id);
        for (var i = 2; i < TimelineFactReviewTools.MaximumCalls; i++) await tools.fetch_facts([]);
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.fetch_facts([]));
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.search_facts("ALICE"));
        Assert.Equal(accepted.Id, Assert.Single(await new TimelineFactReviewTools(f.Search).search_facts("ALICE")).Id);
    }

    /// <summary>Checks that each batch group excludes future, foreign, invalid, or pending evidence.</summary>
    [Theory]
    [InlineData("future")]
    [InlineData("foreign")]
    [InlineData("invalid")]
    [InlineData("pending")]
    public async Task Batch_retains_effective_authorized_scope(string kind)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        await using (var raw = f.Unguarded())
        {
            var fact = await raw.Set<TimelineFact>().SingleAsync();
            if (kind == "invalid") fact.Valid = false;
            if (kind == "pending") (await raw.Set<TimelineFactProposal>().SingleAsync()).Status = "Pending";
            if (kind is "future" or "foreign")
            {
                var timelineId = f.Timeline.Id;
                if (kind == "foreign")
                {
                    var other = new Timeline { ProjectId = f.Project.Id, Code = "OTHER", Name = "Other" };
                    raw.Add(other); timelineId = other.Id;
                }
                var entry = new TimelineEntry { TimelineId = timelineId, AuthorId = f.Actor.Id,
                    EntryNumber = f.Entry.EntryNumber + 1, Content = "Alice owns delivery." };
                raw.Add(entry); fact.EntryId = entry.Id;
            }
            await raw.SaveChangesAsync();
        }
        var groups = await new TimelineFactReviewTools(f.Search).search_facts_batch(["alice", "delivery"]);
        Assert.All(groups, x => Assert.Empty(x.Hits));
    }

    /// <summary>Checks that cancellation prevents cached as well as uncached batch and fetch reads.</summary>
    [Fact]
    public async Task Cancellation_applies_to_cached_hits_batches_and_fetch()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        using var cts = new CancellationTokenSource();
        var tools = new TimelineFactReviewTools(f.Search, cts.Token);
        await tools.search_facts("alice");
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tools.search_facts("alice"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tools.search_facts_batch(["alice", "bob"]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tools.fetch_facts([]));
    }

    /// <summary>Holds an active batch in the backend and verifies that scalar search and fetch wait for its gate.</summary>
    [Fact]
    public async Task Gate_serializes_batch_scalar_and_fetch_backend_reads()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var probe = new BlockingQuery();
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        await using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>(options)
            .AddInterceptors(probe).Options);
        var tools = new TimelineFactReviewTools(new TimelineFactSearch(db, f.Scope, f.Actor.Id, false));
        var first = Task.Run(() => tools.search_facts_batch(["alice", "bob"]));
        Task<IReadOnlyList<TimelineFactSearchHit>>? scalar = null, fetch = null;
        try
        {
            Assert.True(await Task.Run(() => probe.Started.Wait(TimeSpan.FromSeconds(10))));
            scalar = tools.search_facts("delivery");
            fetch = tools.fetch_facts([]);
            Assert.False(scalar.IsCompleted);
            Assert.False(fetch.IsCompleted);
            probe.Release.Set();
            await first;
            await scalar;
            await fetch;
            Assert.Empty(db.ChangeTracker.Entries());
        }
        finally { probe.Release.Set(); await first; if (scalar is not null) await scalar; if (fetch is not null) await fetch; }
    }

    /// <summary>Cancels queued operations while the first read is still held by the fixture barrier.</summary>
    [Fact]
    public async Task Cancellation_interrupts_queued_reads_without_releasing_another_calls_gate()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        using var probe = new BlockingQuery();
        using var cts = new CancellationTokenSource();
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        await using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>(options)
            .AddInterceptors(probe).Options);
        var tools = new TimelineFactReviewTools(new TimelineFactSearch(db, f.Scope, f.Actor.Id, false), cts.Token);
        var first = Task.Run(() => tools.search_facts_batch(["alice", "bob"]));
        try
        {
            Assert.True(await Task.Run(() => probe.Started.Wait(TimeSpan.FromSeconds(10))));
            var scalar = tools.search_facts("delivery");
            var fetch = tools.fetch_facts([]);
            Assert.False(scalar.IsCompleted);
            Assert.False(fetch.IsCompleted);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scalar);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetch);
        }
        finally
        {
            cts.Cancel();
            probe.Release.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        }
    }

    /// <summary>Checks that context reads distinguish unauthorized scope, stale evidence, and ineligible facts without exposing their content.</summary>
    [Theory]
    [InlineData("future")]
    [InlineData("foreign")]
    [InlineData("stale")]
    [InlineData("invalid")]
    public async Task Context_reads_exclude_ineligible_or_changed_sources(string change)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await using (var raw = f.Unguarded())
        {
            var stored = await raw.Set<TimelineFact>().SingleAsync();
            var entry = await raw.Set<TimelineEntry>().SingleAsync();
            if (change == "stale") entry.Content += " Changed";
            if (change == "invalid") stored.Valid = false;
            if (change == "future")
            {
                var future = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id,
                    EntryNumber = entry.EntryNumber + 1, Content = entry.Content };
                raw.Add(future); stored.EntryId = future.Id;
            }
            if (change == "foreign")
            {
                var other = new Timeline { ProjectId = f.Project.Id, Code = "OTHER", Name = "Other" };
                raw.Add(other); entry.TimelineId = other.Id;
            }
            await raw.SaveChangesAsync();
        }
        var tools = new TimelineFactReviewTools(f.Search, db: f.Db);
        if (change == "foreign")
            await Assert.ThrowsAsync<KeyNotFoundException>(() => tools.fetch_fact_contexts([fact.Id]));
        else if (change == "stale")
        {
            var unavailable = Assert.Single(await tools.fetch_fact_contexts([fact.Id]));
            Assert.Equal("Unavailable", unavailable.Scope);
            Assert.Empty(unavailable.Content);
        }
        else Assert.Empty(await tools.fetch_fact_contexts([fact.Id]));
    }

    /// <summary>Checks context-request bounds, reauthorization, shared read exhaustion, cancellation, and absence of writes.</summary>
    [Fact]
    public async Task Context_tool_reauthorizes_is_bounded_and_obeys_cancellation_and_shared_budget()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var cts = new CancellationTokenSource();
        var tools = new TimelineFactReviewTools(f.Search, cts.Token, f.Db);
        var context = Assert.Single(await tools.fetch_fact_contexts([fact.Id]));
        Assert.Equal(f.Entry.Content, context.Content);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => tools.fetch_fact_contexts([fact.Id, fact.Id]));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => tools.fetch_fact_contexts(
            Enumerable.Range(0, 51).Select(_ => Guid.NewGuid()).ToArray()));
        f.Actor.IsActive = false;
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.fetch_fact_contexts([fact.Id]));
        f.Actor.IsActive = true;
        await f.Db.SaveChangesAsync();
        for (var i = 4; i < TimelineFactReviewTools.MaximumCalls; i++) await tools.fetch_facts([]);
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.fetch_fact_contexts([fact.Id]));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tools.fetch_fact_contexts([fact.Id]));
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    /// <summary>Checks that repeated context reads omit title and body text already delivered to the same view.</summary>
    [Fact]
    public async Task Repeated_context_reads_reference_instead_of_repeating_document_bodies()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var tools = new TimelineFactReviewTools(f.Search, db: f.Db);
        Assert.Equal(f.Entry.Content, Assert.Single(await tools.fetch_fact_contexts([fact.Id])).Content);
        var repeated = Assert.Single(await tools.fetch_fact_contexts([fact.Id]));
        Assert.Empty(repeated.Content);
        Assert.Empty(repeated.Title);
    }

    /// <summary>Measures the actual UTF-8 serialized reply for a large non-ASCII source against the byte cap.</summary>
    [Fact]
    public async Task Large_unicode_context_reply_is_explicitly_bounded()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        f.Entry.Content += new string('\u754c', 100000);
        await f.Db.SaveChangesAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var tools = new TimelineFactReviewTools(f.Search, db: f.Db);
        var result = await tools.fetch_fact_contexts([fact.Id]);
        Assert.True(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(result).Length <= 128 * 1024);
    }

    /// <summary>Checks that adjudication delivers the selected literal occurrence across passage boundaries, not equal text elsewhere.</summary>
    [Fact]
    public async Task Adjudication_current_proof_uses_original_offsets_not_canonical_or_equal_text_origins()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        // Repeat this quote in the title and body so text equality alone cannot establish origin.
        const string quote = "literal modeled quote";
        f.Entry.Title = quote;
        f.Entry.Content = new string('x', 250) + quote + new string('z', 800) + quote;
        await f.Db.SaveChangesAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var catalogue = CurrentCatalogue(snapshot);
        var first = catalogue.First(x => x.Field == "Content");
        var origin = $"{first.Id}:250:{quote.Length}";
        var modeled = new TimelineFactCandidate("claim", "key", "Requirement", quote);
        var canonical = new TimelineFactReviewCandidate(Guid.NewGuid(), modeled with { SourceQuote = f.Entry.Content.Substring(240, 60) });
        var unrelated = new TimelineFactReviewCandidate(Guid.NewGuid(), modeled with { SourceQuote = "zzzz", Claim = "UNRELATED" });
        var operation = new TimelineFactReviewEvidence(f.Search.Freeze(snapshot), f.Db);
        var tools = operation.CreateConversation();
        var evidence = PrepareAdjudicationCurrent(tools, snapshot, modeled, [origin], [canonical, unrelated]);
        var spans = evidence.GetProperty("passages").Deserialize<TimelineFactReviewPassage[]>()!;
        Assert.Equal(2, spans.Length); // Literal quote crosses the 256 UTF-16 boundary; no title or later equal occurrence.
        Assert.All(spans, x => Assert.Equal("Content", x.Field));
        Assert.All(spans, x => Assert.Equal(f.Entry.Content.Substring(x.Start, x.Length), x.Text));
        Assert.Contains(quote, string.Concat(spans.Select(x => x.Text)));
        Assert.Equal(new[] { origin }, Origins(tools, modeled));
        var input = Assert.Single(evidence.GetProperty("scope_related_inputs").EnumerateArray());
        Assert.Equal(canonical.Id, input.GetProperty("input").GetProperty("Id").GetGuid());
        Assert.Equal("LiteralEvidenceOverlapOnly", input.GetProperty("relationship").GetString());
        Assert.DoesNotContain("UNRELATED", evidence.GetRawText());
        Assert.Equal(quote, evidence.GetProperty("originals")[0].GetProperty("Addition").GetProperty("SourceQuote").GetString());
        Assert.Equal(catalogue, CurrentCatalogue(snapshot));
        Assert.Equal(60, operation.RemainingReads);
    }

    /// <summary>Checks that answer IDs, not matching answer text, determine delivery and that each conversation retains its own origins.</summary>
    [Fact]
    public async Task Adjudication_delivers_only_selected_answer_identities_and_preserves_all_recorded_origins()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var proposal = await new TimelineFactService(f.Db).PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new([], [], [new("first identity?", "same answer"), new("second identity?", "same answer"), new("unrelated?", "PRIVATE omitted answer")]));
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search, proposal.Id);
        var answers = CurrentCatalogue(snapshot).Where(x => x.Field == "Answer").ToArray();
        var original = new TimelineFactCandidate("claim", "key", "Requirement", "same answer", "Clarification");
        var operation = new TimelineFactReviewEvidence(f.Search.Freeze(snapshot), f.Db);
        var first = operation.CreateConversation();
        var recorded = $"{answers[1].Id}:0:11";
        var evidence = PrepareAdjudicationCurrent(first, snapshot, original, [recorded], []);
        Assert.Equal(new[] { recorded }, Origins(first, original));
        Assert.Equal(answers[1], Assert.Single(evidence.GetProperty("passages").Deserialize<TimelineFactReviewPassage[]>()!));
        var qa = Assert.Single(evidence.GetProperty("clarification_evidence").EnumerateArray());
        Assert.Equal(1, qa.GetProperty("index").GetInt32());
        Assert.Equal("second identity?", qa.GetProperty("question").GetProperty("Question").GetString());
        Assert.DoesNotContain("PRIVATE", evidence.GetRawText());
        var both = operation.CreateConversation();
        var allOrigins = answers.Take(2).Select(x => $"{x.Id}:0:11").ToArray();
        var delivered = PrepareAdjudicationCurrent(both, snapshot, original, allOrigins, []);
        Assert.Equal(allOrigins.Order(StringComparer.Ordinal), Origins(both, original));
        Assert.Equal(2, delivered.GetProperty("clarification_evidence").GetArrayLength());
        Assert.Equal(new[] { recorded }, Origins(first, original));
        Assert.Empty(Origins(operation.CreateConversation(), original));
    }

    /// <summary>Rejects absent or inconsistent literal origins and unrelated durable inputs before recording any delivery.</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("unknown")]
    [InlineData("offset")]
    [InlineData("length")]
    [InlineData("kind")]
    [InlineData("unlinked")]
    public async Task Adjudication_missing_literal_or_required_input_linkage_refuses_before_delivery(string mutation)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var passage = CurrentCatalogue(snapshot).First(x => x.Field == "Content");
        var original = new TimelineFactCandidate("claim", "key", "Requirement", f.Entry.Content);
        var origins = mutation == "missing" ? Array.Empty<string>() : new[] {
            mutation == "unknown" ? "current:unknown:0:1" : $"{passage.Id}:{(mutation == "offset" ? 1 : 0)}:{(mutation == "length" ? 1 : f.Entry.Content.Length)}" };
        if (mutation == "kind") original = original with { SourceKind = "Clarification" };
        var inputs = mutation == "unlinked" ? new[] { new TimelineFactReviewCandidate(Guid.NewGuid(), original with { SourceQuote = "unsupported" }) } : [];
        var tools = new TimelineFactReviewEvidence(f.Search.Freeze(snapshot), f.Db).CreateConversation();
        Assert.Throws<TimelineFactConflictException>(() => PrepareAdjudicationCurrent(tools, snapshot, original, origins, inputs));
        Assert.Empty(Origins(tools, original));
    }

    /// <summary>Checks that a fresh adjudication view activates its own historical evidence and shares terminal budget failure with other views.</summary>
    [Fact]
    public async Task Adjudication_fresh_conversation_supplies_own_complete_seed_scope_and_shared_read_failure()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var historical = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var operation = new TimelineFactReviewEvidence(f.Search.Freeze(snapshot), f.Db);
        var prior = operation.CreateConversation();
        await prior.fetch_fact_contexts([historical.Id]);
        var tools = operation.CreateConversation();
        var original = new TimelineFactCandidate("claim", "key", "Requirement", f.Entry.Content);
        var passage = CurrentCatalogue(snapshot).First(x => x.Field == "Content");
        PrepareAdjudicationCurrent(tools, snapshot, original, [$"{passage.Id}:0:{f.Entry.Content.Length}"], []);
        var seeds = await f.Search.Freeze(snapshot).FetchAsync([historical.Id]);
        var prepared = await (Task<IReadOnlyList<TimelineFactSourceContext>>)TimelineFactReviewAdjudicationTests.Call(tools, "PrepareSeedContextsAsync", seeds);
        var context = Assert.Single(prepared);
        Assert.Equal("Complete", context.Scope);
        Assert.Equal("Delivered", context.Delivery);
        Assert.All(context.Passages!, x => Assert.NotNull(x.Text));
        Assert.Contains("Alice owns delivery.", string.Concat(context.Passages!.Select(x => x.Text)));
        Assert.Equal(59, operation.RemainingReads);
        Assert.Equal(58, tools.RemainingReads); // Pending own activation, not inherited delivery/read proof.
        await (Task)TimelineFactReviewAdjudicationTests.Call(tools, "ActivateSeedsAsync");
        Assert.Equal(58, operation.RemainingReads);
        for (var i = 0; i < 58; i++) await prior.fetch_facts([]);
        var failure = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.fetch_facts([]));
        Assert.Same(failure, Record.Exception(operation.CreateConversation().ThrowIfFailed));
        Assert.Same(failure, Record.Exception(prior.ThrowIfFailed));
    }

    /// <summary>Returns the current-source passage catalogue calculated from the captured snapshot.</summary>
    internal static TimelineFactReviewPassage[] CurrentCatalogue(TimelineFactReviewSnapshot snapshot) =>
        ((IReadOnlyList<TimelineFactReviewPassage>)TimelineFactReviewAdjudicationTests.Internal("TimelineFactReviewCurrentSource")
            .GetMethod("Catalogue", TimelineFactReviewAdjudicationTests.Static)!.Invoke(null, [snapshot])!).ToArray();

    /// <summary>Reads origin IDs delivered for a candidate in the selected tool view.</summary>
    internal static string[] Origins(TimelineFactReviewTools tools, TimelineFactCandidate candidate) =>
        ((IReadOnlyList<string>)TimelineFactReviewAdjudicationTests.Call(tools, "CurrentOrigins", candidate)).ToArray();

    /// <summary>Builds an internal original-addition record and serializes the current-proof envelope prepared for it.</summary>
    internal static System.Text.Json.JsonElement PrepareAdjudicationCurrent(TimelineFactReviewTools tools,
        TimelineFactReviewSnapshot snapshot, TimelineFactCandidate addition, string[] origins, TimelineFactReviewCandidate[] inputs)
    {
        var type = TimelineFactReviewAdjudicationTests.Internal("TimelineFactReviewOriginalAddition");
        var originals = Array.CreateInstance(type, 1);
        originals.SetValue(Activator.CreateInstance(type, [0, 0, 0, addition, origins, inputs]), 0);
        return System.Text.Json.JsonSerializer.SerializeToElement(TimelineFactReviewAdjudicationTests.Call(tools,
            "PrepareAdjudicationCurrentSource", snapshot, originals));
    }

    /// <summary>Temporarily holds the first query so concurrent reads can be observed waiting.</summary>
    private sealed class BlockingQuery : IQueryExpressionInterceptor, IDisposable
    {
        private int armed = 1;

        /// <summary>Signals that the first query reached the barrier.</summary>
        public ManualResetEventSlim Started { get; } = new();

        /// <summary>Lets the test release the blocked query.</summary>
        public ManualResetEventSlim Release { get; } = new();

        /// <summary>Blocks only the first compilation, with a timeout for a stuck fixture, and returns the original query.</summary>
        public Expression QueryCompilationStarting(Expression expression, QueryExpressionEventData eventData)
        {
            if (Interlocked.Exchange(ref armed, 0) == 1)
            {
                Started.Set();
                if (!Release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test query barrier timed out.");
            }
            return expression;
        }

        /// <summary>Disposes both test barrier signals.</summary>
        public void Dispose()
        {
            Started.Dispose();
            Release.Dispose();
        }
    }
}
