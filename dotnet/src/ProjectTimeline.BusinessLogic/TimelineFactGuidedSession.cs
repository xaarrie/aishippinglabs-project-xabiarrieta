namespace ProjectTimeline.BusinessLogic;

/// <summary>Source, generation and caller values bound at the original guided capture.</summary>
/// <param name="OwnerId">The trusted actor who owns the guided session.</param>
/// <param name="Scope">The captured project, timeline and entry scope.</param>
/// <param name="ExpectedRevision">The revision expected by the original review snapshot.</param>
/// <param name="SourceFingerprint">The original source fingerprint.</param>
/// <param name="SourceStatus">The captured entry status.</param>
/// <param name="SourceCreatedAtUtc">The original entry creation time in UTC.</param>
/// <param name="SourceAuthorId">The source author, who may differ from the owner.</param>
/// <param name="EntryNumber">The original timeline entry number.</param>
/// <param name="GenerationId">The durable extraction generation identity.</param>
/// <param name="GenerationRevision">The revision expected by the captured generation.</param>
/// <param name="ExtractionRevision">The revision read by the extraction.</param>
/// <param name="ResultHash">The captured extraction result hash.</param>
/// <param name="EffectiveInputFingerprint">The fingerprint of retained extraction input, when available.</param>
/// <param name="InputJson">The captured extraction input JSON, when available.</param>
/// <param name="SupportJson">The captured extraction support JSON, when available.</param>
/// <param name="Coverage">The extraction and search coverage observed at capture.</param>
internal sealed record TimelineFactGuidedIdentity(
    Guid OwnerId,
    TimelineFactScope Scope,
    long ExpectedRevision,
    string SourceFingerprint,
    string SourceStatus,
    DateTime SourceCreatedAtUtc,
    Guid SourceAuthorId,
    int EntryNumber,
    Guid GenerationId,
    long GenerationRevision,
    long ExtractionRevision,
    string ResultHash,
    string? EffectiveInputFingerprint,
    string? InputJson,
    string? SupportJson,
    TimelineFactCoverage Coverage);

/// <summary>Identifies a durable candidate within its source entry and generation.</summary>
/// <param name="EntryId">The source entry identity.</param>
/// <param name="GenerationId">The generation that produced the addition.</param>
/// <param name="AdditionId">The durable addition identity.</param>
internal readonly record struct TimelineFactGuidedCandidateId(Guid EntryId, Guid GenerationId, Guid AdditionId);

/// <summary>Server-captured identity only; later snapshot binding must still revalidate database evidence and permissions.</summary>
internal sealed class TimelineFactGuidedBaseline
{
    /// <summary>Gets the captured caller, source and generation values.</summary>
    public TimelineFactGuidedIdentity Identity { get; }

    /// <summary>Gets the durable addition IDs in original order.</summary>
    public IReadOnlyList<Guid> AdditionIds { get; }

    /// <summary>Gets the entry- and generation-scoped candidates in the same order as the additions.</summary>
    public IReadOnlyList<TimelineFactGuidedCandidateId> CandidateIds { get; }

    /// <summary>Validates the captured identity and snapshots its ordered, unique durable candidates.</summary>
    public TimelineFactGuidedBaseline(TimelineFactGuidedIdentity identity, IEnumerable<Guid> additionIds)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(additionIds);
        if (identity.OwnerId == Guid.Empty || identity.Scope is null || identity.Scope.ProjectId == Guid.Empty
            || identity.Scope.TimelineId == Guid.Empty || identity.Scope.EntryId == Guid.Empty
            || identity.SourceAuthorId == Guid.Empty || identity.GenerationId == Guid.Empty || identity.EntryNumber < 1
            || identity.ExpectedRevision < identity.GenerationRevision || identity.ExtractionRevision < 0
            || identity.ExtractionRevision == long.MaxValue || identity.GenerationRevision != identity.ExtractionRevision + 1
            || string.IsNullOrWhiteSpace(identity.SourceFingerprint) || string.IsNullOrWhiteSpace(identity.SourceStatus)
            || identity.SourceCreatedAtUtc.Kind != DateTimeKind.Utc || string.IsNullOrWhiteSpace(identity.ResultHash)
            || identity.Coverage is null || identity.Coverage.Entries < 0 || identity.Coverage.EntriesWithoutCompletedExtraction < 0
            || identity.Coverage.EntriesWithoutCompletedExtraction > identity.Coverage.Entries
            || string.IsNullOrWhiteSpace(identity.Coverage.CurrentExtractionState) || string.IsNullOrWhiteSpace(identity.Coverage.SearchStatus)
            || (identity.InputJson is null ? identity.EffectiveInputFingerprint is not null || identity.SupportJson is not null
                : string.IsNullOrWhiteSpace(identity.InputJson) || string.IsNullOrWhiteSpace(identity.EffectiveInputFingerprint))
            || identity.SupportJson is not null && string.IsNullOrWhiteSpace(identity.SupportJson))
            throw new ArgumentException("Invalid guided baseline.");
        var ids = additionIds.ToArray();
        if (ids.Length == 0 || ids.Any(x => x == Guid.Empty) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Invalid durable candidate identities.");
        Identity = identity;
        AdditionIds = Array.AsReadOnly(ids);
        // Keep this projection in addition order: the store advances candidates by position.
        CandidateIds = Array.AsReadOnly(ids.Select(x => new TimelineFactGuidedCandidateId(
            identity.Scope.EntryId,
            identity.GenerationId,
            x)).ToArray());
    }

    /// <summary>Compares captured identity values and the full ordered sequence of additions.</summary>
    public bool Matches(TimelineFactGuidedBaseline other)
        => Identity == other.Identity && AdditionIds.SequenceEqual(other.AdditionIds);
}

/// <summary>Holds the process-local ownership capability without exposing it in default diagnostic formatting.</summary>
/// <param name="id">The store-issued session identity.</param>
/// <param name="capability">The opaque value used to prove ownership to the store.</param>
internal sealed class TimelineFactGuidedSessionHandle(Guid id, string capability)
{
    /// <summary>Gets the store-issued session identity.</summary>
    public Guid Id { get; } = id;

    /// <summary>Gets the opaque ownership value; callers should not log it.</summary>
    public string Capability { get; } = capability;
}

/// <summary>A process-local guided session and its cancellation lifetime.</summary>
internal sealed class TimelineFactGuidedSession
{
    private readonly CancellationTokenSource lifetime = new();

    /// <summary>Gets the store-issued session identity.</summary>
    public Guid Id { get; }

    /// <summary>Gets the original baseline bound when the store registered the session.</summary>
    public TimelineFactGuidedBaseline Baseline { get; }

    /// <summary>Gets the token canceled when the session is stopped.</summary>
    public CancellationToken Lifetime { get; }

    /// <summary>Creates a session with its own cancellation lifetime.</summary>
    internal TimelineFactGuidedSession(Guid id, TimelineFactGuidedBaseline baseline)
    {
        Id = id;
        Baseline = baseline;
        Lifetime = lifetime.Token;
    }

    /// <summary>Cancels and disposes the retired session outside the store lock.</summary>
    internal void Stop()
    {
        try
        {
            lifetime.Cancel();
        }
        catch (AggregateException)
        {
            // Callback failure cannot undo removal or expose callback evidence.
        }
        finally
        {
            lifetime.Dispose();
        }
    }
}
