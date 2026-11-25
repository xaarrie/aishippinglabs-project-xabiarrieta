using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Inactive evidence binding, not start eligibility, semantic confirmation or write authorization.</summary>
internal sealed class TimelineFactGuidedReviewInput
{
    /// <summary>Gets the original captured review evidence.</summary>
    public TimelineFactReviewSnapshot Original { get; }

    /// <summary>Gets the baseline that binds the session to the original evidence and durable candidates.</summary>
    public TimelineFactGuidedBaseline Baseline { get; }

    /// <summary>Gets the captured view pin for owned input, or null for standalone capture.</summary>
    internal TimelineFactGuidedSessionStore.CurrentViewPin? OwnedPin { get; }

    /// <summary>Gets the trusted caller captured for owned input, or null for standalone capture.</summary>
    internal TimelineFactGuidedCaller? OwnedCaller { get; }

    /// <summary>Binds the stored original to a current operation and revalidates it with a fresh context.</summary>
    /// <remarks>Neither factory nor live context is retained in the returned input.</remarks>
    internal static async Task<TimelineFactGuidedReviewInput> CreateOwnedAsync(
        TimelineFactGuidedSessionStore store,
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedSessionStore.CurrentViewPin pin,
        Func<TimelineFactGuidedCaller> trustedCaller,
        Func<CancellationToken, Task<ProjectTimelineDbContext>> freshContext,
        CancellationToken ct = default)
    {
        var binding = store.RequireCapturedOriginal(handle, required, operation, pin);
        RequireDurableGeneration(binding.Original);
        var trusted = trustedCaller();
        if (trusted.ActorId != binding.Baseline.Identity.OwnerId || trusted.Scope != binding.Baseline.Identity.Scope)
            throw new UnauthorizedAccessException();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, operation.Lifetime);

        // The local check keeps caller, view and cancellation validation together at each async boundary.
        void RequireCurrent()
        {
            cancellation.Token.ThrowIfCancellationRequested();
            if (trusted != trustedCaller())
                throw InvalidBinding();

            store.RequireCapturedOriginal(handle, binding.Baseline, operation, pin);
            cancellation.Token.ThrowIfCancellationRequested();
        }

        // Check around context acquisition and disposal, either of which can suspend.
        RequireCurrent();
        TimelineFactGuidedReviewInput input;
        await using (var db = await freshContext(cancellation.Token).ConfigureAwait(false))
        {
            RequireCurrent();
            input = new(binding.Original, binding.Baseline, pin, trusted);
            await input.RevalidateAsync(db, trusted.Scope, trusted.ActorId, trusted.Administrator, cancellation.Token)
                .ConfigureAwait(false);
        }
        // Disposal can also suspend: no awaited work follows this last ownership/caller/cancellation fence.
        RequireCurrent();
        return input;
    }

    /// <summary>Binds the exact original snapshot and baseline supplied by an owned view.</summary>
    private TimelineFactGuidedReviewInput(
        TimelineFactReviewSnapshot original,
        TimelineFactGuidedBaseline baseline,
        TimelineFactGuidedSessionStore.CurrentViewPin pin,
        TimelineFactGuidedCaller caller)
    {
        Original = original;
        Baseline = baseline;
        OwnedPin = pin;
        OwnedCaller = caller;
    }

    /// <summary>Builds a standalone baseline from the snapshot's durable generation and caller scope.</summary>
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

    /// <summary>Captures standalone original review input under the trusted caller's current permissions.</summary>
    public static async Task<TimelineFactGuidedReviewInput> CaptureAsync(
        ProjectTimelineDbContext db,
        TimelineFactScope scope,
        Guid actorId,
        bool administrator,
        CancellationToken ct = default)
    {
        var search = new TimelineFactSearch(db, scope, actorId, administrator);
        // No previous Pending proposal and no submitted reconciliation answers. Imported extraction answers remain evidence.
        var original = await TimelineFactReviewSnapshot.CaptureAsync(db, search, ct: ct);
        RequireDurableGeneration(original);
        return new(original, scope, actorId);
    }

    /// <summary>Rejects a generation without a valid revision chain, result hash or unique durable candidates.</summary>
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

    /// <summary>Gets the candidate and selected passages from the original capture, not a fresh source read.</summary>
    public TimelineFactGuidedReviewSelection Select(TimelineFactGuidedCandidateId id)
    {
        // Check the full durable identity before narrowing the lookup to an addition ID.
        if (!Baseline.CandidateIds.Contains(id))
            throw InvalidBinding();

        var candidate = Original.Generation!.Candidates.SingleOrDefault(x => x.Id == id.AdditionId)
            ?? throw InvalidBinding();
        var passages = TimelineFactReviewCurrentSource.Select(Original, [candidate]);
        return new(id, candidate.Candidate, passages);
    }

    /// <summary>Rechecks caller access and captured evidence with a clean database context.</summary>
    public async Task RevalidateAsync(
        ProjectTimelineDbContext db,
        TimelineFactScope scope,
        Guid actorId,
        bool administrator,
        CancellationToken ct = default)
    {
        if (actorId != Baseline.Identity.OwnerId || scope != Baseline.Identity.Scope)
            throw new UnauthorizedAccessException();
        if (db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Revalidation requires a clean context.");

        // The fresh search carries current authorization, but never becomes a replacement evidence baseline.
        await Original.RevalidateAsync(db, new TimelineFactSearch(db, scope, actorId, administrator), ct);
    }

    /// <summary>Creates the conflict reported when the durable candidate binding is invalid.</summary>
    private static TimelineFactConflictException InvalidBinding() => new("Invalid guided durable candidate binding.");
}

/// <summary>A candidate and its selected original source evidence.</summary>
internal sealed class TimelineFactGuidedReviewSelection
{
    /// <summary>Gets the candidate's durable identity.</summary>
    public TimelineFactGuidedCandidateId Id { get; }

    /// <summary>Gets the captured candidate values.</summary>
    public TimelineFactCandidate Candidate { get; }

    /// <summary>Gets a read-only snapshot of the selected passages.</summary>
    public IReadOnlyList<TimelineFactReviewPassage> Passages { get; }

    /// <summary>Pairs the candidate identity and values with a copy of its selected passages.</summary>
    internal TimelineFactGuidedReviewSelection(
        TimelineFactGuidedCandidateId id,
        TimelineFactCandidate candidate,
        IEnumerable<TimelineFactReviewPassage> passages)
    {
        Id = id;
        Candidate = candidate;
        Passages = Array.AsReadOnly(passages.ToArray());
    }
}
