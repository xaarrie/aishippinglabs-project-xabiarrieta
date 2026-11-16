using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Inactive evidence binding, not start eligibility, semantic confirmation or write authorization.</summary>
internal sealed class TimelineFactGuidedReviewInput
{
    public TimelineFactReviewSnapshot Original { get; }
    public TimelineFactGuidedBaseline Baseline { get; }
    internal TimelineFactGuidedSessionStore.CurrentViewPin? OwnedPin { get; }
    internal TimelineFactGuidedCaller? OwnedCaller { get; }

    // Factories and live resources stay on this stack, never in the returned immutable input.
    internal static async Task<TimelineFactGuidedReviewInput> CreateOwnedAsync(TimelineFactGuidedSessionStore store,
        TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required, TimelineFactGuidedOperation operation,
        TimelineFactGuidedSessionStore.CurrentViewPin pin, Func<TimelineFactGuidedCaller> trustedCaller,
        Func<CancellationToken, Task<ProjectTimelineDbContext>> freshContext, CancellationToken ct = default)
    {
        var binding = store.RequireCapturedOriginal(handle, required, operation, pin);
        RequireDurableGeneration(binding.Original);
        var trusted = trustedCaller();
        if (trusted.ActorId != binding.Baseline.Identity.OwnerId || trusted.Scope != binding.Baseline.Identity.Scope)
            throw new UnauthorizedAccessException();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, operation.Lifetime);
        void RequireCurrent()
        {
            cancellation.Token.ThrowIfCancellationRequested();
            if (trusted != trustedCaller()) throw InvalidBinding();
            store.RequireCapturedOriginal(handle, binding.Baseline, operation, pin);
            cancellation.Token.ThrowIfCancellationRequested();
        }
        RequireCurrent();
        TimelineFactGuidedReviewInput input;
        await using (var db = await freshContext(cancellation.Token).ConfigureAwait(false))
        {
            RequireCurrent();
            input = new(binding.Original, binding.Baseline, pin, trusted);
            await input.RevalidateAsync(db, trusted.Scope, trusted.ActorId, trusted.Administrator, cancellation.Token).ConfigureAwait(false);
        }
        // Disposal can also suspend: no awaited work follows this last ownership/caller/cancellation fence.
        RequireCurrent();
        return input;
    }

    private TimelineFactGuidedReviewInput(TimelineFactReviewSnapshot original, TimelineFactGuidedBaseline baseline,
        TimelineFactGuidedSessionStore.CurrentViewPin pin, TimelineFactGuidedCaller caller)
    {
        Original = original;
        Baseline = baseline;
        OwnedPin = pin;
        OwnedCaller = caller;
    }

    private TimelineFactGuidedReviewInput(TimelineFactReviewSnapshot original, TimelineFactScope scope, Guid actorId)
    {
        Original = original;
        var generation = original.Generation!;
        Baseline = new(new(actorId, scope, original.ExpectedRevision, original.SourceFingerprint,
            original.SourceStatus, original.SourceCreatedAtUtc, original.Source.AuthorId, original.Source.EntryNumber,
            generation.Id, generation.ExpectedRevision, generation.ExtractionRevision!.Value, generation.ResultHash!,
            generation.EffectiveInputFingerprint, generation.InputJson, generation.SupportJson, original.Coverage),
            generation.Candidates.Select(x => x.Id));
    }

    /// <summary>Actor/admin are current trusted caller authorization, never source-author or request-fact substitutions.</summary>
    public static async Task<TimelineFactGuidedReviewInput> CaptureAsync(ProjectTimelineDbContext db,
        TimelineFactScope scope, Guid actorId, bool administrator, CancellationToken ct = default)
    {
        var search = new TimelineFactSearch(db, scope, actorId, administrator);
        // No previous Pending proposal and no submitted reconciliation answers. Imported extraction answers remain evidence.
        var original = await TimelineFactReviewSnapshot.CaptureAsync(db, search, ct: ct);
        RequireDurableGeneration(original);
        return new(original, scope, actorId);
    }

    private static void RequireDurableGeneration(TimelineFactReviewSnapshot original)
    {
        var generation = original.Generation;
        if (generation is null || generation.Id == Guid.Empty || generation.ExtractionRevision is null
            || generation.ExtractionRevision < 0 || generation.ExtractionRevision == long.MaxValue
            || generation.ExpectedRevision != generation.ExtractionRevision + 1
            || string.IsNullOrWhiteSpace(generation.ResultHash) || generation.Candidates.Count == 0
            || generation.Candidates.Any(x => x.Id == Guid.Empty)
            || generation.Candidates.Select(x => x.Id).Distinct().Count() != generation.Candidates.Count)
            throw InvalidBinding();
    }

    public TimelineFactGuidedReviewSelection Select(TimelineFactGuidedCandidateId id)
    {
        if (!Baseline.CandidateIds.Contains(id)) throw InvalidBinding();
        var candidate = Original.Generation!.Candidates.SingleOrDefault(x => x.Id == id.AdditionId)
            ?? throw InvalidBinding();
        var passages = TimelineFactReviewCurrentSource.Select(Original, [candidate]);
        return new(id, candidate.Candidate, passages);
    }

    public async Task RevalidateAsync(ProjectTimelineDbContext db, TimelineFactScope scope,
        Guid actorId, bool administrator, CancellationToken ct = default)
    {
        if (actorId != Baseline.Identity.OwnerId || scope != Baseline.Identity.Scope)
            throw new UnauthorizedAccessException();
        if (db.ChangeTracker.HasChanges()) throw new InvalidOperationException("Revalidation requires a clean context.");
        // The fresh search carries current authorization, but never becomes a replacement evidence baseline.
        await Original.RevalidateAsync(db, new TimelineFactSearch(db, scope, actorId, administrator), ct);
    }

    private static TimelineFactConflictException InvalidBinding() => new("Invalid guided durable candidate binding.");
}

internal sealed class TimelineFactGuidedReviewSelection
{
    public TimelineFactGuidedCandidateId Id { get; }
    public TimelineFactCandidate Candidate { get; }
    public IReadOnlyList<TimelineFactReviewPassage> Passages { get; }

    internal TimelineFactGuidedReviewSelection(TimelineFactGuidedCandidateId id, TimelineFactCandidate candidate,
        IEnumerable<TimelineFactReviewPassage> passages)
    {
        Id = id;
        Candidate = candidate;
        Passages = Array.AsReadOnly(passages.ToArray());
    }
}
