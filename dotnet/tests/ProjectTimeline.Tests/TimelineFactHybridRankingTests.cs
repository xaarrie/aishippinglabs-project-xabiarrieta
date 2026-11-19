using ProjectTimeline.BusinessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class TimelineFactHybridRankingTests
{
    private static readonly Guid A = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid B = new("00000000-0000-0000-0000-000000000002");
    private static readonly Guid C = new("00000000-0000-0000-0000-000000000003");

    [Fact]
    public void BothChannelsHaveEqualWeightAndAgreementRanksFirst()
    {
        var lexical = new[] { A, C };
        var semantic = new[] { B, C };
        Assert.Equal(new[] { C, A, B }, TimelineFactHybridRanking.Fuse(lexical, semantic, 3));
        Assert.Equal(TimelineFactHybridRanking.Fuse(lexical, semantic, 3),
            TimelineFactHybridRanking.Fuse(semantic, lexical, 3));
        Assert.Equal(new[] { A, C }, lexical);
        Assert.Equal(new[] { B, C }, semantic);
    }

    [Fact]
    public void SingleChannelKeepsItsRankingIncludingVectorOnlyHits()
    {
        Assert.Equal(new[] { C, A }, TimelineFactHybridRanking.Fuse([C, A], [], 2));
        Assert.Equal(new[] { B, A }, TimelineFactHybridRanking.Fuse([], [B, A], 2));
        Assert.Empty(TimelineFactHybridRanking.Fuse([], [], 2));
    }

    [Fact]
    public void DuplicatesDoNotInflateScoresOrConsumeRanks()
    {
        Assert.Equal(TimelineFactHybridRanking.Fuse([A, C], [B, C], 3),
            TimelineFactHybridRanking.Fuse([A, A, C], [B, C, C], 3));
    }

    [Fact]
    public void LimitIsAppliedAfterFusionWithStableIdentifierTies()
    {
        Assert.Equal(new[] { C, A }, TimelineFactHybridRanking.Fuse([A, C], [B, C], 2));
        Assert.Equal(new[] { A }, TimelineFactHybridRanking.Fuse([B], [A], 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelineFactHybridRanking.Fuse([A], [B], 0));
    }
}
