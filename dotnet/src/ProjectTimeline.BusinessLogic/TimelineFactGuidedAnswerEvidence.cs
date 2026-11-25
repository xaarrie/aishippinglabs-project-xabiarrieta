namespace ProjectTimeline.BusinessLogic;

/// <summary>Identifies a guided answer separately from persisted extraction and review answers.</summary>
/// <param name="Namespace">The answer reference namespace.</param>
/// <param name="OwnerId">The guided session owner's identity.</param>
/// <param name="SessionId">The originating session.</param>
/// <param name="Candidate">The candidate for which the question was asked.</param>
/// <param name="Round">The originating question round number.</param>
/// <param name="QuestionId">The server-issued question identity.</param>
/// <param name="AnswerId">The server-issued submitted answer identity.</param>
internal sealed record TimelineFactGuidedAnswerReference(
    string Namespace,
    Guid OwnerId,
    Guid SessionId,
    TimelineFactGuidedCandidateId Candidate,
    long Round,
    Guid QuestionId,
    Guid AnswerId)
{
    /// <summary>The namespace discriminator for answers submitted in a guided session.</summary>
    public const string GuidedNamespace = "GUIDED";
}

/// <summary>A complete question and actual answer retained in the issued catalogue.</summary>
/// <param name="Reference">The answer's original identity.</param>
/// <param name="Question">The original question text.</param>
/// <param name="Text">The full submitted answer text.</param>
internal sealed record TimelineFactGuidedAnswerEvidenceEntry(
    TimelineFactGuidedAnswerReference Reference,
    string Question,
    string Text);

/// <summary>A literal span within a guided answer.</summary>
/// <param name="Reference">The answer containing the span.</param>
/// <param name="Start">The zero-based UTF-16 offset in the answer.</param>
/// <param name="Length">The number of UTF-16 code units in the span.</param>
/// <param name="Quote">The literal text at that location.</param>
internal sealed record TimelineFactGuidedAnswerOrigin(
    TimelineFactGuidedAnswerReference Reference,
    int Start,
    int Length,
    string Quote);

/// <summary>Inspectable answer evidence; only the exact store-retained instance can resolve spans.</summary>
internal sealed class TimelineFactGuidedAnswerCatalogue
{
    /// <summary>Gets the session in which the catalogue was issued.</summary>
    public Guid SessionId { get; }

    /// <summary>Gets the exact baseline retained by that session.</summary>
    public TimelineFactGuidedBaseline Baseline { get; }

    /// <summary>Gets the operation version at issuance.</summary>
    public long Version { get; }

    /// <summary>Gets the candidate requesting the catalogue for this operation.</summary>
    public TimelineFactGuidedCandidateId RequestingCandidate { get; }

    /// <summary>Gets the original operation to which this catalogue is bound.</summary>
    internal TimelineFactGuidedOperation Operation { get; }

    /// <summary>Gets the snapshot of server-owned question and answer values.</summary>
    public IReadOnlyList<TimelineFactGuidedAnswerEvidenceEntry> Entries { get; }

    /// <summary>Captures the supplied entries and their issuance binding.</summary>
    internal TimelineFactGuidedAnswerCatalogue(
        Guid sessionId,
        TimelineFactGuidedBaseline baseline,
        long version,
        TimelineFactGuidedCandidateId requestingCandidate,
        TimelineFactGuidedOperation operation,
        IEnumerable<TimelineFactGuidedAnswerEvidenceEntry> entries)
    {
        SessionId = sessionId;
        Baseline = baseline;
        Version = version;
        RequestingCandidate = requestingCandidate;
        Operation = operation;
        Entries = Array.AsReadOnly(entries.ToArray());
    }
}

internal sealed partial class TimelineFactGuidedSessionStore
{
    private sealed partial class ProgressState
    {
        public TimelineFactGuidedAnswerCatalogue? AnswerCatalogue;
    }

