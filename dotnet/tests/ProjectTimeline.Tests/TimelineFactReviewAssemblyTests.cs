using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests how review batches are validated and combined into a bounded draft with traceable provenance.</summary>
public sealed class TimelineFactReviewAssemblyTests
{
    /// <summary>Checks stable assembly order and remapping of a batch-local invalidation to the final addition index.</summary>
    [Fact]
    public async Task Reordered_results_map_second_local_cause_and_assessment_deterministically()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var tools = Conversation(f, snapshot);
        await tools.fetch_fact_contexts([fact.Id]);
        var one = Addition("one");
        var two = Addition("two");
        var first = Addition("first");
        var assessment = TimelineFactContextReconciliationTests.Assessment(fact, two) with { InvalidatingAdditionIndex = 1 };
        var later = Batch(9, tools, new() { Additions = [one, two], Invalidations = [new(fact.Id, "replace", 1)], InvalidationAssessments = [assessment] });
        var earlier = Batch(2, Conversation(f, snapshot), new() { Additions = [first] });
        var forward = await Assemble(f, snapshot, [earlier, later]);
        var reverse = await Assemble(f, snapshot, [later, earlier]);
        Assert.Equal(JsonSerializer.Serialize(forward), JsonSerializer.Serialize(reverse));
        var draft = Draft(forward);
        Assert.Equal(new[] { first, one, two }, draft.Additions);
        Assert.Equal(2, Assert.Single(draft.Invalidations).InvalidatingAdditionIndex);
        Assert.Equal(2, forward.GetProperty("Assessments")[0].GetProperty("InvalidatingAdditionIndex").GetInt32());
        Assert.Empty(forward.GetProperty("Conflicts").EnumerateArray());
        Assert.Equal(1, assessment.InvalidatingAdditionIndex); // Never mutate local proof.
    }

    /// <summary>Checks that identical evidence merges while competing replacements produce a separate conflict handoff.</summary>
    [Fact]
    public async Task Exact_provenance_duplicates_merge_and_competing_target_intent_remains_transient()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var first = Conversation(f, snapshot); var second = first.CreateConversation();
        PrepareCurrent(second, snapshot);
        await first.fetch_fact_contexts([fact.Id]); await second.fetch_fact_contexts([fact.Id]);
        var addition = Addition("replacement");
        TimelineFactReviewResult Result(TimelineFactCandidate candidate) => new() { Additions = [candidate],
            Invalidations = [new(fact.Id, "same intent", 0)],
            InvalidationAssessments = [TimelineFactContextReconciliationTests.Assessment(fact, candidate)] };
        var merged = Draft(await Assemble(f, snapshot, [Batch(0, first, Result(addition)), Batch(1, second, Result(addition))]));
        Assert.Single(merged.Additions); Assert.Single(merged.Invalidations);
        var conflict = await Assemble(f, snapshot, [Batch(0, first, Result(addition)), Batch(1, second, Result(Addition("different")))]);
        Assert.Equal(2, Draft(conflict).Additions.Count);
        Assert.Equal(2, Draft(conflict).Invalidations.Count);
        var handoff = Assert.Single(conflict.GetProperty("Conflicts").EnumerateArray());
        Assert.Equal(fact.Id, handoff.GetProperty("FactId").GetGuid());
        Assert.Equal(new[] { 0, 1 }, handoff.GetProperty("ReplacementIndices").EnumerateArray().Select(x => x.GetInt32()));
    }

    /// <summary>Submits one valid batch and one corrupt counterpart to show that a valid duplicate cannot cover invalid original evidence.</summary>
    [Theory]
    [InlineData("quote")]
    [InlineData("assessment")]
    [InlineData("orphan")]
    [InlineData("undeliveredHistory")]
    [InlineData("undeliveredCurrent")]
    [InlineData("cause")]
    public async Task Every_original_proof_is_checked_before_duplicate_merge_or_conflict_deferral(string mutation)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var first = Conversation(f, snapshot); var second = Conversation(f, snapshot);
        await first.fetch_fact_contexts([fact.Id]);
        if (mutation != "undeliveredHistory") await second.fetch_fact_contexts([fact.Id]);
        if (mutation == "undeliveredCurrent") second = new TimelineFactReviewTools(f.Search, db: f.Db);
        var candidate = Addition("replacement");
        var proof = TimelineFactContextReconciliationTests.Assessment(fact, candidate);
        TimelineFactReviewResult Result() => new() { Additions = [candidate], Invalidations = [new(fact.Id, "replace", 0)], InvalidationAssessments = [proof] };
        var broken = Result();
        if (mutation == "quote") broken.Additions[0] = candidate with { SourceQuote = "invented" };
        if (mutation == "assessment") broken.InvalidationAssessments[0] = proof with { ReplacementQuote = "forged" };
        if (mutation == "orphan") broken.Invalidations.Clear();
        if (mutation == "cause") broken.Invalidations[0] = broken.Invalidations[0] with { InvalidatingAdditionIndex = 1 };
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => Assemble(f, snapshot, [Batch(0, first, Result()), Batch(1, second, broken)]));
    }

    /// <summary>Checks that matching claim text from an entry and an answer remains distinct while the trusted question set appears only once.</summary>
    [Fact]
    public async Task Equal_claim_different_entry_answer_provenance_is_not_a_duplicate_and_trusted_answers_merge_once()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var previous = await new TimelineFactService(f.Db).PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new([], [], [new("Who?", null), new("When?", null)]));
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search, previous.Id, [new(0, "Bob owns testing.")]);
        var entry = Addition("same claim"); var answer = entry with { SourceKind = "Clarification" };
        var trusted = snapshot.Questions[0];
        var assembled = Draft(await Assemble(f, snapshot,
            [Batch(0, Conversation(f, snapshot), new() { Additions = [entry], Questions = [trusted] }),
             Batch(1, Conversation(f, snapshot), new() { Additions = [answer], Questions = [trusted] })]));
        Assert.Equal(2, assembled.Additions.Count);
        Assert.Equal(snapshot.Questions, assembled.Questions);
        Assert.Equal("Bob owns testing.", assembled.Questions[0].Answer);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => Assemble(f, snapshot,
            [Batch(0, Conversation(f, snapshot), new() { Questions = [trusted with { Answer = "changed" }] })]));
    }

    /// <summary>Checks the aggregate addition, question, and serialized question bounds across individually valid batches.</summary>
    [Theory]
    [InlineData("additions")]
    [InlineData("questions")]
    [InlineData("serializedQuestions")]
    public async Task Global_caps_apply_after_all_original_batches_are_valid(string cap)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var first = new TimelineFactReviewResult(); var second = new TimelineFactReviewResult();
        if (cap == "additions")
        {
            first.Additions = Enumerable.Range(0, 101).Select(i => Addition("claim" + i)).ToList();
            second.Additions = Enumerable.Range(101, 100).Select(i => Addition("claim" + i)).ToList();
        }
        else
        {
            var count = cap == "questions" ? 51 : 20;
            var text = cap == "questions" ? "Q" : new string('q', 1100);
            first.Questions = Enumerable.Range(0, count).Select(i => new TimelineFactQuestion(text + i, null)).ToList();
            second.Questions = Enumerable.Range(count, count).Select(i => new TimelineFactQuestion(text + i, null)).ToList();
        }
        var error = await Assert.ThrowsAsync<TimelineFactConflictException>(() => Assemble(f, snapshot,
            [Batch(0, Conversation(f, snapshot), first), Batch(1, Conversation(f, snapshot), second)]));
        Assert.Contains("global bounds", error.Message);
    }

    /// <summary>Checks both sides of the 50-invalidation limit using proof delivered independently to each batch.</summary>
    [Theory]
    [InlineData(50)]
    [InlineData(51)]
    public async Task Global_invalidation_limit_is_fifty_not_fifty_per_batch(int count)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var service = new TimelineFactService(f.Db);
        var proposal = await service.PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new(Enumerable.Range(0, count).Select(i => new TimelineFactCandidate("old" + i, "old" + i, "Requirement", "Alice owns delivery.")).ToArray(), [], []));
        await service.AcceptAsync(f.Scope, proposal.Id, f.Actor.Id, false);
        var facts = await f.Db.TimelineFacts.OrderBy(x => x.Id).ToArrayAsync();
        await f.NewSourceAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var replacement = Addition("replacement");
        var batches = new List<object>();
        for (var i = 0; i < 2; i++)
        {
            var part = facts.Skip(i * 25).Take(i == 0 ? 25 : count - 25).ToArray();
            var tools = Conversation(f, snapshot);
            await tools.fetch_fact_contexts(part.Select(x => x.Id).ToArray());
            batches.Add(Batch(i, tools, new() { Additions = [replacement],
                Invalidations = part.Select(x => new TimelineFactRetraction(x.Id, "replace", 0)).ToList(),
                InvalidationAssessments = part.Select(x => TimelineFactContextReconciliationTests.Assessment(x, replacement)).ToList() }));
        }
        if (count == 51)
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => Assemble(f, snapshot, batches.ToArray()));
        else Assert.Equal(50, Draft(await Assemble(f, snapshot, batches.ToArray())).Invalidations.Count);
    }

    /// <summary>Checks that 200 distinct additions across two batches fit the global limit exactly.</summary>
    [Fact]
    public async Task Exactly_two_hundred_assembled_additions_are_allowed()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var a = new TimelineFactReviewResult { Additions = Enumerable.Range(0, 100).Select(i => Addition("claim" + i)).ToList() };
        var b = new TimelineFactReviewResult { Additions = Enumerable.Range(100, 100).Select(i => Addition("claim" + i)).ToList() };
        Assert.Equal(200, Draft(await Assemble(f, snapshot, [Batch(0, Conversation(f, snapshot), a), Batch(1, Conversation(f, snapshot), b)])).Additions.Count);
    }

    /// <summary>Checks that identical quote text in distinct answers does not collapse their provenance.</summary>
    [Fact]
    public async Task Identical_quote_in_different_actual_answers_does_not_establish_identical_provenance()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var previous = await new TimelineFactService(f.Db).PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new([], [], [new("First answer?", null), new("Second answer?", null)]));
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search, previous.Id,
            [new(0, "Bob owns testing."), new(1, "Bob owns testing.")]);
        var candidate = Addition("same claim") with { SourceKind = "Clarification" };
        var result = await Assemble(f, snapshot,
            [Batch(0, Conversation(f, snapshot), new() { Additions = [candidate] }),
             Batch(1, Conversation(f, snapshot), new() { Additions = [candidate] })]);
        Assert.Equal(2, Draft(result).Additions.Count);
        Assert.Equal(2, Draft(result).Questions.Count);
    }

    /// <summary>Rejects an empty batch when the snapshot contains durable generation inputs that were not processed.</summary>
    [Fact]
    public async Task Missing_processed_durable_input_is_not_a_valid_empty_plan()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => Assemble(f, snapshot,
            [Batch(0, Conversation(f, snapshot), new())]));
    }

    /// <summary>Checks that an otherwise valid replacement cannot invalidate a fact whose source was delivered only partially.</summary>
    [Fact]
    public async Task Partial_historical_delivery_never_authorizes_an_otherwise_bound_invalidation()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        f.Entry.Content = "Alice owns delivery. " + new string('x', 12000);
        await f.Db.SaveChangesAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        f.Entry.Content = "Bob owns testing.";
        await f.Db.SaveChangesAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var conversation = Conversation(f, snapshot);
        Assert.Equal("Partial", Assert.Single(await conversation.fetch_fact_contexts([fact.Id])).Scope);
        var candidate = Addition("replacement");
        var error = await Assert.ThrowsAsync<TimelineFactConflictException>(() => Assemble(f, snapshot,
            [Batch(0, conversation, new() { Additions = [candidate], Invalidations = [new(fact.Id, "replace", 0)],
                InvalidationAssessments = [TimelineFactContextReconciliationTests.Assessment(fact, candidate)] })]));
        Assert.Contains("delivered context", error.Message);
    }

    /// <summary>Checks that no review run is an error even when there are no durable inputs.</summary>
    [Fact]
    public async Task A_missing_legacy_run_is_a_technical_failure_not_no_changes()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => Assemble(f, snapshot, []));
    }

    /// <summary>Checks that assembly retains immutable original quotes, evidence, inputs, and index associations after deduplication.</summary>
    [Fact]
    public async Task Original_bindings_own_quotes_durable_inputs_origins_and_duplicate_local_global_associations()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var target = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var inputs = snapshot.Generation!.Candidates.ToArray();
        var originalInput = inputs[0];
        var original = originalInput.Candidate with { SourceQuote = "Alice owns" };
        var proof = TimelineFactContextReconciliationTests.Assessment(target, original) with { InvalidatingAdditionIndex = 1 };
        var result = new TimelineFactReviewResult { Additions = [original, original, originalInput.Candidate],
            Invalidations = [new(target.Id, "original intent", 1)], InvalidationAssessments = [proof] };
        var tools = Conversation(f, snapshot); await tools.fetch_fact_contexts([target.Id]);
        var assembly = await AssembleObject(f, snapshot, [Batch(7, tools, result, inputs)]);
        var bindings = Property(assembly, "Bindings");
        var alternatives = (System.Collections.IList)Property(bindings, "Additions");
        var json = JsonSerializer.SerializeToElement(bindings);
        Assert.Equal(3, alternatives.Count);
        Assert.Equal(new[] { 0, 0, 1 }, json.GetProperty("Additions").EnumerateArray().Select(x => x.GetProperty("GlobalIndex").GetInt32()));
        Assert.Equal("Alice owns", json.GetProperty("Additions")[0].GetProperty("Addition").GetProperty("SourceQuote").GetString());
        Assert.Equal(originalInput.Id, json.GetProperty("Additions")[0].GetProperty("Inputs")[0].GetProperty("Id").GetGuid());
        Assert.Equal(7, json.GetProperty("Additions")[0].GetProperty("BatchId").GetInt32());
        Assert.Equal(1, json.GetProperty("Additions")[1].GetProperty("LocalIndex").GetInt32());
        Assert.NotEmpty(json.GetProperty("Additions")[0].GetProperty("Origins").EnumerateArray());
        Assert.Equal("Alice owns delivery.", ((TimelineFactDraft)Property(assembly, "Draft")).Additions[0].SourceQuote);
        Assert.Equal(proof, json.GetProperty("Invalidations")[0].GetProperty("Assessment").Deserialize<TimelineFactInvalidationAssessment>());
        Assert.Equal(0, json.GetProperty("Invalidations")[0].GetProperty("GlobalAdditionIndex").GetInt32());
        Assert.Equal("Alice owns", ((IReadOnlyList<TimelineFactInvalidationAssessment>)Property(assembly, "Assessments"))[0].ReplacementQuote);

        // Prove the assembled bindings do not alias the caller's mutable batch collections.
        inputs[0] = originalInput with { Id = Guid.NewGuid() };
        result.Additions.Clear();
        result.Invalidations.Clear();
        result.InvalidationAssessments.Clear();
        Assert.Equal(json.GetRawText(), JsonSerializer.Serialize(bindings));
        Assert.Throws<NotSupportedException>(() => alternatives.Clear());
        var origins = (System.Collections.IList)Property(alternatives[0]!, "Origins");
        var retainedInputs = (System.Collections.IList)Property(alternatives[0]!, "Inputs");
        Assert.Throws<NotSupportedException>(() => origins.Clear());
        Assert.Throws<NotSupportedException>(() => retainedInputs.Clear());
    }

    /// <summary>Checks that a valid stored quote cannot make up for evidence invented by a batch.</summary>
    [Fact]
    public async Task Valid_canonical_quote_cannot_substitute_for_an_invalid_original_quote()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var inputs = snapshot.Generation!.Candidates;
        var invalid = inputs[0].Candidate with { SourceQuote = "not original evidence" };
        var error = await Assert.ThrowsAsync<TimelineFactConflictException>(() => AssembleObject(f, snapshot,
            [Batch(0, Conversation(f, snapshot), new() { Additions = [invalid] }, inputs)]));
        Assert.Contains("quote is not in source", error.Message);
    }

    /// <summary>Reads a non-null property from an internal result or reports the missing contract in the test.</summary>
    internal static object Property(object value, string name)
        => value.GetType().GetProperty(name)?.GetValue(value) ?? throw new Xunit.Sdk.XunitException("Missing internal property: " + name);

    /// <summary>Builds a candidate with the fixture's Bob source quote and the supplied claim text.</summary>
    private static TimelineFactCandidate Addition(string claim) => new(claim, "bob", "Person", "Bob owns testing.");

    /// <summary>Locates nonpublic static assembly and request helpers.</summary>
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;

    /// <summary>Locates nonpublic instance helpers on a conversation.</summary>
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>Resolves an internal review type by its name in the business logic assembly.</summary>
    internal static Type Internal(string name) => typeof(TimelineFactReviewPlanner).Assembly.GetType("ProjectTimeline.BusinessLogic." + name)!;

    /// <summary>Creates a conversation with snapshot-bound search and prepared current-source evidence.</summary>
    internal static TimelineFactReviewTools Conversation(TimelineFactReviewFixture f, TimelineFactReviewSnapshot snapshot)
    {
        var tools = new TimelineFactReviewEvidence(f.Search.Freeze(snapshot), f.Db).CreateConversation();
        PrepareCurrent(tools, snapshot);
        return tools;
    }

    /// <summary>Invokes normal current-source preparation without adding review candidates.</summary>
    private static void PrepareCurrent(TimelineFactReviewTools tools, TimelineFactReviewSnapshot snapshot)
        => typeof(TimelineFactReviewTools).GetMethod("PrepareCurrentSource", Instance)!.Invoke(tools, [snapshot, Array.Empty<TimelineFactReviewCandidate>()]);

    /// <summary>Builds the internal batch result around an input set, conversation, and scripted reply.</summary>
    internal static object Batch(int id, TimelineFactReviewTools conversation, TimelineFactReviewResult result,
        IReadOnlyList<TimelineFactReviewCandidate>? candidates = null)
    {
        var request = typeof(TimelineFactOptimizationAgent).GetMethod("Prepare", Static)!.Invoke(null, [new { }, conversation]);
        var batch = Activator.CreateInstance(Internal("TimelineFactReviewBatch"),
            [id, candidates ?? Array.Empty<TimelineFactReviewCandidate>(), conversation, new { }, request, 0L]);
        return Activator.CreateInstance(Internal("TimelineFactReviewBatchResult"), [batch, result])!;
    }

    /// <summary>Serializes the internal assembly for assertions on its draft, conflicts, and assessments.</summary>
    private static async Task<JsonElement> Assemble(TimelineFactReviewFixture f, TimelineFactReviewSnapshot snapshot, object[] batches)
        => JsonSerializer.SerializeToElement(await AssembleObject(f, snapshot, batches));

    /// <summary>Runs the nonpublic assembler using its exact batch result type and returns the completed result.</summary>
    internal static async Task<object> AssembleObject(TimelineFactReviewFixture f, TimelineFactReviewSnapshot snapshot, object[] batches)
    {
        // Reflection needs the internal element type rather than the test's object array.
        var array = Array.CreateInstance(Internal("TimelineFactReviewBatchResult"), batches.Length);
        for (var i = 0; i < batches.Length; i++) array.SetValue(batches[i], i);
        var task = (Task)Internal("TimelineFactReviewAssembler").GetMethod("AssembleAsync", Static)!
            .Invoke(null, [array, snapshot, f.Search.Freeze(snapshot), f.Db, CancellationToken.None])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    /// <summary>Reads the typed draft from the serialized assembly.</summary>
    private static TimelineFactDraft Draft(JsonElement assembly) => assembly.GetProperty("Draft").Deserialize<TimelineFactDraft>()!;
}
