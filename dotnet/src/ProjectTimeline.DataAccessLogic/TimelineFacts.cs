using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pgvector;
using Microsoft.EntityFrameworkCore;

namespace ProjectTimeline.DataAccessLogic;

/// <summary>Shares source identity, candidate identity and effective-fact rules across the data layer.</summary>
public static class TimelineFactEvidence
{
    /// <summary>Hashes the entry identifiers, sequence number, author and source text.</summary>
    public static string Fingerprint(TimelineEntry entry) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            entry.Id,
            entry.TimelineId,
            entry.EntryNumber,
            entry.AuthorId,
            entry.Title,
            entry.Content
        }))));

    /// <summary>Hashes the claim, entity and literal provenance fields of a candidate.</summary>
    public static string CandidateKey(TimelineFact fact) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            fact.Claim,
            fact.EntityKey,
            fact.EntityType,
            fact.SourceQuote,
            fact.SourceKind
        }))));

    /// <summary>Hashes the ordinally sorted candidate keys so input order does not affect the result.</summary>
    public static string ResultHash(IEnumerable<TimelineFact> facts) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Join("\n", facts.Select(CandidateKey).Order(StringComparer.Ordinal)))));

    /// <summary>Projects an addition into the candidate fields used for evidence checks and identity.</summary>
    public static TimelineFact CandidateEvidence(TimelineFactAddition addition) => new()
    {
        Claim = addition.Claim,
        EntityKey = addition.EntityKey,
        EntityType = addition.EntityType,
        SourceQuote = addition.SourceQuote,
        SourceKind = addition.SourceKind
    };

    /// <summary>Recognizes both the entry-only and generation-specific extraction work keys.</summary>
    public static bool ExtractionKey(TimelineFactJob job) =>
        job.WorkKey == $"extraction:{job.EntryId:N}"
        || job.WorkKey == $"extraction:{job.EntryId:N}:{job.Id:N}";

    /// <summary>Queries valid, accepted facts with durable provenance in the requested timeline and entry range.</summary>
    /// <remarks>The query is translatable and shared by chronology, search, review and embedding work.</remarks>
    public static IQueryable<TimelineFact> Effective(ProjectTimelineDbContext db, Guid timelineId, int? through = null) =>
        from fact in db.TimelineFacts
        join entry in db.TimelineEntries on fact.EntryId equals entry.Id
        where fact.Valid && fact.Status == "Accepted" && entry.TimelineId == timelineId
            && (through == null || entry.EntryNumber <= through)
            // Direct extraction facts must still have their completed job and candidate identity.
            && ((fact.ExtractionJobId != null && fact.CreationReviewId == null && fact.AdditionId == null && fact.CandidateKey != null
                && db.TimelineFactJobs.Any(j => j.Id == fact.ExtractionJobId && j.Kind == "Extraction" && j.State == "Completed"
                    && j.EntryId == fact.EntryId && j.SourceFingerprint == fact.SourceFingerprint && j.ExtractionResultHash != null))
                // Facts from accepted reviews are scoped by the originating review entry as well.
                || (fact.ExtractionJobId == null && fact.CandidateKey == null && fact.AdditionId != null && db.TimelineFactProposals.Any(r =>
                    r.Id == fact.CreationReviewId && r.Status == "Accepted" && db.TimelineEntries.Any(e => e.Id == r.EntryId
                        && e.TimelineId == timelineId && (through == null || e.EntryNumber <= through))))
                // Reconciled generated facts must match their original addition or the current clarification revision.
                || (fact.ExtractionJobId == null && fact.CandidateKey == null && fact.AdditionId == fact.Id
                    && db.TimelineFactProposals.Any(r => r.Id == fact.CreationReviewId && r.Status == "Generated"
                        && r.EntryId == fact.EntryId && r.SourceFingerprint == fact.SourceFingerprint
                        && r.ClarificationEvidence == fact.ClarificationEvidence
                        && db.TimelineFactJobs.Any(j => j.Id == r.Id && j.EntryId == fact.EntryId && j.Kind == "Extraction"
                            && j.FactId == null && j.State == "Completed" && j.SourceFingerprint == fact.SourceFingerprint && j.ExtractionResultHash != null)
                        && db.TimelineFactAdditions.Any(a => a.Id == fact.AdditionId && a.ProposalId == r.Id
                            && (a.Claim == fact.Claim && a.EntityKey == fact.EntityKey && a.EntityType == fact.EntityType
                                && a.SourceQuote == fact.SourceQuote && a.SourceKind == fact.SourceKind
                                || db.Set<TimelineFactClarificationRevision>().Any(v => v.FactId == fact.Id && v.Version == fact.Version
                                    && v.GenerationId == r.Id && v.AdditionId == a.Id && v.Status == fact.Status
                                    && v.Reason == fact.ConflictReason && v.Claim == fact.Claim && v.EntityKey == fact.EntityKey
                                    && v.EntityType == fact.EntityType && v.SourceQuote == fact.SourceQuote && v.SourceKind == fact.SourceKind))))))
        select fact;
}

