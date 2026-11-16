namespace ProjectTimeline.BusinessLogic;

// Separate from persisted extraction/review references, even when their text is identical.
internal sealed record TimelineFactGuidedAnswerReference(string Namespace, Guid OwnerId, Guid SessionId,
    TimelineFactGuidedCandidateId Candidate, long Round, Guid QuestionId, Guid AnswerId)
{
    public const string GuidedNamespace = "GUIDED";
}

internal sealed record TimelineFactGuidedAnswerEvidenceEntry(TimelineFactGuidedAnswerReference Reference,
    string Question, string Text);
internal sealed record TimelineFactGuidedAnswerOrigin(TimelineFactGuidedAnswerReference Reference,
    int Start, int Length, string Quote);

// Values are inspectable, not authority. Only the exact instance retained by the store can resolve.
internal sealed class TimelineFactGuidedAnswerCatalogue
{
    public Guid SessionId { get; }
    public TimelineFactGuidedBaseline Baseline { get; }
    public long Version { get; }
    public TimelineFactGuidedCandidateId RequestingCandidate { get; }
    internal TimelineFactGuidedOperation Operation { get; }
    public IReadOnlyList<TimelineFactGuidedAnswerEvidenceEntry> Entries { get; }

    internal TimelineFactGuidedAnswerCatalogue(Guid sessionId, TimelineFactGuidedBaseline baseline, long version,
        TimelineFactGuidedCandidateId requestingCandidate, TimelineFactGuidedOperation operation,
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

    // Inactive literal evidence only: later callers must revalidate input.Original permissions/evidence
    // and semantic resolution independently. No delivered flags carry between conversations.
    public TimelineFactGuidedAnswerCatalogue? IssueAnswerCatalogue(TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required, long expectedVersion, TimelineFactGuidedCandidateId candidate,
        TimelineFactGuidedOperation operation) => Locked<TimelineFactGuidedAnswerCatalogue?>(_ =>
    {
        if (!CanConsultAnswers(handle, required, expectedVersion, candidate, operation)) return null;
        var slot = sessions[handle.Id];
        var state = slot.State;
        var catalogue = state.AnswerCatalogue;
        if (catalogue is null || !ReferenceEquals(catalogue.Operation, operation))
        {
            // Only private, server-owned rounds/answers are enumerated under the gate.
            var entries = state.Answers.Select(answer =>
            {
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
        if (!operation.IsLive) return null;
        state.AnswerCatalogue = catalogue;
        Touch(handle.Id);
        return catalogue;
    });

    public TimelineFactGuidedAnswerOrigin? ResolveAnswerEvidence(TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required, long expectedVersion, TimelineFactGuidedCandidateId candidate,
        TimelineFactGuidedOperation operation, TimelineFactGuidedAnswerCatalogue catalogue,
        TimelineFactGuidedAnswerReference reference, int start, int length, string? quote) => Locked<TimelineFactGuidedAnswerOrigin?>(_ =>
    {
        if (!CanConsultAnswers(handle, required, expectedVersion, candidate, operation)) return null;
        var slot = sessions[handle.Id];
        if (catalogue is null || !ReferenceEquals(slot.State.AnswerCatalogue, catalogue)
            || !ReferenceEquals(catalogue.Baseline, slot.Session.Baseline) || catalogue.SessionId != handle.Id
            || catalogue.Version != expectedVersion || catalogue.RequestingCandidate != candidate
            || !ReferenceEquals(catalogue.Operation, operation)
            || reference?.Namespace != TimelineFactGuidedAnswerReference.GuidedNamespace) return null;
        var entry = catalogue.Entries.SingleOrDefault(x => x.Reference == reference);
        if (entry is null || start < 0 || length <= 0 || start > entry.Text.Length
            || length > entry.Text.Length - start || quote is null || quote.Length != length
            || SplitsSurrogate(entry.Text, start) || SplitsSurrogate(entry.Text, start + length)
            || string.CompareOrdinal(entry.Text, start, quote, 0, length) != 0) return null;
        var origin = new TimelineFactGuidedAnswerOrigin(entry.Reference, start, length, entry.Text.Substring(start, length));
        if (!operation.IsLive) return null;
        Touch(handle.Id);
        return origin;
    });

    private bool CanConsultAnswers(TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required,
        long expectedVersion, TimelineFactGuidedCandidateId candidate, TimelineFactGuidedOperation operation)
    {
        if (operation is null || !Authorized(handle, required)) return false;
        var slot = sessions[handle.Id];
        var state = slot.State;
        return state.Finalization is null && state.UnansweredRound is null
            && ReferenceEquals(state.Operation, operation) && state.Version == expectedVersion
            && operation.Version == expectedVersion && operation.SessionId == handle.Id && operation.Candidate == candidate
            && state.ConfirmedCount < slot.Session.Baseline.CandidateIds.Count
            && slot.Session.Baseline.CandidateIds[state.ConfirmedCount] == candidate && operation.IsLive;
    }

    private static bool SplitsSurrogate(string text, int boundary) => boundary > 0 && boundary < text.Length
        && char.IsHighSurrogate(text[boundary - 1]) && char.IsLowSurrogate(text[boundary]);
}
