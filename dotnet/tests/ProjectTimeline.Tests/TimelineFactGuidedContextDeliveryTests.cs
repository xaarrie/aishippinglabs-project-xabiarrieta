using System.Text.Json;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.DataAccessLogic;
using Xunit;
using static ProjectTimeline.Tests.TimelineFactGuidedEffectiveStateTests;

namespace ProjectTimeline.Tests;

/// <summary>Tests bounded, explicitly projected delivery of retained virtual proof in a guided conversation.</summary>
public sealed class TimelineFactGuidedContextDeliveryTests
{
    /// <summary>Uses the expected property name for the default or web JSON naming policy.</summary>
    private static string WireName(string name, bool web) => web ? JsonNamingPolicy.CamelCase.ConvertName(name) : name;

    /// <summary>Builds a virtual reference from the original proof's output ID.</summary>
    private static TimelineFactGuidedReference.Virtual Virtual(TimelineFactGuidedOutputProof proof) => new(proof.Id);

    /// <summary>Requests a virtual proof and requires a prepared result rather than an unavailable return.</summary>
    private static TimelineFactGuidedContextReturn.Prepared Prepared(TimelineFactGuidedContextDelivery delivery,
        TimelineFactGuidedEffectiveState state, TimelineFactGuidedOutputProof proof)
        => Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(state, Virtual(proof)));

    /// <summary>Builds two outputs with an invalidation and distinct imported and guided answer provenance.</summary>
    private static (TimelineFactGuidedEffectiveState State, TimelineFactGuidedResponse Response) Fixture()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var anchor = initial.Anchor;
        var fact = anchor.OriginalFacts[0];
        var reference = new TimelineFactGuidedAnswerReference("GUIDED", anchor.Baseline.Identity.OwnerId,
            anchor.SessionId, anchor.Baseline.CandidateIds[1], 3, Guid.NewGuid(), Guid.NewGuid());
        // Give the second output both origin types and keep its index distinct from the invalidation cause.
        var evidence = new TimelineFactGuidedOutputEvidence(1, ["Answer:original:4:13", "Entry:Content:2:13"],
            [new("imported", "Answer", "EXTRACTION:original", 4, 13, "literal quote")],
            [new(reference, 2, 13, "literal quote")], JsonSerializer.SerializeToElement(new { original = new[] { 1, 2 } }));
        var parsed = new TimelineFactReviewResult
        {
            Additions = [Addition("replacement cause"), Addition("  original literal claim  ")],
            Invalidations = [new(fact.Id, "original reason", 0)],
            InvalidationAssessments = [Assessment(fact.Id)],
            Questions = [new("original question", null, Guid.NewGuid(), Guid.NewGuid())]
        };
        var response = TimelineFactGuidedResponse.Issue(initial, 7, parsed, [anchor.Baseline.CandidateIds[0]],
            [Evidence(0), evidence], [new(0, Historical(fact))]);
        return (Install(initial, response, true), response);
    }

    /// <summary>Checks that a historical metadata lookup requires separate source delivery rather than producing virtual proof.</summary>
    [Fact]
    public void Historical_metadata_requires_source_context_instead_of_successful_delivery()
    {
        var (state, _) = Fixture();
        var fact = state.Anchor.OriginalFacts[0];
        var delivery = new TimelineFactGuidedContextDelivery(state.Anchor, new() { MaximumToolReplyBytes = 1 });
        Assert.DoesNotContain(fact, state.ActiveHistory);
        var result = Assert.IsType<TimelineFactGuidedContextReturn.HistoricalContextRequired>(
            delivery.PrepareReturn(state, Historical(fact), fact with { }));
        Assert.Equal(new TimelineFactHistoricalId(fact.Id), result.FactId);
        Assert.IsType<TimelineFactGuidedContextReturn.Unavailable>(
            delivery.PrepareReturn(state, Historical(fact), fact with { SourceQuote = "different" }));
        Assert.Empty(delivery.PreparedReturns);
        Assert.Equal(new[] { "FactId" }, result.GetType().GetProperties().Select(x => x.Name));
    }

    /// <summary>Checks preservation of literal origins, guided ownership, and the original local cause mapping.</summary>
    [Fact]
    public void Selected_original_proof_preserves_literal_origins_guided_owner_and_original_local_cause_mapping()
    {
        var (state, response) = Fixture();
        var original = response.Outputs[1];
        var delivery = new TimelineFactGuidedContextDelivery(state.Anchor);
        Assert.Empty(delivery.PreparedReturns);
        var result = Prepared(delivery, state, original);
        var payload = result.Payload;
        Assert.Equal("RetainedVirtualModelProof", payload.Kind);
        Assert.Equal(original.Id, payload.OutputId);
        Assert.Equal(response.Id, payload.ResponseId);
        Assert.Equal(7, payload.BatchId);
        Assert.Equal(1, payload.LocalIndex);
        Assert.Null(payload.PreviousSuccessfulReturnId);
        var proof = Assert.IsType<TimelineFactGuidedVirtualProofPayload>(payload.Proof);
        Assert.Equal(original.Addition, proof.Addition);
        Assert.Equal("  original literal claim  ", proof.Addition.Claim);
        Assert.Equal("literal quote", proof.Addition.SourceQuote);
        Assert.Equal(JsonSerializer.Serialize(original.Evidence), JsonSerializer.Serialize(proof.Evidence));
        Assert.Equal("EXTRACTION:original", Assert.Single(proof.Evidence.ImportedOrigins).AnswerReference);
        var guided = Assert.Single(proof.Evidence.GuidedOrigins);
        Assert.Equal(state.Anchor.Baseline.CandidateIds[1], guided.Reference.Candidate);
        Assert.NotEqual(Assert.Single(response.Assignments), guided.Reference.Candidate);
        Assert.Equal("GUIDED", guided.Reference.Namespace);
        Assert.Equal(response.ParsedResponse.GetRawText(), proof.OriginalResponse.ParsedResponse.GetRawText());
        Assert.Equal(response.Id, proof.OriginalResponse.ResponseId);
        Assert.Equal(response.BatchId, proof.OriginalResponse.BatchId);
        Assert.Equal(response.Assignments, proof.OriginalResponse.Assignments);
        Assert.Equal(response.Outputs.Select(x => x.Id), proof.OriginalResponse.OutputMappings.Select(x => x.OutputId));
        Assert.Equal(new[] { 0, 1 }, proof.OriginalResponse.OutputMappings.Select(x => x.LocalIndex));
        var intent = Assert.Single(proof.OriginalResponse.IntentMappings);
        Assert.Equal(0, intent.LocalIndex);
        Assert.Equal(response.Outputs[0].Id, intent.Cause); // Not the selected output at local index 1.
        Assert.Equal(new("Historical", state.Anchor.OriginalFacts[0].Id, null), intent.Target);
        Assert.Same(payload, Assert.Single(delivery.PreparedReturns));
    }

    /// <summary>Checks that the explicit wire shape excludes the anchor and unrelated catalogue data.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Explicit_wire_projection_excludes_anchor_state_and_unrelated_response_catalogue(bool web)
    {
        var (state, response) = Fixture();
        var unrelated = Response(state);
        state = Install(state, unrelated);
        var payload = Prepared(new(state.Anchor), state, response.Outputs[1]).Payload;
        var options = web ? JsonSerializerOptions.Web : JsonSerializerOptions.Default;
        var json = JsonSerializer.SerializeToElement(payload, options);
        var names = new[] { "Kind", "ReturnId", "OutputId", "ResponseId", "BatchId", "LocalIndex", "PreviousSuccessfulReturnId", "Proof" };
        Assert.Equal(names.Select(x => WireName(x, web)), json.EnumerateObject().Select(x => x.Name));
        Assert.DoesNotContain(state.Anchor.Id.ToString(), json.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(unrelated.Id.ToString(), json.GetRawText(), StringComparison.OrdinalIgnoreCase);
        var projected = json.GetProperty(WireName("Proof", web));
        Assert.Equal(3, projected.EnumerateObject().Count());
        Assert.Equal(6, projected.GetProperty(WireName("OriginalResponse", web)).EnumerateObject().Count());
        var guided = projected.GetProperty(WireName("Evidence", web)).GetProperty(WireName("GuidedOrigins", web))[0];
        Assert.Equal(new[] { "Reference", "Start", "Length", "Quote" }.Select(x => WireName(x, web)),
            guided.EnumerateObject().Select(x => x.Name)); // Metadata/span only, not the actual answer catalogue.
        foreach (var forbidden in new[] { "Anchor", "Baseline", "Catalogue", "Responses", "ActiveHistory", "Ready", "Validated" })
            Assert.DoesNotContain("\"" + WireName(forbidden, web) + "\":", json.GetRawText());
    }

    /// <summary>Checks the namespace and original output ID of virtual invalidation targets.</summary>
    [Fact]
    public void Virtual_intent_targets_have_explicit_namespace_and_original_output_identity()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var first = Response(initial);
        var state = Install(initial, first);
        var target = first.Outputs[0].Id;
        var parsed = new TimelineFactReviewResult { Additions = [Addition()],
            Invalidations = [new(target.Value, "virtual reason", 0)], InvalidationAssessments = [Assessment(target.Value)] };
        var response = TimelineFactGuidedResponse.Issue(state, 7, parsed, state.Anchor.Baseline.CandidateIds,
            [Evidence(0)], [new(0, new TimelineFactGuidedReference.Virtual(target))]);
        state = state.Prepare(state.Anchor, state.Identity, [response], [response.Outputs[0].Id], [response.Intents[0].Id]).Next;
        var mapping = Assert.Single(Prepared(new(state.Anchor), state, response.Outputs[0]).Payload.Proof!.OriginalResponse.IntentMappings);
        Assert.Equal(new("Virtual", target.Value, target.SessionId), mapping.Target);
        Assert.Equal(response.Outputs[0].Id, mapping.Cause);
    }

    /// <summary>Retains proof after withdrawal but limits repeat delivery to the same conversation.</summary>
    [Fact]
    public void Withdrawn_proof_resolves_but_is_not_active_and_repeats_are_conversation_local()
    {
        var (state, response) = Fixture();
        var original = response.Outputs[1];
        var delivery = new TimelineFactGuidedContextDelivery(state.Anchor);
        var snapshot = delivery.PreparedReturns;
        var first = Prepared(delivery, state, original).Payload;
        var withdrawn = state.Prepare(state.Anchor, state.Identity, [], [], []).Next;
        Assert.DoesNotContain(Virtual(original), TimelineFactGuidedContextResolver.Discover(withdrawn, withdrawn.Anchor));
        var repeat = Prepared(delivery, withdrawn, original).Payload;
        Assert.Equal("PreviousSuccessfulVirtualProofReturn", repeat.Kind);
        Assert.Equal(first.ReturnId, repeat.PreviousSuccessfulReturnId);
        Assert.NotEqual(first.ReturnId, repeat.ReturnId);
        Assert.Equal(first.OutputId, repeat.OutputId);
        Assert.Null(repeat.Proof);
        var third = Prepared(delivery, withdrawn, original).Payload;
        Assert.Equal(first.ReturnId, third.PreviousSuccessfulReturnId); // Always refers to the full successful payload.
        Assert.Equal(3, delivery.PreparedReturns.Count);
        Assert.Empty(snapshot);
        var fresh = new TimelineFactGuidedContextDelivery(state.Anchor);
        Assert.Empty(fresh.PreparedReturns);
        Assert.NotNull(Prepared(fresh, withdrawn, original).Payload.Proof);
        Assert.Same(original, withdrawn.Catalogue[1]);
        Assert.Equal(2, state.ActiveOutputs.Count);
        Assert.Empty(withdrawn.ActiveOutputs);
    }

    /// <summary>Rejects matching values from a different anchor rather than using them to resolve an original reference.</summary>
    [Fact]
    public void Lookalike_anchor_with_same_session_and_values_cannot_resolve_known_original_references()
    {
        var (state, response) = Fixture();
        var lookalike = new TimelineFactGuidedAnchor(state.Anchor.SessionId, state.Anchor.Baseline, state.Anchor.OriginalFacts);
        var delivery = new TimelineFactGuidedContextDelivery(lookalike);
        Assert.IsType<TimelineFactGuidedContextReturn.Unavailable>(delivery.PrepareReturn(state, Virtual(response.Outputs[1])));
        Assert.IsType<TimelineFactGuidedContextReturn.Unavailable>(delivery.PrepareReturn(state, Historical(state.Anchor.OriginalFacts[0])));
        Assert.Empty(delivery.PreparedReturns);
    }

    /// <summary>Requires separate full deliveries for distinct responses even when claim and indices match.</summary>
    [Fact]
    public void Same_claim_batch_and_local_index_in_different_responses_require_distinct_full_returns()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var first = Response(initial);
        var one = Install(initial, first);
        var second = Response(one);
        var state = Install(one, second);
        var delivery = new TimelineFactGuidedContextDelivery(state.Anchor);
        Assert.Equal(first.Outputs[0].Addition, second.Outputs[0].Addition);
        var a = Prepared(delivery, state, first.Outputs[0]).Payload;
        var b = Prepared(delivery, state, second.Outputs[0]).Payload;
        Assert.NotNull(a.Proof);
        Assert.NotNull(b.Proof);
        Assert.NotEqual(a.OutputId, b.OutputId);
        Assert.NotEqual(a.ResponseId, b.ResponseId);
        Assert.Null(b.PreviousSuccessfulReturnId);
        Assert.Equal(2, delivery.PreparedReturns.Count);
    }

    /// <summary>Checks that unavailable requests cannot create or borrow successful delivery records.</summary>
    [Theory]
    [InlineData("historical-output-guid")]
    [InlineData("virtual-historical-guid")]
    [InlineData("foreign-reference-session")]
    [InlineData("unknown")]
    [InlineData("foreign-anchor")]
    [InlineData("foreign-session-state")]
    [InlineData("unexpected-historical")]
    public void Unavailable_requests_cannot_create_or_reuse_success_records(string problem)
    {
        var (state, response) = Fixture();
        var original = response.Outputs[1];
        var delivery = new TimelineFactGuidedContextDelivery(state.Anchor);
        var first = Prepared(delivery, state, original).Payload;
        TimelineFactGuidedReference reference = problem switch
        {
            "historical-output-guid" => new TimelineFactGuidedReference.Historical(new(original.Id.Value)),
            "virtual-historical-guid" => new TimelineFactGuidedReference.Virtual(new(state.Anchor.SessionId, state.Anchor.OriginalFacts[0].Id)),
            "foreign-reference-session" => new TimelineFactGuidedReference.Virtual(new(Guid.NewGuid(), original.Id.Value)),
            "unknown" => new TimelineFactGuidedReference.Virtual(new(state.Anchor.SessionId, Guid.NewGuid())),
            _ => Virtual(original)
        };
        var supplied = problem switch
        {
            "foreign-anchor" => TimelineFactGuidedEffectiveState.Empty(new(state.Anchor.SessionId, state.Anchor.Baseline, state.Anchor.OriginalFacts)),
            "foreign-session-state" => TimelineFactGuidedEffectiveState.Empty(Anchor()),
            _ => state
        };
        Assert.IsType<TimelineFactGuidedContextReturn.Unavailable>(delivery.PrepareReturn(supplied, reference,
            problem == "unexpected-historical" ? state.Anchor.OriginalFacts[0] : null));
        Assert.Same(first, Assert.Single(delivery.PreparedReturns));
        Assert.Equal(first.ReturnId, Prepared(delivery, state, original).Payload.PreviousSuccessfulReturnId);
    }

    /// <summary>Accepts exact serialized byte sizes under both naming policies without tracking an oversized return.</summary>
    [Fact]
    public void Exact_default_and_web_byte_boundary_is_inclusive_and_one_byte_less_fails_without_tracking()
    {
        var (state, response) = Fixture();
        var original = response.Outputs[1];
        var sample = Prepared(new(state.Anchor), state, original);
        var maximum = Math.Max(JsonSerializer.SerializeToUtf8Bytes(sample.Payload).Length,
            JsonSerializer.SerializeToUtf8Bytes(sample.Payload, JsonSerializerOptions.Web).Length);
        Assert.Equal(maximum, sample.SerializedBytes);
        var exact = new TimelineFactGuidedContextDelivery(state.Anchor, new() { MaximumToolReplyBytes = maximum });
        Assert.Equal(maximum, Prepared(exact, state, original).SerializedBytes);
        var smaller = new TimelineFactGuidedContextDelivery(state.Anchor, new() { MaximumToolReplyBytes = maximum - 1 });
        Assert.Throws<TimelineFactConflictException>(() => smaller.PrepareReturn(state, Virtual(original)));
        Assert.Empty(smaller.PreparedReturns);
        Assert.NotNull(Prepared(smaller, state, response.Outputs[0]).Payload.Proof); // Failure did not poison another output.
    }

    /// <summary>Rejects excessive proof bytes rather than truncating them or damaging prior delivery records.</summary>
    [Fact]
    public void Oversized_proof_preserves_prior_success_and_original_source_without_truncation()
    {
        var (state, response) = Fixture();
        var delivery = new TimelineFactGuidedContextDelivery(state.Anchor);
        var first = Prepared(delivery, state, response.Outputs[1]).Payload;
        var large = TimelineFactGuidedResponse.Issue(state, 7,
            new() { Additions = [Addition(new string('x', new TimelineFactReviewOptions().MaximumToolReplyBytes))] },
            state.Anchor.Baseline.CandidateIds, [Evidence(0)], []);
        var next = Install(state, large);
        var before = large.ParsedResponse.GetRawText();
        Assert.Throws<TimelineFactConflictException>(() => delivery.PrepareReturn(next, Virtual(large.Outputs[0])));
        Assert.Same(first, Assert.Single(delivery.PreparedReturns));
        Assert.Equal(before, large.ParsedResponse.GetRawText());
        Assert.Equal(2, state.Catalogue.Count);
        Assert.Equal(3, next.Catalogue.Count);
        Assert.Equal(first.ReturnId, Prepared(delivery, next, response.Outputs[1]).Payload.PreviousSuccessfulReturnId);
    }

    /// <summary>Requires depth overflow at serialization to fail atomically even for valid frozen provenance.</summary>
    [Fact]
    public void Valid_frozen_json_provenance_can_exceed_wire_depth_and_failure_is_atomic()
    {
        var (state, response) = Fixture();
        var delivery = new TimelineFactGuidedContextDelivery(state.Anchor);
        var first = Prepared(delivery, state, response.Outputs[1]).Payload;
        // Existing freeze clones arbitrary valid JsonElement provenance; it does not serialize its envelope.
        using var document = JsonDocument.Parse(new string('[', 70) + "0" + new string(']', 70), new() { MaxDepth = 128 });
        var deep = TimelineFactGuidedResponse.Issue(state, 7, new() { Additions = [Addition()] },
            state.Anchor.Baseline.CandidateIds, [Evidence(0) with { ExistingProvenance = document.RootElement }], []);
        document.Dispose();
        var next = Install(state, deep);
        var failure = Record.Exception(() => delivery.PrepareReturn(next, Virtual(deep.Outputs[0])));
        Assert.True(failure is JsonException or InvalidOperationException, failure?.ToString() ?? "Expected serialization failure.");
        Assert.Same(first, Assert.Single(delivery.PreparedReturns));
        Assert.NotNull(deep.Outputs[0].Evidence.ExistingProvenance);
        Assert.Equal(first.ReturnId, Prepared(delivery, next, response.Outputs[1]).Payload.PreviousSuccessfulReturnId);
    }

    /// <summary>Checks immutable collections and independent JSON snapshots in returned proof.</summary>
    [Fact]
    public void Returned_collections_and_json_are_deeply_immutable_and_do_not_mutate_original_state()
    {
        var (state, response) = Fixture();
        var before = response.ParsedResponse.GetRawText();
        var delivery = new TimelineFactGuidedContextDelivery(state.Anchor);
        var payload = Prepared(delivery, state, response.Outputs[1]).Payload;
        var proof = payload.Proof!;
        ReadOnly(delivery.PreparedReturns);
        ReadOnly(proof.Evidence.OriginalOrigins);
        ReadOnly(proof.Evidence.ImportedOrigins);
        ReadOnly(proof.Evidence.GuidedOrigins);
        ReadOnly(proof.OriginalResponse.Assignments);
        ReadOnly(proof.OriginalResponse.OutputMappings);
        ReadOnly(proof.OriginalResponse.IntentMappings);
        var detached = proof.OriginalResponse.ParsedResponse.Deserialize<TimelineFactReviewResult>()!;
        detached.Additions.Clear(); detached.Invalidations.Clear(); detached.InvalidationAssessments.Clear();
        var altered = proof with { Addition = proof.Addition with { SourceQuote = "changed" } };
        Assert.NotEqual(altered.Addition, proof.Addition);
        Assert.Equal(before, proof.OriginalResponse.ParsedResponse.GetRawText());
        Assert.Equal(before, response.ParsedResponse.GetRawText());
        Assert.Equal("literal quote", response.Outputs[1].Addition.SourceQuote);
        Assert.Equal(JsonSerializer.Serialize(response.Outputs[1].Evidence), JsonSerializer.Serialize(proof.Evidence));
        Assert.Equal(2, state.ActiveOutputs.Count);
        Assert.Single(state.SelectedIntents);
    }

    /// <summary>Rejects byte limit settings that remove or raise the built-in ceiling.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(131073)]
    public void Options_cannot_disable_or_raise_existing_maximum(int bytes)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new TimelineFactGuidedContextDelivery(Anchor(),
            new() { MaximumToolReplyBytes = bytes }));

    /// <summary>Checks collection immutability through the exposed list interfaces.</summary>
    private static void ReadOnly<T>(IReadOnlyList<T> values)
        => Assert.Throws<NotSupportedException>(() => ((IList<T>)values).Clear());
}