/// <summary>Stores a timeline claim with its workflow state, literal provenance and optional embedding.</summary>
/// <remarks>Accepted content and provenance are immutable. Record corrections in a new entry.</remarks>
public sealed class TimelineFact : AuditedEntity
{
    /// <summary>Gets or sets the identifier of the source entry.</summary>
    public Guid EntryId { get; set; }

    /// <summary>Gets or sets the originating review or generated proposal, if applicable.</summary>
    public Guid? CreationReviewId { get; set; }

    /// <summary>Gets or sets the originating proposal addition, if applicable.</summary>
    public Guid? AdditionId { get; set; }

    /// <summary>Gets or sets the originating job for facts stored with direct extraction provenance.</summary>
    public Guid? ExtractionJobId { get; set; }

    /// <summary>Gets or sets the candidate hash used for direct extraction provenance.</summary>
    public string? CandidateKey { get; set; }

    /// <summary>Gets or sets the assertion about the entity.</summary>
    public string Claim { get; set; } = "";

    /// <summary>Gets or sets the key identifying the entity in the claim.</summary>
    public string EntityKey { get; set; } = "";

    /// <summary>Gets or sets the entity's classification.</summary>
    public string EntityType { get; set; } = "";

    /// <summary>Gets or sets the verbatim passage that supports the claim.</summary>
    public string SourceQuote { get; set; } = "";

    /// <summary>Gets or sets whether the literal passage comes from the entry or clarification evidence.</summary>
    public string SourceKind { get; set; } = "Entry";

    /// <summary>Gets or sets the fingerprint of the source entry used for the claim.</summary>
    public string SourceFingerprint { get; set; } = "";

    /// <summary>Gets or sets the clarification evidence carried from the originating proposal.</summary>
    public string ClarificationEvidence { get; set; } = "";

    /// <summary>Gets or sets the fact's workflow state, which starts at Draft.</summary>
    /// <remarks>The save guard explicitly promotes facts on the legacy accepted-proposal path.</remarks>
    public string Status { get; set; } = "Draft";

    /// <summary>Gets or sets the concurrency version associated with the current fact.</summary>
    public Guid Version { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets the explanation for an unresolved conflict.</summary>
    public string? ConflictReason { get; set; }

    /// <summary>Gets or sets whether the fact has not been invalidated.</summary>
    public bool Valid { get; set; } = true;

    /// <summary>Gets or sets when the fact was invalidated, in UTC.</summary>
    public DateTime? InvalidatedAtUtc { get; set; }

    /// <summary>Gets or sets the review responsible for the invalidation, if applicable.</summary>
    public Guid? InvalidationReviewId { get; set; }

    /// <summary>Gets or sets the clarification revision responsible for the invalidation, if applicable.</summary>
    public Guid? InvalidationClarificationRevisionId { get; set; }

    /// <summary>Gets or sets the direct cause of an invalidation, when recorded.</summary>
    /// <remarks>Historical invalidations may lack a cause; new invalidations require one. This link does not follow later corrections.</remarks>
    public Guid? InvalidatedByFactId { get; set; }

    /// <summary>Gets or sets the optional stored vector representation of the fact.</summary>
    public Vector? Embedding { get; set; }

    /// <summary>Gets or sets the model associated with the fact's embedding.</summary>
    public string EmbeddingModel { get; set; } = "text-embedding-3-small";

    /// <summary>Gets or sets the UTC timestamp of the embedding, when present.</summary>
    public DateTime? EmbeddedAtUtc { get; set; }
}

/// <summary>Records a directed link from a fact to a related fact.</summary>
public sealed class TimelineFactRelation
{
    /// <summary>Gets or sets the identifier of the fact that owns the relation.</summary>
    public Guid FactId { get; set; }

    /// <summary>Gets or sets the identifier of the related fact.</summary>
    public Guid RelatedFactId { get; set; }
}

/// <summary>Stores a review proposal or a generated extraction ledger for one entry.</summary>
public sealed class TimelineFactProposal : AuditedEntity
{
    /// <summary>Gets or sets the identifier of the source entry.</summary>
    public Guid EntryId { get; set; }

    /// <summary>Gets or sets the timeline revision associated with this proposal.</summary>
    public long ExpectedRevision { get; set; }

    /// <summary>Gets or sets the fingerprint of the source from which the proposal was made.</summary>
    public string SourceFingerprint { get; set; } = "";

    /// <summary>Gets or sets the serialized review questions and any recorded answers.</summary>
    public string QuestionsJson { get; set; } = "[]";

    /// <summary>Gets or sets the serialized clarification evidence associated with the proposal.</summary>
    public string ClarificationEvidence { get; set; } = "";

    /// <summary>Gets or sets the proposal's workflow status.</summary>
    public string Status { get; set; } = "Pending";

