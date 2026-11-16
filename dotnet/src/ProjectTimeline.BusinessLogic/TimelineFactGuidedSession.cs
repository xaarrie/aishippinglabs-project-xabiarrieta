namespace ProjectTimeline.BusinessLogic;

internal sealed record TimelineFactGuidedIdentity(Guid OwnerId, TimelineFactScope Scope, long ExpectedRevision,
    string SourceFingerprint, string SourceStatus, DateTime SourceCreatedAtUtc, Guid SourceAuthorId, int EntryNumber,
    Guid GenerationId, long GenerationRevision, long ExtractionRevision, string ResultHash,
    string? EffectiveInputFingerprint, string? InputJson, string? SupportJson, TimelineFactCoverage Coverage);

internal readonly record struct TimelineFactGuidedCandidateId(Guid EntryId, Guid GenerationId, Guid AdditionId);

/// <summary>Server-captured identity only; later snapshot binding must still revalidate database evidence and permissions.</summary>
internal sealed class TimelineFactGuidedBaseline
{
    public TimelineFactGuidedIdentity Identity { get; }
    public IReadOnlyList<Guid> AdditionIds { get; }
    public IReadOnlyList<TimelineFactGuidedCandidateId> CandidateIds { get; }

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
        CandidateIds = Array.AsReadOnly(ids.Select(x => new TimelineFactGuidedCandidateId(identity.Scope.EntryId,
            identity.GenerationId, x)).ToArray());
    }

    public bool Matches(TimelineFactGuidedBaseline other) => Identity == other.Identity && AdditionIds.SequenceEqual(other.AdditionIds);
}

// Not a record: default diagnostic formatting must never print the ownership capability.
internal sealed class TimelineFactGuidedSessionHandle(Guid id, string capability)
{
    public Guid Id { get; } = id;
    public string Capability { get; } = capability;
}

internal sealed class TimelineFactGuidedSession
{
    private readonly CancellationTokenSource lifetime = new();
    public Guid Id { get; }
    public TimelineFactGuidedBaseline Baseline { get; }
    public CancellationToken Lifetime { get; }

    internal TimelineFactGuidedSession(Guid id, TimelineFactGuidedBaseline baseline)
    {
        Id = id;
        Baseline = baseline;
        Lifetime = lifetime.Token;
    }

    internal void Stop()
    {
        try { lifetime.Cancel(); }
        catch (AggregateException) { /* Callback failure cannot undo removal or expose callback evidence. */ }
        finally { lifetime.Dispose(); }
    }
}
