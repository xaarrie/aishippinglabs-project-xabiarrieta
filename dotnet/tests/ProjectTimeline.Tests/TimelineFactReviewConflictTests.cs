using System.Reflection;
using System.Text.Json;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.DataAccessLogic;
using Xunit;
using static ProjectTimeline.Tests.TimelineFactReviewAssemblyTests;

namespace ProjectTimeline.Tests;

public sealed class TimelineFactReviewConflictTests
{
    [Fact]
    public async Task Cross_key_components_close_over_shared_replacements_and_remap_unaffected_intents()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var target = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var dependent = await f.AcceptAsync("Bob owns testing.", "bob");
        await f.NewSourceAsync();
        var unaffected = await f.AcceptAsync("Alice owns delivery.", "other");
        await f.NewSourceAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var first = Conversation(f, snapshot); var second = Conversation(f, snapshot);
        await first.fetch_fact_contexts([target.Id, dependent.Id, unaffected.Id]);
        await second.fetch_fact_contexts([target.Id, dependent.Id]);
        var a = Addition("disputed A", "key-A"); var b = Addition("disputed B", "key-B");
        var c = Addition("dependent alternative C", "key-C");
        var keep = Addition("unrelated same key", "key-A");
        var left = new TimelineFactReviewResult { Additions = [a, keep],
            Invalidations = [new(target.Id, "intent A", 0), new(dependent.Id, "dependent intent", 0), new(unaffected.Id, "keep intent", 1)],
            InvalidationAssessments = [Proof(target, a, 0), Proof(dependent, a, 0), Proof(unaffected, keep, 1)],
            Questions = [new("Existing pending?", null)] };
        var right = new TimelineFactReviewResult { Additions = [b, c],
            Invalidations = [new(target.Id, "intent B", 0), new(dependent.Id, "dependent alternative intent", 1)],
            InvalidationAssessments = [Proof(target, b, 0), Proof(dependent, c, 1)] };
        var batches = new[] { Batch(8, second, right), Batch(2, first, left) };
        var assembly = await AssembleObject(f, snapshot, batches);
        var before = JsonSerializer.Serialize(assembly);
        var deferred = Defer(assembly, []);
        var draft = (TimelineFactDraft)Property(deferred, "Draft");
        Assert.Equal(keep, Assert.Single(draft.Additions));
        Assert.Equal(0, Assert.Single(draft.Invalidations).InvalidatingAdditionIndex);
        Assert.Equal(unaffected.Id, draft.Invalidations[0].FactId);
        var assessments = (IReadOnlyList<TimelineFactInvalidationAssessment>)Property(deferred, "Assessments");
        Assert.Equal(0, Assert.Single(assessments).InvalidatingAdditionIndex);
        Assert.Equal("keep intent", draft.Invalidations[0].Reason);
        Assert.Contains(new TimelineFactQuestion("Existing pending?", null), draft.Questions);
        var components = JsonSerializer.SerializeToElement(Property(deferred, "Components"));
        var component = Assert.Single(components.EnumerateArray());
        Assert.Equal(new[] { target.Id, dependent.Id }.Order(), component.GetProperty("TargetIds").EnumerateArray().Select(x => x.GetGuid()));
        Assert.Equal(new[] { 0, 2, 3 }, component.GetProperty("ReplacementIndices").EnumerateArray().Select(x => x.GetInt32()));
        var questions = string.Join("\n", draft.Questions.Select(x => x.Question));
        foreach (var intent in new[] { target.Id.ToString(), dependent.Id.ToString(), a.Claim, b.Claim, c.Claim, "intent A", "intent B", "dependent intent", "dependent alternative intent" })
            Assert.Contains(intent, questions);
        Assert.DoesNotContain(unaffected.Id.ToString(), questions);
        Assert.DoesNotContain("HistoricalSourceFingerprint", questions); // Questions are intent, not a persisted assessment ledger.
        Assert.DoesNotContain("Explanation", questions);
        Assert.All(draft.Questions, x => Assert.Null(x.Answer));
        Assert.Equal(before, JsonSerializer.Serialize(assembly));
        Assert.Equal(JsonSerializer.Serialize(deferred), JsonSerializer.Serialize(Defer(await AssembleObject(f, snapshot, batches.Reverse().ToArray()), [])));
    }

    [Fact]
    public async Task Answered_but_unresolved_question_is_preserved_and_followup_is_distinct_and_unanswered()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var assembly = await Conflict(f);
        var first = (TimelineFactDraft)Property(Defer(assembly, []), "Draft");
        var answered = first.Questions.Select(x => x with { Answer = "Actual user answer", ExtractionGenerationId = Guid.NewGuid(), ExtractionAnswerId = Guid.NewGuid() }).ToArray();
        var next = (TimelineFactDraft)Property(Defer(assembly, answered), "Draft");
        Assert.All(answered, x => Assert.Contains(x, next.Questions));
        var pending = next.Questions.Where(x => x.Answer is null).ToArray();
        Assert.Equal(first.Questions.Count, pending.Length);
        Assert.All(pending, x => Assert.DoesNotContain(x.Question, answered.Select(y => y.Question)));
        Assert.Equal(JsonSerializer.Serialize(next), JsonSerializer.Serialize(Property(Defer(assembly, answered), "Draft")));
    }

    [Fact]
    public async Task Equal_claim_distinct_origins_and_unrelated_same_key_are_not_automatic_conflicts()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var previous = await new TimelineFactService(f.Db).PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new([], [], [new("Who?", null)]));
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search, previous.Id, [new(0, "Bob owns testing.")]);
        var entry = Addition("same claim"); var answer = entry with { SourceKind = "Clarification" };
        var assembly = await AssembleObject(f, snapshot, [Batch(0, Conversation(f, snapshot), new() { Additions = [entry, answer, Addition("other claim")] })]);
        var result = Defer(assembly, snapshot.Questions);
        Assert.Equal(JsonSerializer.Serialize(Property(assembly, "Draft")), JsonSerializer.Serialize(Property(result, "Draft")));
        Assert.Empty(((JsonElement)JsonSerializer.SerializeToElement(Property(result, "Components"))).EnumerateArray());
        var originals = JsonSerializer.SerializeToElement(Property(assembly, "Bindings")).GetProperty("Additions");
        Assert.NotEqual(originals[0].GetProperty("Origins").GetRawText(), originals[1].GetProperty("Origins").GetRawText());
    }

    [Theory]
    [InlineData(100)]
    [InlineData(101)]
    public async Task Question_count_bound_includes_existing_questions_and_never_drops_them(int count)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var assembly = await Conflict(f);
        var generated = ((TimelineFactDraft)Property(Defer(assembly, []), "Draft")).Questions.Count;
        var prior = Enumerable.Range(0, count - generated).Select(i => new TimelineFactQuestion("prior " + i, null)).ToArray();
        if (count == 101) Assert.Throws<TimelineFactConflictException>(() => Defer(assembly, prior));
        else Assert.Equal(100, ((TimelineFactDraft)Property(Defer(assembly, prior), "Draft")).Questions.Count);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(2001)]
    public async Task Generated_question_item_bound_is_exact_and_overflow_never_truncates(int length)
    {
        int baseline;
        await using (var f = await TimelineFactReviewFixture.CreateAsync())
        {
            var draft = (TimelineFactDraft)Property(Defer(await Conflict(f, reason: "r"), []), "Draft");
            baseline = draft.Questions.Where(x => x.Question.Contains("\"Reason\":\"r\"", StringComparison.Ordinal)).Max(x => x.Question.Length);
        }
        await using var next = await TimelineFactReviewFixture.CreateAsync();
        var assembly = await Conflict(next, reason: new string('r', length - baseline + 1));
        var before = JsonSerializer.Serialize(assembly);
        if (length > 2000) Assert.Throws<TimelineFactConflictException>(() => Defer(assembly, []));
        else Assert.Equal(2000, ((TimelineFactDraft)Property(Defer(assembly, []), "Draft")).Questions.Max(x => x.Question.Length));
        Assert.Equal(before, JsonSerializer.Serialize(assembly));
    }

    [Fact]
    public async Task Serialized_question_bound_is_exact_and_overflow_never_truncates()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var assembly = await Conflict(f);
        var trusted = new List<TimelineFactQuestion>();
        while (true)
        {
            var draft = (TimelineFactDraft)Property(Defer(assembly, trusted), "Draft");
            var size = JsonSerializer.Serialize(draft.Questions).Length;
            var seed = new TimelineFactQuestion("padding " + trusted.Count + ":", null);
            var overhead = JsonSerializer.Serialize(draft.Questions.Append(seed)).Length - size;
            var padding = Math.Min(2000 - seed.Question.Length, 20000 - size - overhead);
            Assert.True(padding >= 0);
            trusted.Add(seed with { Question = seed.Question + new string('x', padding) });
            if (seed.Question.Length + padding < 2000) break;
        }
        var exact = (TimelineFactDraft)Property(Defer(assembly, trusted), "Draft");
        Assert.Equal(20000, JsonSerializer.Serialize(exact.Questions).Length);
        trusted[^1] = trusted[^1] with { Question = trusted[^1].Question + "x" };
        var before = JsonSerializer.Serialize(trusted);
        Assert.Throws<TimelineFactConflictException>(() => Defer(assembly, trusted));
        Assert.Equal(before, JsonSerializer.Serialize(trusted));
    }

    [Fact]
    public async Task Long_replacement_claim_fails_safely_and_contradictory_trusted_answers_are_technical_errors()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var assembly = await Conflict(f, new string('x', 4000));
        Assert.Throws<TimelineFactConflictException>(() => Defer(assembly, []));
        Assert.Throws<TimelineFactConflictException>(() => Defer(assembly, [new("same?", "one"), new("same?", "two")]));
    }

    [Fact]
    public async Task Independent_components_and_compatible_duplicate_original_intents_are_all_retained()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var firstTarget = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var secondTarget = await f.AcceptAsync("Bob owns testing.", "bob");
        await f.NewSourceAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var batches = new List<object>();
        for (var batch = 0; batch < 3; batch++)
        {
            var tools = Conversation(f, snapshot); await tools.fetch_fact_contexts([firstTarget.Id, secondTarget.Id]);
            var a = Addition(batch == 2 ? "different first" : "same first");
            var b = Addition(batch == 2 ? "different second" : "same second");
            batches.Add(Batch(batch, tools, new() { Additions = [a, b],
                Invalidations = [new(firstTarget.Id, "first intent", 0), new(secondTarget.Id, "second intent", 1)],
                InvalidationAssessments = [Proof(firstTarget, a, 0), Proof(secondTarget, b, 1)] }));
        }
        var assembly = await AssembleObject(f, snapshot, batches.ToArray());
        Assert.Equal(4, ((TimelineFactDraft)Property(assembly, "Draft")).Additions.Count);
        Assert.Equal(6, JsonSerializer.SerializeToElement(Property(assembly, "Bindings")).GetProperty("Additions").GetArrayLength());
        var result = Defer(assembly, []);
        var draft = (TimelineFactDraft)Property(result, "Draft");
        Assert.Empty(draft.Additions); Assert.Empty(draft.Invalidations);
        Assert.Empty((IReadOnlyList<TimelineFactInvalidationAssessment>)Property(result, "Assessments"));
        var components = JsonSerializer.SerializeToElement(Property(result, "Components"));
        Assert.Equal(2, components.GetArrayLength());
        Assert.Equal(new[] { firstTarget.Id, secondTarget.Id }.Order(), components.EnumerateArray().Select(x => x.GetProperty("TargetIds")[0].GetGuid()));
        Assert.Equal(12, draft.Questions.Count); // Every original replacement and intention, including compatible duplicates.
        foreach (var batch in Enumerable.Range(0, 3))
            Assert.Equal(4, draft.Questions.Count(x => x.Question.Contains("\"BatchId\":" + batch, StringComparison.Ordinal)));
        Assert.All(draft.Questions, x => Assert.Null(x.Answer));
        Assert.Equal(JsonSerializer.Serialize(draft), JsonSerializer.Serialize(Property(Defer(assembly, draft.Questions), "Draft")));
    }

    [Theory]
    [InlineData("cause")]
    [InlineData("assessment")]
    [InlineData("missingAddition")]
    [InlineData("missingInvalidation")]
    public async Task Unknown_or_missing_bindings_are_technical_failures_not_questions(string mutation)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var assembly = await Conflict(f);
        var draft = (TimelineFactDraft)Property(assembly, "Draft");
        var proofs = (IReadOnlyList<TimelineFactInvalidationAssessment>)Property(assembly, "Assessments");
        var bindings = Property(assembly, "Bindings");
        if (mutation == "cause") draft = draft with { Invalidations = draft.Invalidations.Select(x => x with { InvalidatingAdditionIndex = 99 }).ToArray() };
        if (mutation == "assessment") proofs = proofs.Select(x => x with { InvalidatingAdditionIndex = 99 }).ToArray();
        if (mutation.StartsWith("missing", StringComparison.Ordinal))
        {
            var additions = Property(bindings, "Additions"); var invalidations = Property(bindings, "Invalidations");
            var emptyType = Internal(mutation == "missingAddition" ? "TimelineFactReviewOriginalAddition" : "TimelineFactReviewOriginalInvalidation");
            var empty = Array.CreateInstance(emptyType, 0);
            bindings = Activator.CreateInstance(bindings.GetType(), [mutation == "missingAddition" ? empty : additions,
                mutation == "missingInvalidation" ? empty : invalidations])!;
        }
        var corrupted = Activator.CreateInstance(assembly.GetType(), [draft, proofs, Property(assembly, "Conflicts"), bindings])!;
        Assert.Throws<TimelineFactConflictException>(() => Defer(corrupted, []));
    }

    internal static TimelineFactCandidate Addition(string claim, string key = "key") => new(claim, key, "Requirement", "Bob owns testing.");
    internal static TimelineFactInvalidationAssessment Proof(TimelineFact fact, TimelineFactCandidate addition, int index)
        => TimelineFactContextReconciliationTests.Assessment(fact, addition) with { InvalidatingAdditionIndex = index };

    internal static async Task<object> Conflict(TimelineFactReviewFixture f, string claim = "alternative", string reason = "intent")
    {
        var target = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var batches = new List<object>();
        for (var i = 0; i < 2; i++)
        {
            var tools = Conversation(f, snapshot); await tools.fetch_fact_contexts([target.Id]);
            var addition = Addition(claim, "key" + i);
            batches.Add(Batch(i, tools, new() { Additions = [addition], Invalidations = [new(target.Id, reason, 0)],
                InvalidationAssessments = [Proof(target, addition, 0)] }));
        }
        return await AssembleObject(f, snapshot, batches.ToArray());
    }

    [Theory]
    [InlineData("keep")]
    [InlineData("reject")]
    [InlineData("unresolved")]
    public async Task Explicit_selections_preserve_original_proofs_or_remove_rejected_hypotheses(string choice)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var assembly = await Conflict(f);
        var before = JsonSerializer.Serialize(assembly);
        var result = Apply(assembly, Selection(assembly, (c, i) => choice == "unresolved" ? "Defer" : choice == "keep" && i == 0 ? "Keep" : "Reject",
            (c, i) => choice == "unresolved" ? "Defer" : choice == "keep" && i == 0 ? "Apply" : "Reject", _ => choice == "unresolved" ? "Unresolved" : "Resolved"));
        var draft = (TimelineFactDraft)Property(result, "Draft");
        Assert.Equal(choice == "keep" ? 1 : 0, draft.Additions.Count);
        Assert.Equal(choice == "keep" ? 1 : 0, draft.Invalidations.Count);
        Assert.Equal(choice == "unresolved" ? 4 : 0, draft.Questions.Count);
        if (choice == "keep")
        {
            Assert.Equal(0, draft.Invalidations[0].InvalidatingAdditionIndex);
            Assert.Equal(0, Assert.Single((IReadOnlyList<TimelineFactInvalidationAssessment>)Property(result, "Assessments")).InvalidatingAdditionIndex);
        }
        Assert.Equal(before, JsonSerializer.Serialize(assembly));
    }

    [Theory]
    [InlineData("resolvedDefer")]
    [InlineData("unresolvedKeep")]
    [InlineData("rejectedCause")]
    [InlineData("twoApplied")]
    public async Task Relationally_inconsistent_complete_selections_are_hard_errors(string mutation)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var assembly = await Conflict(f);
        var response = Selection(assembly, (_, i) => mutation == "resolvedDefer" ? "Defer" : mutation == "rejectedCause" ? "Reject" : "Keep",
            (_, i) => mutation == "twoApplied" || i == 0 ? "Apply" : "Reject", _ => mutation == "unresolvedKeep" ? "Unresolved" : "Resolved");
        Assert.Throws<TimelineFactConflictException>(() => Apply(assembly, response));
    }

    [Fact]
    public async Task Every_original_duplicate_has_unique_ID_and_coalesced_operations_require_consistent_choices()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var target = await f.AcceptAsync("Alice owns delivery.", "alice"); await f.NewSourceAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var batches = new List<object>();
        for (var i = 0; i < 3; i++)
        {
            var tools = Conversation(f, snapshot); await tools.fetch_fact_contexts([target.Id]);
            var a = Addition(i < 2 ? "same" : "competing");
            batches.Add(Batch(i, tools, new() { Additions = [a], Invalidations = [new(target.Id, "intent", 0)], InvalidationAssessments = [Proof(target, a, 0)] }));
        }
        var assembly = await AssembleObject(f, snapshot, batches.ToArray());
        var components = Describe(assembly);
        var component = Assert.Single(components.EnumerateArray());
        Assert.Equal(3, component.GetProperty("Alternatives").GetArrayLength());
        Assert.Equal(3, component.GetProperty("Intents").GetArrayLength());
        Assert.Equal(3, component.GetProperty("Intents").EnumerateArray().Select(x => x.GetProperty("Id").GetString()).Distinct().Count());
        Assert.Throws<TimelineFactConflictException>(() => Apply(assembly, Selection(assembly, (_, i) => i == 0 ? "Keep" : "Reject", (_, _) => "Reject")));
        Assert.Throws<TimelineFactConflictException>(() => Apply(assembly, Selection(assembly, (_, _) => "Keep", (_, i) => i == 0 ? "Apply" : "Reject")));
        var result = (TimelineFactDraft)Property(Apply(assembly, Selection(assembly, (_, i) => i < 2 ? "Keep" : "Reject", (_, i) => i < 2 ? "Apply" : "Reject")), "Draft");
        Assert.Single(result.Additions); Assert.Single(result.Invalidations);
    }

    [Fact]
    public async Task Mixed_selection_rebuilds_once_preserving_unaffected_order_and_answered_unresolved_intent()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var (assembly, _) = await TwoComponents(f);
        var selection = Selection(assembly, (c, i) => c == 1 ? "Defer" : i == 0 ? "Keep" : "Reject",
            (c, i) => c == 1 ? "Defer" : i == 0 ? "Apply" : "Reject", c => c == 1 ? "Unresolved" : "Resolved");
        var first = (TimelineFactDraft)Property(Apply(assembly, selection), "Draft");
        Assert.Equal(2, first.Additions.Count); Assert.Equal(2, first.Invalidations.Count);
        Assert.Contains(first.Additions, x => x.Claim == "unaffected");
        var answered = first.Questions.Select(x => x with { Answer = "actual human evidence" }).ToArray();
        var rebuilt = Apply(assembly, selection, answered);
        var draft = (TimelineFactDraft)Property(rebuilt, "Draft");
        Assert.All(answered, x => Assert.Contains(x, draft.Questions));
        Assert.Equal(4, draft.Questions.Count(x => x.Answer is null));
        var proofs = (IReadOnlyList<TimelineFactInvalidationAssessment>)Property(rebuilt, "Assessments");
        Assert.Equal(draft.Invalidations.Select(x => x.InvalidatingAdditionIndex), proofs.Select(x => (int?)x.InvalidatingAdditionIndex));
        Assert.DoesNotContain("HistoricalSourceFingerprint", string.Join('\n', draft.Questions.Select(x => x.Question)));
        Assert.Equal(JsonSerializer.Serialize(rebuilt), JsonSerializer.Serialize(Apply(assembly, selection, answered)));
        Assert.Throws<TimelineFactConflictException>(() => Apply(assembly, selection, Enumerable.Range(0, 100).Select(i => new TimelineFactQuestion("prior" + i, null)).ToArray()));
    }

    [Fact]
    public async Task Repeated_original_intent_identity_gets_distinct_ID_and_distinct_truthful_deferred_intent()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var assembly = await Conflict(f);
        var bindings = Property(assembly, "Bindings");
        var originals = ((System.Collections.IEnumerable)Property(bindings, "Invalidations")).Cast<object>().ToArray();
        var repeated = Array.CreateInstance(originals[0].GetType(), originals.Length + 1);
        for (var i = 0; i < originals.Length; i++) repeated.SetValue(originals[i], i);
        repeated.SetValue(originals[0], originals.Length);
        var extendedBindings = Activator.CreateInstance(bindings.GetType(), [Property(bindings, "Additions"), repeated])!;
        var extended = Activator.CreateInstance(assembly.GetType(), [Property(assembly, "Draft"), Property(assembly, "Assessments"), Property(assembly, "Conflicts"), extendedBindings])!;
        var component = Assert.Single(Describe(extended).EnumerateArray());
        Assert.Equal(3, component.GetProperty("Intents").GetArrayLength());
        Assert.Equal(3, component.GetProperty("Intents").EnumerateArray().Select(x => x.GetProperty("Id").GetString()).Distinct().Count());
        var draft = (TimelineFactDraft)Property(Apply(extended, Selection(extended, (_, _) => "Defer", (_, _) => "Defer", _ => "Unresolved")), "Draft");
        Assert.Equal(5, draft.Questions.Count); // Two original replacements and THREE original intentions, despite repeated identities.
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("unknown")]
    [InlineData("duplicate")]
    public async Task Derived_contract_rejects_missing_unknown_or_duplicate_original_IDs(string mutation)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var assembly = await Conflict(f);
        var valid = Selection(assembly, (_, _) => "Reject", (_, _) => "Reject");
        var node = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(valid,
            (JsonSerializerOptions)Internal("TimelineFactReviewSelectionContract").GetProperty("Json", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!))!;
        var alternatives = node["components"]![0]!["alternatives"]!.AsArray();
        if (mutation == "missing") alternatives.RemoveAt(0);
        else alternatives[0]!["id"] = mutation == "unknown" ? "unknown" : alternatives[1]!["id"]!.GetValue<string>();
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactReviewAdjudicationTests.Call(Property(Catalogue(assembly), "Contract"), "Parse", node.ToJsonString()));
    }

    internal static object Catalogue(object assembly)
    {
        var type = Internal("TimelineFactReviewSelectionCatalogue"); Assert.NotNull(type);
        return type.GetMethod("Create", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [assembly])!;
    }
    internal static JsonElement Describe(object assembly) => JsonSerializer.SerializeToElement(Property(Catalogue(assembly), "Components"));
    internal static object Selection(object assembly, Func<int, int, string> alternatives, Func<int, int, string> intents, Func<int, string>? outcome = null)
    {
        var catalogue = Catalogue(assembly);
        var components = JsonSerializer.SerializeToElement(Property(catalogue, "Components"));
        var text = JsonSerializer.Serialize(new { components = components.EnumerateArray().Select((component, c) => new {
            id = component.GetProperty("Id").GetString(), outcome = outcome?.Invoke(c) ?? "Resolved",
            alternatives = component.GetProperty("Alternatives").EnumerateArray().Select((a, i) => new { id = a.GetProperty("Id").GetString(), decision = alternatives(c, i) }),
            intents = component.GetProperty("Intents").EnumerateArray().Select((a, i) => new { id = a.GetProperty("Id").GetString(), decision = intents(c, i) }) }) });
        return TimelineFactReviewAdjudicationTests.Call(Property(catalogue, "Contract"), "Parse", text);
    }
    internal static object Apply(object assembly, object response, IReadOnlyList<TimelineFactQuestion>? trusted = null)
    {
        var method = Internal("TimelineFactReviewConflictResolver").GetMethod("ApplySelections", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        try { return method.Invoke(null, [assembly, response, trusted ?? Array.Empty<TimelineFactQuestion>()])!; }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
    }
    internal static async Task<(object Assembly, TimelineFactReviewSnapshot Snapshot)> TwoComponents(TimelineFactReviewFixture f)
    {
        var targets = new List<TimelineFact>();
        for (var i = 0; i < 3; i++) { targets.Add(await f.AcceptAsync("Alice owns delivery.", "target" + i)); await f.NewSourceAsync(); }
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var batches = new List<object>();
        for (var i = 0; i < 2; i++)
        {
            var tools = Conversation(f, snapshot); await tools.fetch_fact_contexts(targets.Select(x => x.Id).ToArray());
            var additions = new[] { Addition("first" + i), Addition("second" + i), Addition("unaffected") };
            var invalidations = targets.Take(i == 0 ? 3 : 2).Select((x, n) => new TimelineFactRetraction(x.Id, "intent" + i, n)).ToList();
            batches.Add(Batch(i, tools, new() { Additions = i == 0 ? additions.ToList() : additions.Take(2).ToList(), Invalidations = invalidations,
                InvalidationAssessments = invalidations.Select(x => Proof(targets.Single(t => t.Id == x.FactId), additions[x.InvalidatingAdditionIndex!.Value], x.InvalidatingAdditionIndex.Value)).ToList() }));
        }
        return (await AssembleObject(f, snapshot, batches.ToArray()), snapshot);
    }

    private static object Defer(object assembly, IReadOnlyList<TimelineFactQuestion> trusted)
    {
        var type = Internal("TimelineFactReviewConflictResolver");
        Assert.NotNull(type);
        var method = type.GetMethod("DeferUnresolved", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        try { return method.Invoke(null, [assembly, trusted])!; }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
    }
}