    /// <summary>Gets or sets the accepting account, when the proposal has been accepted.</summary>
    public Guid? AcceptedById { get; set; }

    /// <summary>Gets or sets the UTC time of acceptance, when recorded.</summary>
    public DateTime? AcceptedAtUtc { get; set; }

    /// <summary>Gets or sets the proposed or generated facts.</summary>
    public ICollection<TimelineFactAddition> Additions { get; set; } = [];

    /// <summary>Gets or sets the proposed invalidations of existing facts.</summary>
    public ICollection<TimelineFactInvalidation> Invalidations { get; set; } = [];
}

/// <summary>Records a proposed or generated fact and its literal evidence.</summary>
public sealed class TimelineFactAddition : AuditedEntity
{
    /// <summary>Gets or sets the identifier of the proposal that owns the addition.</summary>
    public Guid ProposalId { get; set; }

    /// <summary>Gets or sets the proposed claim text.</summary>
    public string Claim { get; set; } = "";

    /// <summary>Gets or sets the key identifying the entity in the claim.</summary>
    public string EntityKey { get; set; } = "";

    /// <summary>Gets or sets the entity's classification.</summary>
    public string EntityType { get; set; } = "";

    /// <summary>Gets or sets the verbatim passage supporting the addition.</summary>
    public string SourceQuote { get; set; } = "";

    /// <summary>Gets or sets whether the supporting passage comes from the entry or clarification evidence.</summary>
    public string SourceKind { get; set; } = "Entry";
}

/// <summary>Records a proposal to invalidate an existing fact and the reason for doing so.</summary>
public sealed class TimelineFactInvalidation : AuditedEntity
{
    /// <summary>Gets or sets the proposal that requests the invalidation.</summary>
    public Guid ProposalId { get; set; }

    /// <summary>Gets or sets the existing fact targeted by the invalidation.</summary>
    public Guid FactId { get; set; }

    /// <summary>Gets or sets the proposed replacement addition that causes the invalidation, when recorded.</summary>
    public Guid? InvalidatingAdditionId { get; set; }

    /// <summary>Gets or sets the explanation for invalidating the fact.</summary>
    public string Reason { get; set; } = "";
}

/// <summary>Stores extraction or embedding work, including its progress and evidence.</summary>
/// <remarks>Workers acquire and renew leases and handle retries; the entity itself does not run work.</remarks>
public sealed class TimelineFactJob : AuditedEntity
{
    /// <summary>Gets or sets the source entry associated with the job.</summary>
    public Guid EntryId { get; set; }

    /// <summary>Gets or sets the target fact for embedding work.</summary>
    public Guid? FactId { get; set; }

    /// <summary>Gets or sets the unique identity of the work to be performed.</summary>
    public string WorkKey { get; set; } = "";

    /// <summary>Gets or sets the kind of work, such as extraction or embedding.</summary>
    public string Kind { get; set; } = "Extraction";

    /// <summary>Gets or sets the expected source entry fingerprint.</summary>
    public string SourceFingerprint { get; set; } = "";

    /// <summary>Gets or sets the current processing state.</summary>
    public string State { get; set; } = "Pending";

    /// <summary>Gets or sets the model identifier associated with the job.</summary>
    public string Model { get; set; } = "text-embedding-3-small";

    /// <summary>Gets or sets the number of processing attempts recorded for the job.</summary>
    public int Attempts { get; set; }

    /// <summary>Gets or sets the earliest UTC time of a scheduled retry, if any.</summary>
    public DateTime? NextAttemptAtUtc { get; set; }

    /// <summary>Gets or sets the identifier of the current lease holder, if any.</summary>
    public string? LeaseOwner { get; set; }

    /// <summary>Gets or sets the expiration of the current lease in UTC, if any.</summary>
    public DateTime? LeaseExpiresAtUtc { get; set; }

    /// <summary>Gets or sets the last recorded processing error code, if any.</summary>
    public string? LastErrorCode { get; set; }

    /// <summary>Gets or sets the concurrency version used to detect job changes.</summary>
    public Guid Version { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets the timeline revision against which extraction was run or completed.</summary>
    public long? ExtractionRevision { get; set; }

    /// <summary>Gets or sets the hash of the completed extraction's candidate set.</summary>
    public string? ExtractionResultHash { get; set; }

    /// <summary>Gets or sets the serialized frozen extraction source and input.</summary>
    public string? ExtractionInputJson { get; set; }

    /// <summary>Gets or sets the fingerprint of the frozen source and applicable answers.</summary>
    public string? EffectiveInputFingerprint { get; set; }

    /// <summary>Gets or sets the serialized source-span evidence for a completed extraction.</summary>
    public string? ExtractionSupportJson { get; set; }

    /// <summary>Gets or sets the serialized feedback for an extraction that was not approved.</summary>
    public string? ExtractionFeedbackJson { get; set; }
}
