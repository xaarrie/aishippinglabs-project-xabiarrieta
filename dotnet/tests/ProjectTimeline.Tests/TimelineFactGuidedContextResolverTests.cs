using System.Reflection;
using ProjectTimeline.BusinessLogic;
using Xunit;
using static ProjectTimeline.Tests.TimelineFactGuidedEffectiveStateTests;

namespace ProjectTimeline.Tests;

/// <summary>Tests exact reference resolution and active discovery at the guided fact context boundary.</summary>
public sealed class TimelineFactGuidedContextResolverTests
{
    /// <summary>Shows that a historical match proves original metadata membership, not source completeness or freshness.</summary>
    [Fact]
    public void Historical_lookup_proves_only_original_metadata_membership_not_full_source_or_freshness()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var fact = initial.Anchor.OriginalFacts[0];
        var reference = Historical(fact);
        var context = Assert.IsType<TimelineFactGuidedContext.HistoricalContextRequired>(
            TimelineFactGuidedContextResolver.Resolve(initial, initial.Anchor, reference, fact with { }));
        Assert.Same(fact, context.Fact);
        var response = Response(initial, true);
        // Deactivate the fact to distinguish discoverability from proof of original membership.
        var next = Install(initial, response, true);
        Assert.DoesNotContain(reference, TimelineFactGuidedContextResolver.Discover(next, next.Anchor));
        var deactivated = Assert.IsType<TimelineFactGuidedContext.HistoricalContextRequired>(
            TimelineFactGuidedContextResolver.Resolve(next, next.Anchor, reference));
        Assert.Same(fact, deactivated.Fact);
        foreach (var wrong in new[] { fact with { Claim = "changed" }, fact with { SourceQuote = "changed" },
            fact with { EntryId = Guid.NewGuid() }, fact with { SourceFingerprint = "changed" },
            fact with { CreationReviewId = Guid.NewGuid() }, fact with { ClarificationEvidence = "different" } })
            Assert.IsType<TimelineFactGuidedContext.Unavailable>(
                TimelineFactGuidedContextResolver.Resolve(next, next.Anchor, reference, wrong));
        Assert.IsType<TimelineFactGuidedContext.Unavailable>(TimelineFactGuidedContextResolver.Resolve(next, next.Anchor, Historical(Fact())));
    }

    /// <summary>Requires the original response and proof to remain resolvable after a virtual output stops being discoverable.</summary>
    [Fact]
    public void Withdrawn_virtual_proof_resolves_exact_original_values_but_is_never_discovered_active()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var response = Response(initial);
        var installed = Install(initial, response);
        var withdrawn = installed.Prepare(installed.Anchor, installed.Identity, [], [], []).Next;
        var reference = new TimelineFactGuidedReference.Virtual(response.Outputs[0].Id);
        var before = Assert.IsType<TimelineFactGuidedContext.VirtualProof>(
            TimelineFactGuidedContextResolver.Resolve(installed, installed.Anchor, reference));
        var after = Assert.IsType<TimelineFactGuidedContext.VirtualProof>(
            TimelineFactGuidedContextResolver.Resolve(withdrawn, withdrawn.Anchor, reference));
        Assert.Same(response.Outputs[0], before.Proof);
        Assert.Same(before.Proof, after.Proof);
        Assert.Equal(response.Id, after.Proof.ResponseId);
        Assert.Same(response, after.OriginalResponse);
        Assert.Equal(response.ParsedResponse.GetRawText(), after.OriginalResponse.ParsedResponse.GetRawText());
        Assert.Equal(response.Assignments, after.OriginalResponse.Assignments);
        Assert.Equal(0, after.Proof.LocalIndex);
        Assert.Equal("literal quote", after.Proof.Addition.SourceQuote);
        Assert.Equal(response.Outputs[0].Evidence, after.Proof.Evidence);
        Assert.Contains(reference, TimelineFactGuidedContextResolver.Discover(installed, installed.Anchor));
        var discovery = TimelineFactGuidedContextResolver.Discover(withdrawn, withdrawn.Anchor);
        Assert.DoesNotContain(reference, discovery);
        Assert.All(discovery, x => Assert.IsType<TimelineFactGuidedReference.Historical>(x));
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedReference>)discovery).Clear());
    }

    /// <summary>Rejects mismatched reference types, unknown IDs, and foreign anchors rather than guessing by value.</summary>
    [Fact]
    public void Typed_namespaces_unknown_identity_and_foreign_anchors_never_fall_back_to_text_or_guid_guessing()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var response = Response(initial);
        var state = Install(initial, response);
        var id = response.Outputs[0].Id;
        var references = new TimelineFactGuidedReference[]
        {
            new TimelineFactGuidedReference.Historical(new(id.Value)),
            new TimelineFactGuidedReference.Virtual(new(state.Anchor.SessionId, state.Anchor.OriginalFacts[0].Id)),
            new TimelineFactGuidedReference.Virtual(new(Guid.NewGuid(), id.Value)),
            new TimelineFactGuidedReference.Virtual(new(state.Anchor.SessionId, Guid.NewGuid()))
        };
        foreach (var reference in references)
            Assert.IsType<TimelineFactGuidedContext.Unavailable>(TimelineFactGuidedContextResolver.Resolve(state, state.Anchor, reference));
        var valid = new TimelineFactGuidedReference.Virtual(id);
        Assert.IsType<TimelineFactGuidedContext.Unavailable>(
            TimelineFactGuidedContextResolver.Resolve(state, state.Anchor, valid, state.Anchor.OriginalFacts[0]));
        var foreign = new TimelineFactGuidedAnchor(state.Anchor.SessionId, state.Anchor.Baseline, state.Anchor.OriginalFacts);
        Assert.IsType<TimelineFactGuidedContext.Unavailable>(TimelineFactGuidedContextResolver.Resolve(state, foreign, valid));
        Assert.IsType<TimelineFactGuidedContext.Unavailable>(
            TimelineFactGuidedContextResolver.Resolve(state, foreign, Historical(state.Anchor.OriginalFacts[0])));
        Assert.Throws<ArgumentException>(() => TimelineFactGuidedContextResolver.Discover(state, foreign));
    }

    /// <summary>Uses reflection to protect the internal value model from persistence, agent, and readiness concerns.</summary>
    [Fact]
    public void Value_boundary_has_no_persistence_native_agent_delivery_or_readiness_dependencies()
    {
        var types = new[] { typeof(TimelineFactGuidedEffectiveState), typeof(TimelineFactGuidedAnchor),
            typeof(TimelineFactGuidedResponse), typeof(TimelineFactGuidedContextResolver), typeof(TimelineFactGuidedOutputProof) };
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var dependencies = types.SelectMany(t => t.GetFields(flags).Select(f => f.FieldType)
            .Concat(t.GetMethods(flags).SelectMany(m => m.GetParameters().Select(p => p.ParameterType)))
            .Concat(t.GetConstructors(flags).SelectMany(c => c.GetParameters().Select(p => p.ParameterType)))).ToArray();
        foreach (var forbidden in new[] { "DbContext", "HttpClient", "Transaction", "Agent", "ServiceProvider" })
            Assert.DoesNotContain(dependencies, t => t.Name.Contains(forbidden, StringComparison.Ordinal));
        Assert.All(types, t => Assert.False(t.IsPublic));
        Assert.DoesNotContain(types.SelectMany(t => t.GetProperties(flags)), p =>
            p.Name.Contains("Validated", StringComparison.Ordinal) || p.Name.Contains("Delivered", StringComparison.Ordinal)
            || p.Name.Contains("Ready", StringComparison.Ordinal));
    }
}
