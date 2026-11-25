using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Prepared source result; only its payload is a wire value.</summary>
/// <param name="Payload">The projected candidate and passages.</param>
/// <param name="SerializedBytes">The measured payload size in UTF-8 bytes.</param>
internal sealed record TimelineFactGuidedCurrentSourceReturn(
    TimelineFactGuidedCurrentSourcePayload Payload,
    int SerializedBytes);

/// <summary>Wire projection of the original passages selected for one candidate.</summary>
/// <param name="Kind">The wire discriminator.</param>
/// <param name="ReturnId">The identity of this preparation.</param>
/// <param name="CandidateId">The durable identity of the selected candidate.</param>
/// <param name="SourceFingerprint">The fingerprint of the original input source.</param>
/// <param name="Candidate">The selected candidate's values.</param>
/// <param name="Passages">The candidate's selected original-source passages.</param>
internal sealed record TimelineFactGuidedCurrentSourcePayload(
    string Kind,
    Guid ReturnId,
    TimelineFactGuidedCandidateId CandidateId,
    string SourceFingerprint,
    TimelineFactCandidate Candidate,
    IReadOnlyList<TimelineFactReviewPassage> Passages);

/// <summary>
/// Conversation-local preparations of selected ORIGINAL source passages, not complete current/history
/// context, semantic validation, provider receipt or native conversation retention. Actual GUIDED
/// answers and historical literals require separate delivery. No preparation consumes an operation.
/// </summary>
internal sealed class TimelineFactGuidedCurrentSourceDelivery
{
    private readonly object _gate = new();
    private readonly TimelineFactGuidedReviewInput _input;
    private readonly TimelineFactGuidedSessionStore _store;
    private readonly TimelineFactGuidedSessionHandle _handle;
    private readonly TimelineFactReviewOptions _options;
    private readonly List<TimelineFactGuidedCurrentSourcePayload> _preparedReturns = [];

    /// <summary>Binds current-source preparation to the supplied input, issuing store and session.</summary>
    internal TimelineFactGuidedCurrentSourceDelivery(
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

    /// <summary>Gets a detached snapshot of successful preparations, not provider receipts.</summary>
    internal IReadOnlyList<TimelineFactGuidedCurrentSourcePayload> PreparedReturns
    {
        get
        {
            lock (_gate)
                return Array.AsReadOnly(_preparedReturns.ToArray());
        }
    }

    /// <summary>Revalidates original evidence and prepares selected passages for the exact live operation.</summary>
    internal async Task<TimelineFactGuidedCurrentSourceReturn> PrepareReturnAsync(
        ProjectTimelineDbContext freshContext,
        TimelineFactScope scope,
        Guid actorId,
        bool administrator,
        TimelineFactGuidedOperation operation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(freshContext);
        ArgumentNullException.ThrowIfNull(operation);
        ct.ThrowIfCancellationRequested();
        // Actor/admin are trusted current caller values, not source-author or request DTO claims.
        if (actorId != _input.Baseline.Identity.OwnerId || scope != _input.Baseline.Identity.Scope)
            throw new UnauthorizedAccessException();

        var issued = RequireIssued(operation);
        // This linked source is method-local. Neither scoped context nor transaction/search/agent
        // may survive in the conversation. Cancellation does not complete or publish the lease.
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, operation.Lifetime);
        await _input.RevalidateAsync(freshContext, scope, actorId, administrator, cancellation.Token);
        ct.ThrowIfCancellationRequested();
        RequireSameIssued(operation, issued);

        // Select only from the retained original baseline, NEVER a fresh capture or live answers.
        var selection = _input.Select(operation.Candidate);
        var passages = Array.AsReadOnly(selection.Passages.Select(passage => passage with { }).ToArray());
        var payload = new TimelineFactGuidedCurrentSourcePayload(
            "SelectedOriginalPassages",
            Guid.NewGuid(),
            selection.Id,
            _input.Original.SourceFingerprint,
            selection.Candidate with { },
            passages);
        // The existing default + Web UTF-8 bounds apply to the complete wire projection.
        // Serialization/oversize failures cannot leave a successful-preparation record.
        var bytes = _options.RequireBytes(payload, _options.MaximumToolReplyBytes);
        var result = new TimelineFactGuidedCurrentSourceReturn(payload, bytes);

        lock (_gate)
        {
            RequireSameIssued(operation, issued);
            ct.ThrowIfCancellationRequested();
            if (!operation.IsLive)
                throw InvalidAuthority();
            _preparedReturns.Add(payload);
        }
        return result;
    }

    /// <summary>Gets the store's issued catalogue as the identity witness for the exact input and operation.</summary>
    private TimelineFactGuidedAnswerCatalogue RequireIssued(TimelineFactGuidedOperation operation)
    {
        var issued = _store.IssueAnswerCatalogue(_handle, _input.Baseline,
            operation.Version, operation.Candidate, operation);
        // Matches-by-value is sufficient for the store's general lookup, but NOT for binding
        // this retained original snapshot. A recapture/constructed baseline cannot replace it.
        if (issued is null || !ReferenceEquals(issued.Baseline, _input.Baseline)
            || !ReferenceEquals(issued.Operation, operation) || issued.SessionId != _handle.Id
            || issued.Version != operation.Version || issued.RequestingCandidate != operation.Candidate)
            throw InvalidAuthority();
        return issued;
    }

    /// <summary>Rejects any change in the issued catalogue across preparation steps.</summary>
    private void RequireSameIssued(TimelineFactGuidedOperation operation, TimelineFactGuidedAnswerCatalogue issued)
    {
        // Catalogue values/constructibility are not authority. The store must still issue the
        // identical object for this exact live operation after the asynchronous evidence check.
        if (!ReferenceEquals(RequireIssued(operation), issued))
            throw InvalidAuthority();
    }

    /// <summary>Creates the conflict reported for a stale or foreign source-preparation binding.</summary>
    private static TimelineFactConflictException InvalidAuthority()
        => new("Original source preparation requires the exact current guided input and live operation.");
}
