using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

// Only Payload is the wire projection, never the wrapper or catalogue/input/store object graph.
internal sealed record TimelineFactGuidedAnswerReturn(TimelineFactGuidedAnswerPayload Payload, int SerializedBytes);
internal sealed record TimelineFactGuidedAnswerPayload(string Kind, Guid ReturnId,
    TimelineFactGuidedCandidateId RequestingCandidate, IReadOnlyList<TimelineFactGuidedAnswerPassage> Passages);
internal sealed record TimelineFactGuidedAnswerPassage(TimelineFactGuidedAnswerReference Reference,
    int Start, int Length, string Question, string Text);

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

    internal TimelineFactGuidedAnswerDelivery(TimelineFactGuidedReviewInput input,
        TimelineFactGuidedSessionStore store, TimelineFactGuidedSessionHandle handle,
        TimelineFactReviewOptions? options = null)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _handle = handle ?? throw new ArgumentNullException(nameof(handle));
        _options = options ?? new();
        _options.Validate();
    }

    // Successful prepared tool returns only; this is not a delivered-evidence capability.
    internal IReadOnlyList<TimelineFactGuidedAnswerPayload> PreparedReturns
    {
        get
        {
            lock (_gate) return Array.AsReadOnly(_preparedReturns.ToArray());
        }
    }

    internal async Task<TimelineFactGuidedAnswerReturn> PrepareReturnAsync(
        ProjectTimelineDbContext freshContext, TimelineFactScope scope, Guid actorId, bool administrator,
        TimelineFactGuidedOperation operation, TimelineFactGuidedAnswerCatalogue catalogue,
        IReadOnlyList<TimelineFactGuidedAnswerOrigin> selections, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(freshContext);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(selections);
        ct.ThrowIfCancellationRequested();
        // Trusted current caller, not answer owner or a DTO claim. Permissions are rechecked below.
        if (actorId != _input.Baseline.Identity.OwnerId || scope != _input.Baseline.Identity.Scope)
            throw new UnauthorizedAccessException();
        RequireIssued(operation, catalogue);
        var selectedSpans = selections.ToArray();
        if (selectedSpans.Length == 0 || selectedSpans.Any(x => x is null)) throw InvalidAuthority();

        // Capture selection order/multiplicity before awaiting; no guessing, deduplication or remap.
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
        var payload = new TimelineFactGuidedAnswerPayload("SelectedGUIDEDAnswerPassages", Guid.NewGuid(),
            operation.Candidate, Array.AsReadOnly(passages));
        // Complete default AND Web UTF-8 projections must fit before any success is recorded.
        var bytes = _options.RequireBytes(payload, _options.MaximumToolReplyBytes);
        var result = new TimelineFactGuidedAnswerReturn(payload, bytes);
        lock (_gate)
        {
            RequireIssued(operation, catalogue);
            ct.ThrowIfCancellationRequested();
            if (!operation.IsLive) throw InvalidAuthority();
            _preparedReturns.Add(payload);
        }
        return result;
    }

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

    private static TimelineFactConflictException InvalidAuthority()
        => new("Answer preparation requires original guided input, exact issued catalogue and live operation with literal selections.");
}
