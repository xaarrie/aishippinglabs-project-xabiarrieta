using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests literal evidence delivery, read budgets, and fault sharing across fact-review conversations.</summary>
public sealed class TimelineFactReviewEvidenceTests
{
    /// <summary>Checks that current-source paging preserves UTF-16 boundaries and applies byte and delivery limits independently per conversation.</summary>
    [Fact]
    public async Task Current_source_expansion_is_literal_surrogate_safe_bounded_and_conversation_local()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        f.Entry.Content = new string('x', 255) + "😀 boundary quote " + new string('y', 4000);
        await f.Db.SaveChangesAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var operation = new TimelineFactReviewEvidence(f.Search.Freeze(snapshot), f.Db);
        var first = operation.CreateConversation();
        var second = operation.CreateConversation();
        var candidate = new TimelineFactCandidate("boundary", "x", "Requirement", f.Entry.Content.Substring(250, 30));
        // Seed both views through the same preparation step used by the review operation.
        var method = typeof(TimelineFactReviewTools).GetMethod("PrepareCurrentSource", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var firstEnvelope = JsonSerializer.SerializeToElement(method.Invoke(first, [snapshot, new[] { new TimelineFactReviewCandidate(Guid.NewGuid(), candidate) }]));
        method.Invoke(second, [snapshot, new[] { new TimelineFactReviewCandidate(Guid.NewGuid(), candidate) }]);
        Assert.False(firstEnvelope.GetProperty("complete").GetBoolean());
        var spans = firstEnvelope.GetProperty("passages").Deserialize<TimelineFactReviewPassage[]>()!;
        Assert.Contains(candidate.SourceQuote, string.Concat(spans.Where(x => x.Field == "Content").OrderBy(x => x.Start).Select(x => x.Text)));
        var allowance = typeof(TimelineFactReviewTools).GetMethod("SetContinuationAllowance", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        allowance.Invoke(first, [TimelineFactReviewOptions.AvailableInputTokens - 12288 - 1428 * 6]); // (128000-4096-2048-101000-12288)/6 = 1428 reply bytes.
        var next = spans.Count(x => x.Field == "Content") + 1; // Include the title catalogue slot; offsets need not be multiples of 256.
        var page = JsonSerializer.SerializeToElement(await first.expand_current_source(next, 16));
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(page).Length <= 1428);
        Assert.Equal("Partial", page.GetProperty("Scope").GetString());
        var pageSpans = page.GetProperty("Passages").Deserialize<TimelineFactReviewPassage[]>()!;
        Assert.InRange(pageSpans.Length, 1, 15); // Derived MIN clamp, not a raised cap.
        Assert.All(pageSpans, x =>
        {
            Assert.Equal(x.Length, x.Text!.Length);
            Assert.Equal(x.Text, f.Entry.Content.Substring(x.Start, x.Length));
            Assert.False(char.IsLowSurrogate(x.Text[0])); Assert.False(char.IsHighSurrogate(x.Text[^1]));
        });
        var independent = JsonSerializer.SerializeToElement(await second.expand_current_source(next, 16));
        Assert.All(independent.GetProperty("Passages").EnumerateArray(), x => Assert.NotNull(x.GetProperty("Text").GetString()));
        Assert.Equal(58, operation.RemainingReads);
        var error = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => first.expand_current_source(-1));
        Assert.Same(error, Record.Exception(second.ThrowIfFailed));
    }

    /// <summary>Verifies that views share passage IDs and the read counter but track delivery separately.</summary>
    [Fact]
    public async Task Conversations_share_catalogue_and_budget_but_never_delivery_flags()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var operation = new TimelineFactReviewEvidence(f.Search, f.Db);
        var first = operation.CreateConversation();
        var second = first.CreateConversation();
        var a = Assert.Single(await first.fetch_fact_contexts([fact.Id]));
        var b = Assert.Single(await second.fetch_fact_contexts([fact.Id]));
        Assert.Equal(f.Entry.Content, a.Content); Assert.Equal(a.Content, b.Content);
        Assert.Equal("Delivered", b.Delivery);
        Assert.Equal(a.Passages!.Select(x => x.Id), b.Passages!.Select(x => x.Id));
        Assert.Equal("AlreadyDelivered", Assert.Single(await first.fetch_fact_contexts([fact.Id])).Delivery);
        Assert.Equal("AlreadyDelivered", Assert.Single(await second.fetch_fact_contexts([fact.Id])).Delivery);
        Assert.Equal(56, first.RemainingReads); Assert.Equal(first.RemainingReads, second.RemainingReads);
        for (var i = 0; i < 56; i++) await (i % 2 == 0 ? first : second).fetch_facts([]);
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => second.fetch_fact_contexts([fact.Id]));
    }

    /// <summary>Checks that two facts from one source share passage IDs while only one carries the complete body.</summary>
    [Fact]
    public async Task Multiple_facts_from_one_document_receive_only_one_full_body_in_the_reply()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var ids = await AcceptPairAsync(f);
        var tools = new TimelineFactReviewTools(f.Search, db: f.Db);
        var contexts = await tools.fetch_fact_contexts(ids);
        Assert.Equal(2, contexts.Count);
        Assert.Single(contexts, x => x.Content == f.Entry.Content);
        Assert.All(contexts, x => Assert.Equal("Complete", x.Scope));
        Assert.Equal(contexts[0].Passages!.Select(x => x.Id), contexts[1].Passages!.Select(x => x.Id));
    }

    /// <summary>Reassembles a large source from literal pages and checks stable IDs, surrogate boundaries, and quote preservation.</summary>
    [Fact]
    public async Task Literal_catalogue_preserves_cross_boundary_quotes_surrogates_and_explicit_full_expansion()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        f.Entry.Content = new string('x', 255) + "😀 boundary quote " + new string('界', 12000);
        await f.Db.SaveChangesAsync();
        var quote = f.Entry.Content.Substring(250, 30);
        var fact = await f.AcceptAsync(quote, "boundary");
        var tools = new TimelineFactReviewTools(f.Search, db: f.Db, options: new() { SmallDocumentCharacters = 0 });
        var initial = Assert.Single(await tools.fetch_fact_contexts([fact.Id]));
        Assert.Equal("Partial", initial.Scope); Assert.Empty(initial.Content);
        Assert.InRange(initial.Passages!.Count, 1, 16);
        var passages = initial.Passages.ToDictionary(x => x.Id);
        var current = initial;
        while (current.NextPassageStart is int start)
        {
            current = Assert.Single(await tools.fetch_fact_contexts([fact.Id], start));
            foreach (var passage in current.Passages!) if (passage.Text is not null) passages[passage.Id] = passage;
        }
        Assert.Equal("Complete", current.Scope);
        Assert.Equal(f.Entry.Content, string.Concat(passages.Values.Where(x => x.Field == "Content").OrderBy(x => x.Start).Select(x => x.Text)));
        Assert.Contains(quote, string.Concat(passages.Values.Where(x => x.Field == "Content").OrderBy(x => x.Start).Select(x => x.Text)));
        Assert.All(passages.Values, x =>
        {
            Assert.Contains($"review:{fact.EntryId:N}:{fact.SourceFingerprint}:", x.Id);
            Assert.InRange(x.Length, 1, 256); Assert.Equal(x.Length, x.Text!.Length);
            Assert.False(char.IsLowSurrogate(x.Text[0])); Assert.False(char.IsHighSurrogate(x.Text[^1]));
        });
        var independentlyDelivered = Assert.Single(await tools.CreateConversation().fetch_fact_contexts([fact.Id]));
        Assert.Equal(initial.Passages.Select(x => x.Id), independentlyDelivered.Passages!.Select(x => x.Id));
        Assert.All(independentlyDelivered.Passages!, x => Assert.NotNull(x.Text));
    }

    /// <summary>Checks that source and catalogue bounds produce conflicts instead of returning misleading evidence.</summary>
    [Theory]
    [InlineData("source")]
    [InlineData("catalogue")]
    public async Task Oversized_source_or_catalogue_fails_truthfully(string limit)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var options = limit == "source" ? new TimelineFactReviewOptions { MaximumHistoricalDocumentBytes = 1 }
            : new TimelineFactReviewOptions { MaximumCatalogueBytes = 1 };
        var tools = new TimelineFactReviewTools(f.Search, db: f.Db, options: options);
        // Direct shared-tool callers retain the legacy catalogue conflict contract;
        // native review delivery translates this bound to terminal BudgetExceeded.
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => tools.fetch_fact_contexts([fact.Id]));
        Assert.Equal(59, tools.RemainingReads);
    }

    /// <summary>Exercises reply overflow and checks that an independent tool can still deliver the source body.</summary>
    [Fact]
    public async Task Oversized_reply_does_not_mark_any_undelivered_body_as_delivered()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var ids = await AcceptPairAsync(f);
        var probe = new TimelineFactReviewTools(f.Search, db: f.Db);
        var one = await probe.fetch_fact_contexts([ids[0]]);
        var oneBytes = Math.Max(JsonSerializer.SerializeToUtf8Bytes(one).Length,
            JsonSerializer.SerializeToUtf8Bytes(one, JsonSerializerOptions.Web).Length);
        var tools = new TimelineFactReviewTools(f.Search, db: f.Db,
            options: new() { MaximumToolReplyBytes = oneBytes });
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.fetch_fact_contexts(ids));
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.fetch_fact_contexts([ids[0]]));
        var independent = new TimelineFactReviewTools(f.Search, db: f.Db);
        var retry = Assert.Single(await independent.fetch_fact_contexts([ids[0]]));
        Assert.Equal(f.Entry.Content, retry.Content); Assert.Equal("Delivered", retry.Delivery);
    }

    /// <summary>Checks a previously delivered context after a source change, scope move, or permission revocation.</summary>
    [Theory]
    [InlineData("changed")]
    [InlineData("foreign")]
    [InlineData("permission")]
    public async Task Cached_context_does_not_hide_historical_mutation_or_revocation(string change)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var tools = new TimelineFactReviewTools(f.Search.Freeze(snapshot), db: f.Db);
        Assert.Equal("Complete", Assert.Single(await tools.fetch_fact_contexts([fact.Id])).Scope);
        await using (var raw = f.Unguarded())
        {
            var old = await raw.Set<TimelineEntry>().SingleAsync(x => x.Id == fact.EntryId);
            if (change == "changed") old.Content += " changed";
            if (change == "foreign") old.TimelineId = Guid.NewGuid();
            if (change == "permission") (await raw.Set<User>().SingleAsync()).IsActive = false;
            await raw.SaveChangesAsync();
        }
        if (change == "permission")
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.fetch_fact_contexts([fact.Id]));
        else Assert.Equal("Unavailable", Assert.Single(await tools.fetch_fact_contexts([fact.Id])).Scope);
        var error = await Record.ExceptionAsync(() => tools.RevalidateAsync());
        Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException);
    }

    /// <summary>Checks that evidence passages cite the historical answer, not the question that prompted it.</summary>
    [Fact]
    public async Task Historical_answer_passages_keep_attribution_and_questions_are_not_proof()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var answer = new string('界', 255) + "😀 actual historical answer " + new string('界', 1000);
        var quote = answer.Substring(250, 40);
        var service = new TimelineFactService(f.Db);
        var proposal = await service.PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new([new("A clarified requirement", "clarified", "Requirement", quote, "Clarification")], [],
                [new("Who owns this?", answer)]));
        await service.AcceptAsync(f.Scope, proposal.Id, f.Actor.Id, false);
        var fact = await f.Db.TimelineFacts.SingleAsync();
        var tools = new TimelineFactReviewTools(f.Search, db: f.Db, options: new() { SmallDocumentCharacters = 0 });
        var context = Assert.Single(await tools.fetch_fact_contexts([fact.Id]));
        var answerPassages = context.Passages!.Where(x => x.Field == "Answer").ToArray();
        Assert.NotEmpty(answerPassages);
        Assert.All(answerPassages, x => Assert.Contains($":review:{proposal.Id:N}:question:0:", x.AnswerReference!));
        Assert.Equal("", context.Fact.ClarificationEvidence);
        Assert.Equal(context.ContextId, context.Fact.ClarificationEvidenceReference);
        Assert.Contains(quote, string.Concat(answerPassages.OrderBy(x => x.Start).Select(x => x.Text)));
        Assert.DoesNotContain(context.Passages!, x => x.Text?.Contains("Who owns this?", StringComparison.Ordinal) == true);
    }

    /// <summary>Builds an over-limit set of genuine hits and checks that both reply paths fail rather than truncate results.</summary>
    [Fact]
    public async Task Oversized_fact_and_batched_search_replies_fail_instead_of_reducing_hit_counts()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        f.Entry.Content += new string('x', 20000);
        await f.Db.SaveChangesAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        var quote = new string('x', 20000);
        for (var i = 0; i < 10; i++)
        {
            await f.NewSourceAsync();
            var service = new TimelineFactService(f.Db);
            var revision = await f.Db.Timelines.AsNoTracking().Where(x => x.Id == f.Timeline.Id).Select(x => x.FactRevision).SingleAsync();
            var proposal = await service.PrepareAsync(f.Scope, f.Actor.Id, false, revision,
                new([new($"Alice claim {i}", "alice", "Person", quote)], [], []));
            await service.AcceptAsync(f.Scope, proposal.Id, f.Actor.Id, false);
        }
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var frozen = f.Search.Freeze(snapshot);
        var ids = snapshot.Facts.Select(x => x.Id).ToArray();
        var hits = await frozen.SearchAsync("alice", 50);
        Assert.Equal(11, ids.Length);
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.Equal(ids.Length, hits.Count);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(hits).Length > new TimelineFactReviewOptions().MaximumToolReplyBytes);
        var factsTools = new TimelineFactReviewTools(frozen, db: f.Db);
        var searchTools = new TimelineFactReviewTools(frozen, db: f.Db);
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => factsTools.fetch_facts(ids));
        await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => searchTools.search_facts_batch(["alice"], 50));
        Assert.Equal(59, factsTools.RemainingReads);
        Assert.Equal(59, searchTools.RemainingReads);
    }

    /// <summary>Rejects malformed passage requests and then verifies that a valid request still delivers fresh context.</summary>
    [Theory]
    [InlineData(-2, 1)]
    [InlineData(0, 0)]
    [InlineData(0, 17)]
    [InlineData(1000000, 1)]
    public async Task Invalid_expansion_ranges_fail_without_delivering_context(int start, int count)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var tools = new TimelineFactReviewTools(f.Search, db: f.Db);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => tools.fetch_fact_contexts([fact.Id], start, count));
        Assert.Equal("Delivered", Assert.Single(await tools.fetch_fact_contexts([fact.Id])).Delivery);
    }

    /// <summary>Checks that an operation retains its first technical failure across conversation views but does not poison independent operations.</summary>
    [Theory]
    [InlineData("budget")]
    [InlineData("reply")]
    [InlineData("document")]
    [InlineData("catalogue")]
    [InlineData("query")]
    [InlineData("ids")]
    [InlineData("backend")]
    [InlineData("json")]
    public async Task Technical_failure_is_terminal_across_existing_and_new_conversation_views(string kind)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var options = kind switch
        {
            "reply" => new TimelineFactReviewOptions { MaximumToolReplyBytes = 1 },
            "document" => new TimelineFactReviewOptions { MaximumHistoricalDocumentBytes = 1 },
            "catalogue" => new TimelineFactReviewOptions { MaximumCatalogueBytes = 1 },
            _ => new TimelineFactReviewOptions()
        };
        if (kind == "json")
        {
            await using var raw = f.Unguarded();
            (await raw.Set<TimelineFact>().SingleAsync()).ClarificationEvidence = "{";
            await raw.SaveChangesAsync();
        }
        var operation = new TimelineFactReviewEvidence(f.Search, f.Db, options);
        var first = operation.CreateConversation();
        var second = operation.CreateConversation();
        Exception? original;
        switch (kind)
        {
            case "budget":
                for (var i = 0; i < TimelineFactReviewTools.MaximumCalls; i++) await first.fetch_facts([]);
                original = await Record.ExceptionAsync(() => first.fetch_facts([])); break;
            case "document": case "catalogue": case "json":
                original = await Record.ExceptionAsync(() => first.fetch_fact_contexts([fact.Id])); break;
            case "query":
                original = await Record.ExceptionAsync(() => first.search_facts_batch([new string('x', 301)])); break;
            case "ids":
                original = await Record.ExceptionAsync(() => first.fetch_facts([fact.Id, fact.Id])); break;
            case "backend":
                f.Actor.IsActive = false; await f.Db.SaveChangesAsync();
                original = await Record.ExceptionAsync(() => first.fetch_facts([]));
                f.Actor.IsActive = true; await f.Db.SaveChangesAsync(); break;
            default:
                original = await Record.ExceptionAsync(() => first.fetch_facts([fact.Id])); break;
        }
        Assert.NotNull(original);
        var later = await Record.ExceptionAsync(() => second.fetch_facts([fact.Id, fact.Id]));
        Assert.NotNull(later);
        if (original is TimelineFactBudgetExceededException) Assert.Same(original, later);
        else Assert.NotSame(original, later);
        Assert.Same(original, Record.Exception(operation.ThrowIfFailed));
        Assert.Same(original, Record.Exception(second.ThrowIfFailed));
        Assert.Same(original, await Record.ExceptionAsync(() => operation.RevalidateAsync()));
        Assert.Same(original, await Record.ExceptionAsync(() => second.RevalidateAsync()));
        Assert.Same(original, await Record.ExceptionAsync(() => first.CreateConversation().RevalidateAsync()));
        // A separate operation, unlike another conversation, has neither the fault nor the exhausted budget.
        var independent = new TimelineFactReviewEvidence(f.Search, f.Db).CreateConversation();
        await independent.fetch_facts([]);
        await independent.RevalidateAsync();
        Assert.Equal(59, independent.RemainingReads);
    }

    /// <summary>Checks that partial and unavailable evidence are normal replies and do not prevent later revalidation.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Expected_partial_or_unavailable_context_does_not_poison_the_operation(bool unavailable)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        f.Entry.Content += new string('x', 12000);
        await f.Db.SaveChangesAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        if (unavailable)
        {
            await using var raw = f.Unguarded();
            (await raw.Set<TimelineEntry>().SingleAsync(x => x.Id == fact.EntryId)).Content += " changed before capture";
            await raw.SaveChangesAsync();
        }
        var tools = new TimelineFactReviewEvidence(f.Search, f.Db).CreateConversation();
        var reply = Assert.Single(await tools.fetch_fact_contexts([fact.Id]));
        Assert.Equal(unavailable ? "Unavailable" : "Partial", reply.Scope);
        await tools.RevalidateAsync(); tools.ThrowIfFailed();
        var independentView = tools.CreateConversation();
        await independentView.RevalidateAsync(); independentView.ThrowIfFailed();
    }

    /// <summary>Requests just the content passage first, then checks that a later complete reply adds the title without resending the content.</summary>
    [Fact]
    public async Task Explicit_small_document_expansion_respects_count_and_never_repeats_a_delivered_body()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var tools = new TimelineFactReviewTools(f.Search, db: f.Db);
        var partial = Assert.Single(await tools.fetch_fact_contexts([fact.Id], 1, 1));
        var content = Assert.Single(partial.Passages!);
        Assert.Equal("Content", content.Field); Assert.Equal(f.Entry.Content, content.Text);
        Assert.Equal("Partial", partial.Scope); Assert.Empty(partial.Content); Assert.Empty(partial.Title);
        var complete = Assert.Single(await tools.fetch_fact_contexts([fact.Id]));
        Assert.Equal("Complete", complete.Scope); Assert.Empty(complete.Content); Assert.Empty(complete.Title);
        Assert.All(complete.Passages!.Where(x => x.Field == "Content"), x => Assert.Null(x.Text));
        Assert.Equal(f.Entry.Title, Assert.Single(complete.Passages!, x => x.Field == "Title").Text);
        tools.ThrowIfFailed();
    }

    /// <summary>Accepts two facts from the same source and returns their IDs in a deterministic order.</summary>
    private static async Task<Guid[]> AcceptPairAsync(TimelineFactReviewFixture f)
    {
        var service = new TimelineFactService(f.Db);
        var proposal = await service.PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new([new("Alice owns delivery.", "alice", "Person", "Alice owns delivery."),
                new("Bob owns testing.", "bob", "Person", "Bob owns testing.")], [], []));
        await service.AcceptAsync(f.Scope, proposal.Id, f.Actor.Id, false);
        return await f.Db.TimelineFacts.OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync();
    }
}
