using System.Text.Json;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks projection, immutable proof retention, and typed identities in guided effective-state values.</summary>
public sealed class TimelineFactGuidedEffectiveStateTests
{
    /// <summary>Creates a two-candidate anchor with default or caller-supplied historical facts.</summary>
    internal static TimelineFactGuidedAnchor Anchor(IEnumerable<TimelineFactSearchHit>? facts = null)
    {
        var identity = new TimelineFactGuidedIdentity(Guid.NewGuid(),
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), 4, "source", "Draft", DateTime.UnixEpoch,
            Guid.NewGuid(), 2, Guid.NewGuid(), 2, 1, "result", null, null, null, new(2, 0, "Completed"));
        return new(Guid.NewGuid(), new(identity, [Guid.NewGuid(), Guid.NewGuid()]), facts ?? [Fact(), Fact()]);
    }

    /// <summary>Creates a historical fact with independent identities and fixed literal provenance.</summary>
    internal static TimelineFactSearchHit Fact() => new(Guid.NewGuid(), Guid.NewGuid(), 1, "old claim",
        "entity", "type", "literal old quote", "Entry", "fingerprint", "[]", Guid.NewGuid());

    /// <summary>Creates a virtual-addition fixture with a fixed source quote and a configurable claim.</summary>
    internal static TimelineFactCandidate Addition(string claim = "new claim") => new(claim, "entity", "type", "literal quote");

    /// <summary>Attributes the indexed output to a fixed passage in entry content.</summary>
    internal static TimelineFactGuidedOutputEvidence Evidence(int index) => new(index, ["Entry:Content:0:13"], [], [], null);

    /// <summary>Wraps a fact ID in the historical reference namespace.</summary>
    internal static TimelineFactGuidedReference.Historical Historical(TimelineFactSearchHit fact) => new(new(fact.Id));

    /// <summary>Creates a contradiction assessment with a configurable target and local cause index.</summary>
    internal static TimelineFactInvalidationAssessment Assessment(Guid fact, int cause = 0) => new(fact, cause,
        "old claim", "fingerprint", "literal old quote", "new claim", "literal quote", "Contradiction", true, "scope", "explanation");

    /// <summary>Builds a single-output response that can also target the first historical fact.</summary>
    internal static TimelineFactGuidedResponse Response(TimelineFactGuidedEffectiveState state, bool invalidate = false)
    {
        var parsed = new TimelineFactReviewResult { Additions = [Addition()] };
        var targets = new List<TimelineFactGuidedTargetBinding>();
        if (invalidate)
        {
            var fact = state.Anchor.OriginalFacts[0];
            parsed.Invalidations.Add(new(fact.Id, "reason", 0));
            parsed.InvalidationAssessments.Add(Assessment(fact.Id));
            targets.Add(new(0, Historical(fact)));
        }
        return TimelineFactGuidedResponse.Issue(state, 7, parsed, state.Anchor.Baseline.CandidateIds, [Evidence(0)], targets);
    }

    /// <summary>Removes the selected historical fact only from the successor projection and activates the distinct virtual cause.</summary>
    [Fact]
    public void Projection_subtracts_exact_history_and_activates_distinct_virtual_output()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var response = Response(initial, true);
        var prepared = initial.Prepare(initial.Anchor, initial.Identity, [response], [response.Outputs[0].Id], [response.Intents[0].Id]);
        Assert.Equal(initial.Anchor.OriginalFacts.Skip(1), prepared.Next.ActiveHistory);
        Assert.Equal(response.Outputs, prepared.Next.ActiveOutputs);
        Assert.Equal(initial.Anchor.OriginalFacts, initial.ActiveHistory);
        Assert.Empty(initial.Catalogue);
        Assert.Same(initial, prepared.Previous);
        Assert.Equal(initial.Identity.Version + 1, prepared.Next.Identity.Version);
        Assert.Equal(response.Outputs[0].Id, prepared.Next.SelectedIntents[0].Cause);
        Assert.Equal(Assert.IsType<TimelineFactGuidedIntentOriginal.Legacy>(response.Intents[0].Original).Assessment,
            Assert.IsType<TimelineFactGuidedIntentOriginal.Legacy>(prepared.Next.SelectedIntents[0].Original).Assessment);
    }

    /// <summary>Returns a prospective successor with the new outputs and, optionally, the response's first intent.</summary>
    internal static TimelineFactGuidedEffectiveState Install(TimelineFactGuidedEffectiveState state,
        TimelineFactGuidedResponse response, bool select = false) => state.Prepare(state.Anchor, state.Identity,
            [response], state.ActiveOutputIds.Concat(response.Outputs.Select(x => x.Id)),
            select ? [response.Intents[0].Id] : []).Next;

    /// <summary>Checks distinct and stable output identity when response text and batch-local indices repeat.</summary>
    [Fact]
    public void Same_text_and_repeated_batch_indices_are_distinct_and_retained_ids_never_change()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var first = Response(initial);
        var second = Response(initial);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first.BatchId, second.BatchId);
        Assert.Equal(first.Outputs[0].LocalIndex, second.Outputs[0].LocalIndex);
        Assert.Equal(first.Outputs[0].Addition, second.Outputs[0].Addition);
        Assert.NotEqual(first.Outputs[0].Id, second.Outputs[0].Id);
        Assert.DoesNotContain(first.Outputs[0].Id.Value, initial.Anchor.Baseline.AdditionIds);
        Assert.Equal(2, first.Assignments.Count); // Assignment is not one-to-one output lineage.
        var one = Install(initial, first);
        var two = Install(one, second);
        var three = Install(two, Response(two));
        Assert.Equal(first.Outputs[0].Id, three.Catalogue[0].Id);
        Assert.Same(first.Outputs[0], three.Catalogue[0]);
        Assert.Single(one.ActiveOutputs);
        Assert.Equal(3, three.ActiveOutputs.Count);
        var empty = TimelineFactGuidedResponse.Issue(three, 7, new(), three.Anchor.Baseline.CandidateIds, [], []);
        Assert.Empty(empty.Outputs); // Candidates can produce no output as well as several.
        var many = TimelineFactGuidedResponse.Issue(three, 7,
            new() { Additions = [Addition(), Addition()] }, [three.Anchor.Baseline.CandidateIds[0]], [Evidence(0), Evidence(1)], []);
        Assert.Equal(2, many.Outputs.Count);
        Assert.Single(many.Assignments);
    }

    /// <summary>Requires consistent new selections for withdrawals without erasing the original proof.</summary>
    [Fact]
    public void Withdrawal_requires_explicit_consistent_reselection_and_never_erases_original_proof()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var response = Response(initial, true);
        var applied = Install(initial, response, true);
        Assert.Throws<ArgumentException>(() => applied.Prepare(applied.Anchor, applied.Identity, [], [], [response.Intents[0].Id]));
        var withdrawn = applied.Prepare(applied.Anchor, applied.Identity, [], [], []).Next;
        Assert.Empty(withdrawn.ActiveOutputs);
        Assert.Empty(withdrawn.SelectedIntents);
        Assert.Equal(initial.ActiveHistory, withdrawn.ActiveHistory);
        Assert.Same(response.Outputs[0], Assert.Single(withdrawn.Catalogue));
        Assert.Same(response, Assert.Single(withdrawn.Responses));
        Assert.Single(applied.ActiveOutputs);
        Assert.Single(applied.SelectedIntents);
        Assert.Single(applied.ActiveHistory);
        var reapplied = withdrawn.Prepare(withdrawn.Anchor, withdrawn.Identity, [],
            [response.Outputs[0].Id], [response.Intents[0].Id]).Next;
        Assert.Equal(applied.ActiveHistory, reapplied.ActiveHistory);
        Assert.Equal(applied.SelectedIntents, reapplied.SelectedIntents);
    }

    /// <summary>Retains competing intents but does not let their arrival order select a winner.</summary>
    [Fact]
    public void Competing_original_intents_are_retained_but_selection_is_explicit_not_last_wins()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var a = Response(initial, true);
        var first = Install(initial, a, true);
        var b = Response(first, true);
        var active = new[] { a.Outputs[0].Id, b.Outputs[0].Id };
        Assert.Throws<ArgumentException>(() => first.Prepare(first.Anchor, first.Identity, [b], active, [a.Intents[0].Id, b.Intents[0].Id]));
        var next = first.Prepare(first.Anchor, first.Identity, [b], active, [b.Intents[0].Id]).Next;
        Assert.Equal(b.Intents, next.SelectedIntents);
        Assert.Equal(a.Intents, next.Responses[0].Intents);
        Assert.Equal(b.Outputs[0].Id, next.SelectedIntents[0].Cause);
        Assert.Single(first.Responses);
    }

    /// <summary>Checks a virtual target's typed identity and the retained original assessment and cause.</summary>
    [Fact]
    public void Virtual_target_uses_explicit_namespace_and_preserves_original_assessment_and_cause()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var a = Response(initial);
        var first = Install(initial, a);
        var id = a.Outputs[0].Id;
        var parsed = new TimelineFactReviewResult { Additions = [Addition(), Addition("opposing claim")],
            Invalidations = [new(id.Value, "explicit virtual withdrawal", 1)],
            InvalidationAssessments = [Assessment(id.Value, 1)] };
        var b = TimelineFactGuidedResponse.Issue(first, 7, parsed, first.Anchor.Baseline.CandidateIds,
            [Evidence(1), Evidence(0)], [new(0, new TimelineFactGuidedReference.Virtual(id))]);
        Assert.Equal(b.Outputs[1].Id, b.Intents[0].Cause);
        Assert.Equal(parsed.InvalidationAssessments[0], Assert.IsType<TimelineFactGuidedIntentOriginal.Legacy>(b.Intents[0].Original).Assessment);
        Assert.Equal(1, b.Outputs[1].LocalIndex);
        var all = a.Outputs.Concat(b.Outputs).Select(x => x.Id).ToArray();
        Assert.Throws<ArgumentException>(() => first.Prepare(first.Anchor, first.Identity, [b], all, [b.Intents[0].Id]));
        var next = first.Prepare(first.Anchor, first.Identity, [b], b.Outputs.Select(x => x.Id), [b.Intents[0].Id]).Next;
        Assert.Equal(3, next.Catalogue.Count);
        Assert.DoesNotContain(id, next.ActiveOutputIds);
        Assert.Equal(initial.ActiveHistory, next.ActiveHistory);
        Assert.Contains(id, first.ActiveOutputIds);
    }

    /// <summary>Rejects inconsistent original mappings while leaving the prior state intact.</summary>
    [Theory]
    [InlineData("missing-source")]
    [InlineData("duplicate-source")]
    [InlineData("foreign-source-index")]
    [InlineData("missing-target")]
    [InlineData("duplicate-target")]
    [InlineData("unknown-target")]
    [InlineData("raw-target-mismatch")]
    [InlineData("foreign-virtual-target")]
    [InlineData("duplicate-original-target")]
    [InlineData("namespace-substitution")]
    [InlineData("unknown-cause")]
    [InlineData("missing-cause")]
    [InlineData("assessment-cause")]
    [InlineData("assessment-target")]
    [InlineData("duplicate-assessment")]
    [InlineData("foreign-assignment")]
    [InlineData("duplicate-assignment")]
    public void Invalid_original_mappings_are_rejected_without_changing_previous_values(string problem)
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var fact = initial.Anchor.OriginalFacts[0];
        var parsed = new TimelineFactReviewResult { Additions = [Addition()],
            Invalidations = [new(fact.Id, "reason", 0)], InvalidationAssessments = [Assessment(fact.Id)] };
        var sources = new List<TimelineFactGuidedOutputEvidence> { Evidence(0) };
        var targets = new List<TimelineFactGuidedTargetBinding> { new(0, Historical(fact)) };
        var assignments = initial.Anchor.Baseline.CandidateIds.ToList();
        switch (problem)
        {
            case "missing-source": sources.Clear(); break;
            case "duplicate-source": sources.Add(Evidence(0) with { OriginalOrigins = ["different"] }); break;
            case "foreign-source-index": sources[0] = Evidence(5); break;
            case "missing-target": targets.Clear(); break;
            case "duplicate-target": targets.Add(new(0, Historical(initial.Anchor.OriginalFacts[1]))); break;
            case "unknown-target": targets[0] = new(0, Historical(Fact())); break;
            case "raw-target-mismatch": targets[0] = new(0, Historical(initial.Anchor.OriginalFacts[1])); break;
            case "foreign-virtual-target": targets[0] = new(0, new TimelineFactGuidedReference.Virtual(new(Guid.NewGuid(), fact.Id))); break;
            case "duplicate-original-target":
                parsed.Invalidations.Add(parsed.Invalidations[0]); parsed.InvalidationAssessments.Add(Assessment(fact.Id));
                targets.Add(new(1, Historical(fact))); break;
            case "namespace-substitution": targets[0] = new(0, new TimelineFactGuidedReference.Virtual(new(initial.Anchor.SessionId, fact.Id))); break;
            case "unknown-cause": parsed.Invalidations[0] = parsed.Invalidations[0] with { InvalidatingAdditionIndex = 9 }; break;
            case "missing-cause": parsed.Invalidations[0] = parsed.Invalidations[0] with { InvalidatingAdditionIndex = null }; break;
            case "assessment-cause": parsed.InvalidationAssessments[0] = Assessment(fact.Id, 1); break;
            case "assessment-target": parsed.InvalidationAssessments[0] = Assessment(Guid.NewGuid()); break;
            case "duplicate-assessment": parsed.InvalidationAssessments.Add(Assessment(fact.Id)); break;
            case "foreign-assignment": assignments[0] = assignments[0] with { GenerationId = Guid.NewGuid() }; break;
            case "duplicate-assignment": assignments.Add(assignments[0]); break;
        }
        Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.Issue(initial, 7, parsed, assignments, sources, targets));
        Assert.Empty(initial.Catalogue);
        Assert.Equal(initial.Anchor.OriginalFacts, initial.ActiveHistory);
    }

    /// <summary>Rejects invalid projection membership as a whole rather than applying a valid subset.</summary>
    [Theory]
    [InlineData("duplicate-response")]
    [InlineData("foreign-response")]
    [InlineData("unknown-active")]
    [InlineData("foreign-active")]
    [InlineData("duplicate-active")]
    [InlineData("unknown-intent")]
    [InlineData("duplicate-intent")]
    public void Projection_rejects_unknown_duplicate_and_foreign_membership_atomically(string problem)
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var response = Response(initial, true);
        var previous = Install(initial, response, true);
        var responses = new List<TimelineFactGuidedResponse>();
        var active = previous.ActiveOutputIds.ToList();
        var selected = previous.SelectedIntents.Select(x => x.Id).ToList();
        switch (problem)
        {
            case "duplicate-response": responses.Add(response); break;
            case "foreign-response": responses.Add(Response(TimelineFactGuidedEffectiveState.Empty(Anchor()))); break;
            case "unknown-active": active[0] = new(previous.Anchor.SessionId, Guid.NewGuid()); break;
            case "foreign-active": active[0] = active[0] with { SessionId = Guid.NewGuid() }; break;
            case "duplicate-active": active.Add(active[0]); break;
            case "unknown-intent": selected[0] = selected[0] with { ResponseId = Guid.NewGuid() }; break;
            case "duplicate-intent": selected.Add(selected[0]); break;
        }
        Assert.Throws<ArgumentException>(() => previous.Prepare(previous.Anchor, previous.Identity, responses, active, selected));
        Assert.Single(previous.Catalogue);
        Assert.Same(response, Assert.Single(previous.Responses));
        Assert.Equal(response.Intents, previous.SelectedIntents);
        Assert.Equal(response.Outputs, previous.ActiveOutputs);
    }

    /// <summary>Checks local predecessor binding without assuming that either successor is globally latest.</summary>
    [Fact]
    public void Local_predecessor_binding_does_not_claim_global_latest_branch_or_retain_a_view_chain()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var one = Install(initial, Response(initial));
        foreach (var wrong in new[] { initial.Identity with { AnchorId = Guid.NewGuid() },
            initial.Identity with { ViewId = Guid.NewGuid() }, initial.Identity with { Version = 1 }, one.Identity })
            Assert.Throws<ArgumentException>(() => initial.Prepare(initial.Anchor, wrong, [], [], []));
        var equalValues = new TimelineFactGuidedAnchor(initial.Anchor.SessionId, initial.Anchor.Baseline, initial.Anchor.OriginalFacts);
        Assert.Throws<ArgumentException>(() => initial.Prepare(equalValues, initial.Identity, [], [], []));
        // Pure preparation of a sibling branch remains possible; installed-store freshness is deferred.
        var sibling = Install(initial, Response(initial));
        Assert.Equal(one.Identity.Version, sibling.Identity.Version);
        Assert.NotEqual(one.Identity.ViewId, sibling.Identity.ViewId);
        Assert.Empty(initial.Catalogue);
        Assert.DoesNotContain(typeof(TimelineFactGuidedEffectiveState).GetFields(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic),
            field => field.FieldType == typeof(TimelineFactGuidedEffectiveState));
    }

    /// <summary>Checks that later mutations of caller-owned collections do not change frozen proof or literal values.</summary>
    [Fact]
    public void Deep_freeze_owns_every_mutable_input_collection_and_preserves_literal_parsed_values()
    {
        var facts = new List<TimelineFactSearchHit> { Fact(), Fact() };
        var anchor = Anchor(facts);
        var previous = TimelineFactGuidedEffectiveState.Empty(anchor);
        var fact = facts[0];
        var ownerCandidate = anchor.Baseline.CandidateIds[1];
        var reference = new TimelineFactGuidedAnswerReference("GUIDED", anchor.Baseline.Identity.OwnerId,
            anchor.SessionId, ownerCandidate, 3, Guid.NewGuid(), Guid.NewGuid());
        var guided = new List<TimelineFactGuidedAnswerOrigin> { new(reference, 2, 13, "literal quote") };
        var imported = new List<TimelineFactReviewPassage> { new("answer", "Answer", "EXTRACTION:original", 4, 13, "literal quote") };
        var origins = new List<string> { "Answer:original:4:13", "Entry:Content:2:13" };
        using var document = JsonDocument.Parse("{\"nested\":[{\"ids\":[1,2],\"quote\":\"exact\"}]}");
        var sources = new List<TimelineFactGuidedOutputEvidence> { new(0, origins, imported, guided, document.RootElement) };
        var assignments = new List<TimelineFactGuidedCandidateId> { anchor.Baseline.CandidateIds[0] };
        var targets = new List<TimelineFactGuidedTargetBinding> { new(0, Historical(fact)) };
        var parsed = new TimelineFactReviewResult { Additions = [Addition()], Invalidations = [new(fact.Id, "original reason", 0)],
            InvalidationAssessments = [Assessment(fact.Id)], Questions = [new("original question", "actual answer", Guid.NewGuid(), Guid.NewGuid())] };
        var expectedParsed = JsonSerializer.Serialize(parsed);
        var response = TimelineFactGuidedResponse.Issue(previous, 7, parsed, assignments, sources, targets);
        var incoming = new List<TimelineFactGuidedResponse> { response };
        var active = response.Outputs.Select(x => x.Id).ToList();
        var selected = response.Intents.Select(x => x.Id).ToList();
        var next = previous.Prepare(anchor, previous.Identity, incoming, active, selected).Next;
        facts.Clear(); assignments.Clear(); targets.Clear(); sources.Clear(); origins.Clear(); imported.Clear(); guided.Clear();
        parsed.Additions[0] = Addition("mutated"); parsed.Additions.Clear(); parsed.Invalidations.Clear();
        parsed.InvalidationAssessments.Clear(); parsed.Questions.Clear();
        incoming.Clear(); active.Clear(); selected.Clear(); document.Dispose();
        Assert.Equal(expectedParsed, response.ParsedResponse.GetRawText());
        var proof = Assert.Single(next.Catalogue);
        Assert.Equal(Addition(), proof.Addition);
        Assert.Equal("literal quote", proof.Addition.SourceQuote);
        Assert.Equal(new[] { "Answer:original:4:13", "Entry:Content:2:13" }, proof.Evidence.OriginalOrigins);
        Assert.Equal("EXTRACTION:original", Assert.Single(proof.Evidence.ImportedOrigins).AnswerReference);
        Assert.Equal(reference, Assert.Single(proof.Evidence.GuidedOrigins).Reference);
        Assert.Equal(ownerCandidate, proof.Evidence.GuidedOrigins[0].Reference.Candidate);
        Assert.Equal(2, proof.Evidence.GuidedOrigins[0].Start);
        Assert.Equal("exact", proof.Evidence.ExistingProvenance!.Value.GetProperty("nested")[0].GetProperty("quote").GetString());
        Assert.Equal(2, anchor.OriginalFacts.Count);
        Assert.Equal(anchor.Baseline.CandidateIds[0], Assert.Single(response.Assignments));
        Assert.Equal("original reason", Assert.IsType<TimelineFactGuidedIntentOriginal.Legacy>(next.SelectedIntents[0].Original).Invalidation.Reason);
        Assert.Equal(Assessment(fact.Id), Assert.IsType<TimelineFactGuidedIntentOriginal.Legacy>(next.SelectedIntents[0].Original).Assessment);
        var detached = response.ParsedResponse.Deserialize<TimelineFactReviewResult>()!;
        detached.Questions.Clear(); detached.Additions.Clear();
        Assert.Equal(expectedParsed, response.ParsedResponse.GetRawText());
        ReadOnly(anchor.OriginalFacts); ReadOnly(response.Assignments); ReadOnly(response.Outputs); ReadOnly(response.Intents);
        ReadOnly(proof.Evidence.OriginalOrigins); ReadOnly(proof.Evidence.ImportedOrigins); ReadOnly(proof.Evidence.GuidedOrigins);
        ReadOnly(next.Responses); ReadOnly(next.Catalogue); ReadOnly(next.ActiveOutputIds); ReadOnly(next.SelectedIntents);
        ReadOnly(next.ActiveHistory); ReadOnly(next.ActiveOutputs);
    }

    /// <summary>Protects the distinction between structural projection and a later judgment about opposing claims.</summary>
    [Fact]
    public void Opposing_virtual_claims_without_historical_targets_remain_a_future_semantic_check()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var parsed = new TimelineFactReviewResult { Additions = [Addition("A is enabled"), Addition("A is disabled")] };
        var response = TimelineFactGuidedResponse.Issue(initial, 7, parsed, initial.Anchor.Baseline.CandidateIds,
            [Evidence(0), Evidence(1)], []);
        var next = Install(initial, response);
        Assert.Equal(2, next.ActiveOutputs.Count);
        Assert.Empty(next.SelectedIntents);
        Assert.Equal(initial.ActiveHistory, next.ActiveHistory);
    }

    /// <summary>Attempts a mutation through the list interface to check runtime immutability.</summary>
    private static void ReadOnly<T>(IReadOnlyList<T> list) => Assert.Throws<NotSupportedException>(() => ((IList<T>)list).Clear());

    /// <summary>Rejects guided evidence that names the wrong namespace, owner, or session.</summary>
    [Theory]
    [InlineData("namespace")]
    [InlineData("owner")]
    [InlineData("session")]
    [InlineData("candidate")]
    public void Guided_origin_values_cannot_cross_typed_owner_or_session_boundaries(string problem)
    {
        var state = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var reference = new TimelineFactGuidedAnswerReference("GUIDED", state.Anchor.Baseline.Identity.OwnerId,
            state.Anchor.SessionId, state.Anchor.Baseline.CandidateIds[0], 1, Guid.NewGuid(), Guid.NewGuid());
        reference = problem switch
        {
            "namespace" => reference with { Namespace = "EXTRACTION" },
            "owner" => reference with { OwnerId = Guid.NewGuid() },
            "session" => reference with { SessionId = Guid.NewGuid() },
            _ => reference with { Candidate = reference.Candidate with { AdditionId = Guid.NewGuid() } }
        };
        var evidence = Evidence(0) with { GuidedOrigins = [new(reference, 0, 13, "literal quote")] };
        Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.Issue(state, 7,
            new() { Additions = [Addition()] }, state.Anchor.Baseline.CandidateIds, [evidence], []));
    }
}

