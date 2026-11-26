using ProjectTimeline.BusinessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests how lexical and semantic rankings combine without mutating the input lists.</summary>
public sealed class TimelineFactHybridRankingTests
{
    /// <summary>First identifier in the deterministic tie order.</summary>
    private static readonly Guid A = new("00000000-0000-0000-0000-000000000001");

    /// <summary>Second identifier in the deterministic tie order.</summary>
    private static readonly Guid B = new("00000000-0000-0000-0000-000000000002");

    /// <summary>Identifier shared by both channels in the combined ranking cases.</summary>
    private static readonly Guid C = new("00000000-0000-0000-0000-000000000003");

    /// <summary>Verifies that channel order does not affect the result and that a shared hit outranks either first-place hit alone.</summary>
    [Fact]
    public void BothChannelsHaveEqualWeightAndAgreementRanksFirst()
    {
        // Give each channel a different first hit, but let both return C in second place.
        var lexical = new[] { A, C };
        var semantic = new[] { B, C };
        Assert.Equal(new[] { C, A, B }, TimelineFactHybridRanking.Fuse(lexical, semantic, 3));
        Assert.Equal(TimelineFactHybridRanking.Fuse(lexical, semantic, 3),
            TimelineFactHybridRanking.Fuse(semantic, lexical, 3));
        Assert.Equal(new[] { A, C }, lexical);
        Assert.Equal(new[] { B, C }, semantic);
    }

    /// <summary>Checks that lexical-only and vector-only hits retain their original order and that two empty lists yield no hits.</summary>
    [Fact]
    public void SingleChannelKeepsItsRankingIncludingVectorOnlyHits()
    {
        Assert.Equal(new[] { C, A }, TimelineFactHybridRanking.Fuse([C, A], [], 2));
        Assert.Equal(new[] { B, A }, TimelineFactHybridRanking.Fuse([], [B, A], 2));
        Assert.Empty(TimelineFactHybridRanking.Fuse([], [], 2));
    }

    /// <summary>Compares the result with and without repeated identifiers in the same channel.</summary>
    [Fact]
    public void DuplicatesDoNotInflateScoresOrConsumeRanks()
    {
        Assert.Equal(TimelineFactHybridRanking.Fuse([A, C], [B, C], 3),
            TimelineFactHybridRanking.Fuse([A, A, C], [B, C, C], 3));
    }

    /// <summary>Checks the final result limit, identifier-based tie breaks, and rejection of a zero limit.</summary>
    [Fact]
    public void LimitIsAppliedAfterFusionWithStableIdentifierTies()
    {
        Assert.Equal(new[] { C, A }, TimelineFactHybridRanking.Fuse([A, C], [B, C], 2));
        Assert.Equal(new[] { A }, TimelineFactHybridRanking.Fuse([B], [A], 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelineFactHybridRanking.Fuse([A], [B], 0));
    }
}
