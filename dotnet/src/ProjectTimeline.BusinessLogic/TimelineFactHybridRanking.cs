namespace ProjectTimeline.BusinessLogic;

/// <summary>Combines independently ranked lexical and semantic candidate identifiers.</summary>
public static class TimelineFactHybridRanking
{
    // Reciprocal rank fusion avoids comparing incompatible lexical and cosine score scales.
    private const int RankOffset = 60;

    public static IReadOnlyList<Guid> Fuse(IReadOnlyList<Guid> lexical, IReadOnlyList<Guid> semantic, int limit)
    {
        ArgumentNullException.ThrowIfNull(lexical);
        ArgumentNullException.ThrowIfNull(semantic);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var scores = new Dictionary<Guid, double>();
        Add(lexical);
        Add(semantic);
        return scores.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key)
            .Take(limit).Select(pair => pair.Key).ToArray();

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
