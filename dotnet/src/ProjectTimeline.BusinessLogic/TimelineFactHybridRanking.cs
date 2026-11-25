namespace ProjectTimeline.BusinessLogic;

/// <summary>Combines independently ranked lexical and semantic candidate identifiers.</summary>
public static class TimelineFactHybridRanking
{
    /// <summary>Offset that dampens the contribution of the highest ranks in reciprocal rank fusion.</summary>
    private const int RankOffset = 60;

    /// <summary>Fuses channel ranks rather than comparing incompatible lexical and cosine scores.</summary>
    public static IReadOnlyList<Guid> Fuse(IReadOnlyList<Guid> lexical, IReadOnlyList<Guid> semantic, int limit)
    {
        ArgumentNullException.ThrowIfNull(lexical);
        ArgumentNullException.ThrowIfNull(semantic);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        // A fact found in both channels earns a contribution from each.
        var scores = new Dictionary<Guid, double>();
        Add(lexical);
        Add(semantic);
        return scores.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key)
            .Take(limit).Select(pair => pair.Key).ToArray();

        // Assign one rank per distinct fact within this channel, without gaps for duplicates.
        void Add(IReadOnlyList<Guid> channel)
        {
            var seen = new HashSet<Guid>();
            var rank = 0;
            foreach (var id in channel)
            {
                if (!seen.Add(id)) continue;
                rank++;
                scores[id] = scores.GetValueOrDefault(id) + 1d / (RankOffset + rank);
            }
        }
    }
}
