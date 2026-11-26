using System.Reflection;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using Xunit;
using static ProjectTimeline.Tests.TimelineFactGuidedEffectiveStateTests;

namespace ProjectTimeline.Tests;

/// <summary>Tests deterministic, lazy pair selection from prospective guided output identities.</summary>
/// <remarks>Structural fixtures do not convey native ownership or install prepared state.</remarks>
public sealed class TimelineFactGuidedSemanticWorklistTests
{
    /// <summary>Creates structurally identical outputs with distinct IDs for the chosen worklist size.</summary>
    private static TimelineFactGuidedEffectiveState DataState(int count)
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var response = TimelineFactGuidedResponse.Issue(initial, 7,
            new TimelineFactReviewResult { Additions = Enumerable.Range(0, count).Select(_ => Addition()).ToList() },
            initial.Anchor.Baseline.CandidateIds, Enumerable.Range(0, count).Select(Evidence), []);
        // Membership order deliberately differs from catalogue order.
        return initial.Prepare(initial.Anchor, initial.Identity, [response],
            response.Outputs.Select(x => x.Id).Reverse(), []).Next;
    }

    /// <summary>Checks that zero or one active output cannot form a comparison.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Empty_and_singleton_have_no_comparisons(int count)
    {
        var state = DataState(count);
        var worklist = new TimelineFactGuidedSemanticWorklist(state);
        Assert.Equal(state.Identity, worklist.SourceView);
        Assert.Equal(count, worklist.OutputIds.Count);
        Assert.Empty(worklist.Pairs());
    }

    /// <summary>Enumerates each distinct unordered pair once in the original catalogue order.</summary>
    [Fact]
    public void Every_unordered_pair_occurs_once_in_catalogue_order()
    {
        var state = DataState(4);
        var worklist = new TimelineFactGuidedSemanticWorklist(state);
        var ids = state.Catalogue.Select(x => x.Id).ToArray();
        Assert.Equal(ids, worklist.OutputIds);
        var expected = new[]
        {
            new TimelineFactGuidedSemanticPair(state.Identity, ids[0], ids[1]),
            new TimelineFactGuidedSemanticPair(state.Identity, ids[0], ids[2]),
            new TimelineFactGuidedSemanticPair(state.Identity, ids[0], ids[3]),
            new TimelineFactGuidedSemanticPair(state.Identity, ids[1], ids[2]),
            new TimelineFactGuidedSemanticPair(state.Identity, ids[1], ids[3]),
            new TimelineFactGuidedSemanticPair(state.Identity, ids[2], ids[3])
        };
        var pairs = worklist.Pairs().ToArray();
        Assert.Equal(expected, pairs);
        Assert.Equal(6, pairs.Distinct().Count());
        Assert.All(pairs, pair => Assert.NotEqual(pair.Left, pair.Right));
    }

    /// <summary>Requires different output identities to be compared even when their claims are equal.</summary>
    [Fact]
    public void Equal_claims_with_distinct_output_identities_remain_separate()
    {
        var state = DataState(2);
        Assert.Equal(state.Catalogue[0].Addition, state.Catalogue[1].Addition);
        Assert.NotEqual(state.Catalogue[0].Id, state.Catalogue[1].Id);
        var pair = Assert.Single(new TimelineFactGuidedSemanticWorklist(state).Pairs());
        Assert.Equal(state.Catalogue[0].Id, pair.Left);
        Assert.Equal(state.Catalogue[1].Id, pair.Right);
    }

    /// <summary>Requires virtual outputs to be compared even if they target different historical facts.</summary>
    [Fact]
    public void Disjoint_historical_targets_do_not_filter_virtual_comparisons()
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var responses = initial.Anchor.OriginalFacts.Select((fact, index) =>
            TimelineFactGuidedResponse.Issue(initial, index,
                new TimelineFactReviewResult
                {
                    Additions = [Addition()],
                    Invalidations = [new(fact.Id, "structural DATA target", 0)],
                    InvalidationAssessments = [Assessment(fact.Id)]
                }, [initial.Anchor.Baseline.CandidateIds[index]], [Evidence(0)], [new(0, Historical(fact))]))
            .ToArray();
        var state = initial.Prepare(initial.Anchor, initial.Identity, responses,
            responses.SelectMany(x => x.Outputs).Select(x => x.Id),
            responses.SelectMany(x => x.Intents).Select(x => x.Id)).Next;
        Assert.Empty(state.ActiveHistory);
        Assert.NotEqual(responses[0].Intents[0].Target, responses[1].Intents[0].Target);
        var pair = Assert.Single(new TimelineFactGuidedSemanticWorklist(state).Pairs());
        Assert.Equal(responses[0].Outputs[0].Id, pair.Left);
        Assert.Equal(responses[1].Outputs[0].Id, pair.Right);
    }

    /// <summary>Excludes later withdrawals while preserving the earlier pair snapshot.</summary>
    [Fact]
    public void Withdrawn_and_inactive_ids_are_absent_without_mutating_earlier_worklist()
    {
        var state = DataState(4);
        var before = new TimelineFactGuidedSemanticWorklist(state);
        var ids = before.OutputIds;
        var active = new List<TimelineFactGuidedOutputId> { ids[3], ids[1] };
        var next = state.Prepare(state.Anchor, state.Identity, [], active, []).Next;
        var after = new TimelineFactGuidedSemanticWorklist(next);
        active.Clear();
        Assert.Equal(4, next.Catalogue.Count);
        Assert.Equal(new[] { ids[1], ids[3] }, after.OutputIds);
        Assert.Equal(new TimelineFactGuidedSemanticPair(next.Identity, ids[1], ids[3]), Assert.Single(after.Pairs()));
        Assert.Equal(6, before.Pairs().Count());
        var empty = next.Prepare(next.Anchor, next.Identity, [], [], []).Next;
        Assert.Empty(new TimelineFactGuidedSemanticWorklist(empty).Pairs());
        Assert.Single(after.Pairs());
    }

    /// <summary>Checks that the snapshot owns immutable identities and retains no source payload.</summary>
    [Fact]
    public void Snapshot_exposes_read_only_ids_and_retains_only_identity_data()
    {
        var state = DataState(2);
        var worklist = new TimelineFactGuidedSemanticWorklist(state);
        Assert.NotSame(state.ActiveOutputIds, worklist.OutputIds);
        Assert.False(worklist.OutputIds is TimelineFactGuidedOutputId[]);
        var list = Assert.IsAssignableFrom<IList<TimelineFactGuidedOutputId>>(worklist.OutputIds);
        Assert.True(list.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => list[0] = default);
        Assert.Throws<NotSupportedException>(() => list.Add(default));
        var fields = typeof(TimelineFactGuidedSemanticWorklist).GetFields(BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.All(fields, field => Assert.True(field.FieldType == typeof(TimelineFactGuidedViewId)
            || field.FieldType == typeof(IReadOnlyList<TimelineFactGuidedOutputId>)));
        Assert.Equal(state.Identity, Assert.Single(worklist.Pairs()).SourceView);
    }

    /// <summary>Distinguishes sibling views with equal versions and output IDs by exact view identity.</summary>
    [Fact]
    public void Sibling_prospective_views_bind_exact_identity_not_version_or_installed_authority()
    {
        var state = DataState(2);
        var sibling = state.Prepare(state.Anchor, state.Identity, [], state.ActiveOutputIds, []).Next;
        var other = state.Prepare(state.Anchor, state.Identity, [], state.ActiveOutputIds, []).Next;
        var first = new TimelineFactGuidedSemanticWorklist(sibling);
        var second = new TimelineFactGuidedSemanticWorklist(other);
        Assert.Equal(sibling.Identity.Version, other.Identity.Version);
        Assert.NotEqual(first.SourceView, second.SourceView);
        Assert.Equal(first.OutputIds, second.OutputIds);
        Assert.Equal(sibling.Identity, Assert.Single(first.Pairs()).SourceView);
        Assert.Equal(other.Identity, Assert.Single(second.Pairs()).SourceView);
    }

    /// <summary>Checks that each pair enumerator advances independently in the same order.</summary>
    [Fact]
    public void Repeated_and_interleaved_enumerations_are_stable_and_independent()
    {
        var worklist = new TimelineFactGuidedSemanticWorklist(DataState(4));
        var expected = worklist.Pairs().ToArray();
        Assert.Equal(6, expected.Length);
        using var first = worklist.Pairs().GetEnumerator();
        using var second = worklist.Pairs().GetEnumerator();
        Assert.True(first.MoveNext());
        Assert.True(first.MoveNext());
        Assert.True(second.MoveNext());
        Assert.Equal(expected[1], first.Current);
        Assert.Equal(expected[0], second.Current);
        Assert.Equal(expected, worklist.Pairs());
    }

    /// <summary>Bounds the allocation for snapshotting many outputs and reading only the first two pairs.</summary>
    [Fact]
    public void Capture_and_lazy_prefix_do_not_allocate_quadratic_pair_storage()
    {
        var state = DataState(512);
        var start = GC.GetAllocatedBytesForCurrentThread();
        var worklist = new TimelineFactGuidedSemanticWorklist(state);
        var sequence = worklist.Pairs();
        var prefix = sequence.Take(2).ToArray();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(2, prefix.Length);
        Assert.False(sequence is ICollection<TimelineFactGuidedSemanticPair>);
        // 130,816 materialized pairs would require megabytes; an ID snapshot needs kilobytes.
        Assert.InRange(allocated, 0, 256_000);
        Assert.Equal(worklist.OutputIds[0], prefix[0].Left);
        Assert.Equal(worklist.OutputIds[1], prefix[0].Right);
        Assert.Equal(worklist.OutputIds[2], prefix[1].Right);
    }

    /// <summary>Requires the worklist constructor to reject a null state.</summary>
    [Fact]
    public void Null_state_is_rejected_without_inventing_identity_validation_rules()
    {
        Assert.Throws<ArgumentNullException>(() => new TimelineFactGuidedSemanticWorklist(null!));
    }
}