    /// <summary>Issues or reuses the literal answer catalogue for the exact live operation.</summary>
    /// <remarks>Issuance does not establish current source permission, semantic resolution or conversation delivery.</remarks>
    public TimelineFactGuidedAnswerCatalogue? IssueAnswerCatalogue(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required,
        long expectedVersion,
        TimelineFactGuidedCandidateId candidate,
        TimelineFactGuidedOperation operation) => Locked<TimelineFactGuidedAnswerCatalogue?>(_ =>
    {
        if (!CanConsultAnswers(handle, required, expectedVersion, candidate, operation))
            return null;

        var slot = sessions[handle.Id];
        var state = slot.State;
        var catalogue = state.AnswerCatalogue;
        if (catalogue is null || !ReferenceEquals(catalogue.Operation, operation))
        {
            // Only private, server-owned rounds/answers are enumerated under the gate.
            var entries = state.Answers.Select(answer =>
            {
                // Join on the originating round, not the candidate requesting evidence now.
                var round = state.Rounds.Single(x => x.SessionId == answer.SessionId
                    && x.Candidate == answer.Candidate && x.Number == answer.Round);
                var question = round.Questions.Single(x => x.Id == answer.QuestionId);
                var reference = new TimelineFactGuidedAnswerReference(TimelineFactGuidedAnswerReference.GuidedNamespace,
                    answer.OwnerId, answer.SessionId, answer.Candidate, answer.Round, answer.QuestionId, answer.Id);
                return new TimelineFactGuidedAnswerEvidenceEntry(reference, question.Text, answer.Text);
            }).ToArray();
            catalogue = new(handle.Id, slot.Session.Baseline, expectedVersion, candidate, operation, entries);
        }
        // Original caller/session tokens may cancel while linked notification is blocked.
        if (!operation.IsLive)
            return null;

        state.AnswerCatalogue = catalogue;
        Touch(handle.Id);
        return catalogue;
    });

    /// <summary>Resolves an exact literal span from the store's issued catalogue, or returns null.</summary>
    public TimelineFactGuidedAnswerOrigin? ResolveAnswerEvidence(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required,
        long expectedVersion,
        TimelineFactGuidedCandidateId candidate,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedAnswerCatalogue catalogue,
        TimelineFactGuidedAnswerReference reference,
        int start,
        int length,
        string? quote) => Locked<TimelineFactGuidedAnswerOrigin?>(_ =>
    {
        if (!CanConsultAnswers(handle, required, expectedVersion, candidate, operation))
            return null;

        var slot = sessions[handle.Id];
        if (catalogue is null || !ReferenceEquals(slot.State.AnswerCatalogue, catalogue)
            || !ReferenceEquals(catalogue.Baseline, slot.Session.Baseline) || catalogue.SessionId != handle.Id
            || catalogue.Version != expectedVersion || catalogue.RequestingCandidate != candidate
            || !ReferenceEquals(catalogue.Operation, operation)
            || reference?.Namespace != TimelineFactGuidedAnswerReference.GuidedNamespace)
            return null;

        // Check bounds before comparing UTF-16 code units, and reject slices that split a surrogate pair.
        var entry = catalogue.Entries.SingleOrDefault(x => x.Reference == reference);
        if (entry is null || start < 0 || length <= 0 || start > entry.Text.Length
            || length > entry.Text.Length - start || quote is null || quote.Length != length
            || SplitsSurrogate(entry.Text, start) || SplitsSurrogate(entry.Text, start + length)
            || string.CompareOrdinal(entry.Text, start, quote, 0, length) != 0)
            return null;

        var origin = new TimelineFactGuidedAnswerOrigin(
            entry.Reference,
            start,
            length,
            entry.Text.Substring(start, length));
        if (!operation.IsLive)
            return null;

        Touch(handle.Id);
        return origin;
    });

    /// <summary>Checks whether the authorized session is at the requested live candidate operation.</summary>
    private bool CanConsultAnswers(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required,
        long expectedVersion,
        TimelineFactGuidedCandidateId candidate,
        TimelineFactGuidedOperation operation)
    {
        if (operation is null || !Authorized(handle, required))
            return false;

        var slot = sessions[handle.Id];
        var state = slot.State;
        return state.Finalization is null && state.UnansweredRound is null
            && ReferenceEquals(state.Operation, operation) && state.Version == expectedVersion
            && operation.Version == expectedVersion && operation.SessionId == handle.Id && operation.Candidate == candidate
            && state.ConfirmedCount < slot.Session.Baseline.CandidateIds.Count
            && slot.Session.Baseline.CandidateIds[state.ConfirmedCount] == candidate && operation.IsLive;
    }

    /// <summary>Checks whether an offset lies between the two code units of a UTF-16 surrogate pair.</summary>
    private static bool SplitsSurrogate(string text, int boundary)
        => boundary > 0 && boundary < text.Length
            && char.IsHighSurrogate(text[boundary - 1]) && char.IsLowSurrogate(text[boundary]);
}
