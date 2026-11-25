using Microsoft.EntityFrameworkCore;
using Pgvector;
using Pgvector.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Hybrid retrieval portion of timeline-wide fact information search.</summary>
public sealed partial class TimelineFactInformationSearch
{
    /// <summary>Maximum candidates contributed by each retrieval channel before fusion.</summary>
    private const int HybridCandidateLimit = 100;

    /// <summary>Stored embedding model compatible with this hybrid search path.</summary>
    private const string HybridEmbeddingModel = "text-embedding-3-small";

    /// <summary>Explicit user-search path. Legacy and reconciliation retrieval remain lexical.</summary>
    public async Task<TimelineFactInformationEvidence> SearchHybridAsync(string question,
        ICustomEmbeddingClient? embeddings, int limit = 20, CancellationToken ct = default)
    {
        var revision = await AuthorizeAsync(ct);
        ValidateQuestion(question);
        if (limit is < 1 or > MaximumResults) throw new ArgumentOutOfRangeException(nameof(limit));

        // Lexical retrieval remains available even if usable embeddings or a query vector are absent.
        var lexical = await SearchQuery(TimelineFactSearch.Terms(question), HybridCandidateLimit + 1).ToListAsync(ct);
        var warnings = new List<string>();
        var eligible = Effective().Where(x => x.Fact.Embedding != null && x.Fact.EmbeddingModel == HybridEmbeddingModel);
        var effectiveCount = await Effective().CountAsync(ct);
        var vectorMapped = db.Model.FindEntityType(typeof(TimelineFact))?.FindProperty(nameof(TimelineFact.Embedding)) is not null;
        var eligibleCount = 0;
        if (vectorMapped)
        {
            if (db.Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory")
            {
                var rows = await eligible.ToListAsync(ct);
                eligibleCount = rows.Count(x => double.IsFinite(
                    CosineDistance(x.Fact.Embedding!.ToArray(), x.Fact.Embedding!.ToArray())));
            }
            else
                eligibleCount = await UsableHybridVectors().CountAsync(ct);
        }

        if (!vectorMapped)
            warnings.Add("Vector retrieval is unsupported by this storage provider; lexical fallback was used.");
        if (eligibleCount < effectiveCount)
            warnings.Add("Partial vector coverage: some effective facts have missing, incompatible or unusable embeddings; those facts remain eligible for lexical matching.");

        float[]? vector = null;
        if (embeddings is null)
            warnings.Add("Query embeddings unavailable; lexical fallback was used.");
        else if (eligibleCount > 0)
        {
            try
            {
                vector = await embeddings.EmbedAsync(question, ct);
                TimelineFactProcessing.ValidateVector(vector);
            }
            catch (TimelineFactProviderException)
            {
                ct.ThrowIfCancellationRequested();
                vector = null;
                warnings.Add("Query embeddings unavailable; lexical fallback was used.");
            }
        }
        // Provider latency cannot preserve revoked access or an obsolete evidence revision.
        await EnsureRevisionAsync(revision, ct);
        List<TimelineFactSearchHit> semantic = [];
        if (vector is not null)
        {
            if (db.Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory")
            {
                // Offline numerical test seam only; not proof of PostgreSQL execution or query plans.
                var rows = await eligible.ToListAsync(ct);
                var ranked = rows.Select(row => (Row: row, Distance: CosineDistance(row.Fact.Embedding!.ToArray(), vector)))
                    .Where(x => double.IsFinite(x.Distance)).OrderBy(x => x.Distance).ThenBy(x => x.Row.Fact.Id)
                    .Take(HybridCandidateLimit + 1);
                var project = ResearchHit.Compile();
                semantic = ranked.Select(x => project(x.Row)).ToList();
            }
            else
                semantic = await HybridVectorQuery(new Vector(vector), HybridCandidateLimit + 1).ToListAsync(ct);
        }

        // Fuse ranks only; lexical relevance and cosine distance are not on the same scale.
        var candidates = lexical.Take(HybridCandidateLimit).Concat(semantic.Take(HybridCandidateLimit))
            .DistinctBy(x => x.Id).ToDictionary(x => x.Id);
        var ids = TimelineFactHybridRanking.Fuse(lexical.Take(HybridCandidateLimit).Select(x => x.Id).ToArray(),
            semantic.Take(HybridCandidateLimit).Select(x => x.Id).ToArray(), limit);
        var truncated = lexical.Count > HybridCandidateLimit || semantic.Count > HybridCandidateLimit || candidates.Count > limit;
        var coverage = await CoverageAsync(truncated, ct, hybrid: true);
        await EnsureRevisionAsync(revision, ct);
        return new(ids.Select(id => candidates[id]).ToArray(),
            coverage with { Warnings = coverage.Warnings.Concat(warnings).ToArray() }, revision);
    }

    /// <summary>Filters effective rows to compatible vectors whose self-distance is in the cosine range.</summary>
    private IQueryable<Row> UsableHybridVectors() => Effective()
        .Where(x => x.Fact.Embedding != null && x.Fact.EmbeddingModel == HybridEmbeddingModel)
        // A zero vector has undefined cosine distance, including to itself.
        .Where(x => x.Fact.Embedding!.CosineDistance(x.Fact.Embedding!) >= 0
            && x.Fact.Embedding!.CosineDistance(x.Fact.Embedding!) <= 2);

    /// <summary>Queries compatible effective facts by increasing valid cosine distance, then by fact ID.</summary>
    private IQueryable<TimelineFactSearchHit> HybridVectorQuery(Vector vector, int take) => Effective()
        .Where(x => x.Fact.Embedding != null && x.Fact.EmbeddingModel == HybridEmbeddingModel)
        // Zero vectors produce NaN cosine distances and must never outrank valid evidence.
        .Where(x => x.Fact.Embedding!.CosineDistance(vector) >= 0 && x.Fact.Embedding!.CosineDistance(vector) <= 2)
        .OrderBy(x => x.Fact.Embedding!.CosineDistance(vector)).ThenBy(x => x.Fact.Id)
        .Take(take).Select(ResearchHit);

    /// <summary>Computes cosine distance for the in-memory test path, with NaN for unusable vectors.</summary>
    private static double CosineDistance(float[] stored, float[] query)
    {
        if (stored.Length != query.Length || stored.Any(x => !float.IsFinite(x))) return double.NaN;
        double dot = 0, left = 0, right = 0;
        for (var i = 0; i < stored.Length; i++)
        {
            dot += (double)stored[i] * query[i];
            left += (double)stored[i] * stored[i];
            right += (double)query[i] * query[i];
        }
        return left == 0 || right == 0 ? double.NaN : Math.Clamp(1 - dot / Math.Sqrt(left * right), 0, 2);
    }
}
