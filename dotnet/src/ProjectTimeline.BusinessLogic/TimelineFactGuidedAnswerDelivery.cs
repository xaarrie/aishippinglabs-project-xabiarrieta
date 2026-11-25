using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Prepared answer result; only its payload is a wire value.</summary>
/// <param name="Payload">The projected answer passages.</param>
/// <param name="SerializedBytes">The measured payload size in UTF-8 bytes.</param>
internal sealed record TimelineFactGuidedAnswerReturn(TimelineFactGuidedAnswerPayload Payload, int SerializedBytes);

/// <summary>Wire projection of selected answer passages, without catalogue or session state.</summary>
/// <param name="Kind">The wire discriminator.</param>
/// <param name="ReturnId">The identity of this preparation.</param>
/// <param name="RequestingCandidate">The candidate requesting evidence, not necessarily the one that originated it.</param>
/// <param name="Passages">Literal selections in request order, including any repeated selections.</param>
internal sealed record TimelineFactGuidedAnswerPayload(
    string Kind,
    Guid ReturnId,
    TimelineFactGuidedCandidateId RequestingCandidate,
    IReadOnlyList<TimelineFactGuidedAnswerPassage> Passages);

/// <summary>A literal slice of a submitted guided answer.</summary>
/// <param name="Reference">The answer's original identity.</param>
/// <param name="Start">The zero-based UTF-16 offset in the answer.</param>
/// <param name="Length">The number of UTF-16 code units selected.</param>
/// <param name="Question">The question that prompted the answer.</param>
/// <param name="Text">The exact text of the selected slice.</param>
internal sealed record TimelineFactGuidedAnswerPassage(
    TimelineFactGuidedAnswerReference Reference,
    int Start,
    int Length,
    string Question,
    string Text);

/// <summary>
/// Conversation-local preparation of explicitly selected GUIDED actual-answer passages, not complete
/// conversation/source/history, semantic validation, provider receipt or native retention. Imported
/// extraction/review answers remain separate. Preparations neither consume nor publish operations.
/// </summary>
internal sealed class TimelineFactGuidedAnswerDelivery
{
    private readonly object _gate = new();
    private readonly TimelineFactGuidedReviewInput _input;
    private readonly TimelineFactGuidedSessionStore _store;
    private readonly TimelineFactGuidedSessionHandle _handle;
    private readonly TimelineFactReviewOptions _options;
    private readonly List<TimelineFactGuidedAnswerPayload> _preparedReturns = [];

    /// <summary>Binds preparation to the original input, issuing store and session handle.</summary>
    internal TimelineFactGuidedAnswerDelivery(
        TimelineFactGuidedReviewInput input,
        TimelineFactGuidedSessionStore store,
        TimelineFactGuidedSessionHandle handle,
        TimelineFactReviewOptions? options = null)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _handle = handle ?? throw new ArgumentNullException(nameof(handle));
        _options = options ?? new();
        _options.Validate();
    }

    /// <summary>Gets a read-only snapshot of successful preparations, not delivery receipts.</summary>
    internal IReadOnlyList<TimelineFactGuidedAnswerPayload> PreparedReturns
    {
        get
        {
            lock (_gate)
                return Array.AsReadOnly(_preparedReturns.ToArray());
        }
    }

    /// <summary>Revalidates the caller and operation, then prepares the requested literal answer slices.</summary>
    internal async Task<TimelineFactGuidedAnswerReturn> PrepareReturnAsync(
        ProjectTimelineDbContext freshContext,
        TimelineFactScope scope,
        Guid actorId,
        bool administrator,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedAnswerCatalogue catalogue,
        IReadOnlyList<TimelineFactGuidedAnswerOrigin> selections,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(freshContext);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(selections);
        ct.ThrowIfCancellationRequested();
        // Trusted current caller, not answer owner or a DTO claim. Permissions are rechecked below.
        if (actorId != _input.Baseline.Identity.OwnerId || scope != _input.Baseline.Identity.Scope)
            throw new UnauthorizedAccessException();
        RequireIssued(operation, catalogue);

        // Capture order and multiplicity before awaiting; do not infer or deduplicate selections.
        var selectedSpans = selections.ToArray();
        if (selectedSpans.Length == 0 || selectedSpans.Any(x => x is null))
            throw InvalidAuthority();

        // This linked source and scoped context remain method-local, not retained in the conversation.
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, operation.Lifetime);
        await _input.RevalidateAsync(freshContext, scope, actorId, administrator, cancellation.Token);
        ct.ThrowIfCancellationRequested();
        RequireIssued(operation, catalogue);

        var passages = new TimelineFactGuidedAnswerPassage[selectedSpans.Length];
        for (var i = 0; i < selectedSpans.Length; i++)
        {
            var span = selectedSpans[i];
            // Every literal span needs store authority, even if another selected span has equal text.
            var origin = _store.ResolveAnswerEvidence(_handle, _input.Baseline, operation.Version,
                operation.Candidate, operation, catalogue, span.Reference, span.Start, span.Length, span.Quote)
                ?? throw InvalidAuthority();
            var entry = catalogue.Entries.Single(x => x.Reference == origin.Reference);
            passages[i] = new(origin.Reference with { }, origin.Start, origin.Length, entry.Question, origin.Quote);
        }

        var payload = new TimelineFactGuidedAnswerPayload(
            "SelectedGUIDEDAnswerPassages",
            Guid.NewGuid(),
            operation.Candidate,
            Array.AsReadOnly(passages));
        // Complete default AND Web UTF-8 projections must fit before any success is recorded.
        var bytes = _options.RequireBytes(payload, _options.MaximumToolReplyBytes);
        var result = new TimelineFactGuidedAnswerReturn(payload, bytes);
        lock (_gate)
        {
            // The operation must still own this catalogue when the preparation is recorded.
            RequireIssued(operation, catalogue);
            ct.ThrowIfCancellationRequested();
            if (!operation.IsLive)
                throw InvalidAuthority();
            _preparedReturns.Add(payload);
        }
        return result;
    }

    /// <summary>Requires the exact catalogue retained for the live operation and original baseline.</summary>
    private void RequireIssued(TimelineFactGuidedOperation operation, TimelineFactGuidedAnswerCatalogue catalogue)
    {
        var issued = _store.IssueAnswerCatalogue(_handle, _input.Baseline,
            operation.Version, operation.Candidate, operation);
        // Equal-valued recaptures/copies cannot replace the retained original evidence authority.
        if (issued is null || !ReferenceEquals(issued, catalogue)
            || !ReferenceEquals(issued.Baseline, _input.Baseline)
            || !ReferenceEquals(issued.Operation, operation) || issued.SessionId != _handle.Id
            || issued.Version != operation.Version || issued.RequestingCandidate != operation.Candidate)
            throw InvalidAuthority();
    }

    /// <summary>Creates the conflict reported when answer preparation loses its original binding.</summary>
    private static TimelineFactConflictException InvalidAuthority()
        => new("Answer preparation requires original guided input, exact issued catalogue and live operation with literal selections.");
}
