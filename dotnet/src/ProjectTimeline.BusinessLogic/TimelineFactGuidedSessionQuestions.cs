using System.Text.Json;

namespace ProjectTimeline.BusinessLogic;

internal sealed record TimelineFactGuidedQuestion(Guid Id, string Text);
internal sealed record TimelineFactGuidedAnswerInput(Guid QuestionId, string Text);
internal sealed record TimelineFactGuidedActualAnswer(Guid Id, Guid OwnerId, Guid SessionId,
    TimelineFactGuidedCandidateId Candidate, long Round, Guid QuestionId, string Text);

// Binding lives on the immutable round, never in caller-supplied question/answer identity fields.
internal sealed class TimelineFactGuidedQuestionRound
{
    public Guid SessionId { get; }
    public TimelineFactGuidedCandidateId Candidate { get; }
    public long Number { get; }
    public IReadOnlyList<TimelineFactGuidedQuestion> Questions { get; }

    internal TimelineFactGuidedQuestionRound(Guid sessionId, TimelineFactGuidedCandidateId candidate,
        long number, IEnumerable<TimelineFactGuidedQuestion> questions)
    {
        SessionId = sessionId;
        Candidate = candidate;
        Number = number;
        Questions = Array.AsReadOnly(questions.ToArray());
    }
}

internal sealed class TimelineFactGuidedQuestionView
{
    public long Version { get; }
    public TimelineFactGuidedCandidateId? CurrentCandidate { get; }
    public TimelineFactGuidedQuestionRound? UnansweredRound { get; }
    public IReadOnlyList<TimelineFactGuidedQuestionRound> Rounds { get; }
    public IReadOnlyList<TimelineFactGuidedActualAnswer> Answers { get; }

    internal TimelineFactGuidedQuestionView(long version, TimelineFactGuidedCandidateId? candidate,
        TimelineFactGuidedQuestionRound? unanswered, IEnumerable<TimelineFactGuidedQuestionRound> rounds,
        IEnumerable<TimelineFactGuidedActualAnswer> answers)
    {
        Version = version;
        CurrentCandidate = candidate;
        UnansweredRound = unanswered;
        Rounds = Array.AsReadOnly(rounds.ToArray());
        Answers = Array.AsReadOnly(answers.ToArray());
    }
}

internal sealed partial class TimelineFactGuidedSessionStore
{
    private const int MaxGuidedQuestions = 100;
    private const int MaxGuidedQuestionCharacters = 2000;
    private const int MaxGuidedAnswerCharacters = 4000;
    private const int MaxGuidedQuestionArrayCharacters = 20000;

    public TimelineFactGuidedQuestionView? GetQuestions(TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required) => Locked<TimelineFactGuidedQuestionView?>(_ =>
    {
        if (!Authorized(handle, required)) return null;
        var slot = sessions[handle.Id];
        var state = slot.State;
        var candidates = slot.Session.Baseline.CandidateIds;
        Touch(handle.Id);
        return new(state.Version, state.ConfirmedCount < candidates.Count ? candidates[state.ConfirmedCount] : null,
            state.UnansweredRound, state.Rounds, state.Answers);
    });

    // Internal trusted seam: semantic validation precedes publication; model text never supplies identities or answers.
    public bool PublishTrustedQuestions(TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required,
        long expectedVersion, TimelineFactGuidedCandidateId candidate, TimelineFactGuidedOperation operation,
        IReadOnlyList<string>? questions)
    {
        var round = PrepareQuestionRound(operation, questions);
        return round is not null && PublishOutcome(handle, required, expectedVersion, candidate, operation,
            TimelineFactGuidedTrustedOutcome.Unresolved, round);
    }

    private static TimelineFactGuidedQuestionRound? PrepareQuestionRound(TimelineFactGuidedOperation operation,
        IReadOnlyList<string>? questions)
    {
        // Freeze and serialize outside the gate; no caller collection callbacks run while membership is locked.
        var texts = questions?.ToArray();
        if (operation is null || texts is null || texts.Length is < 1 or > MaxGuidedQuestions
            || texts.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > MaxGuidedQuestionCharacters)) return null;
        var issued = texts.Select(x => new TimelineFactGuidedQuestion(Guid.NewGuid(), x)).ToArray();
        // The question array includes issued IDs/text, not the round envelope, answers, or accumulated history.
        if (JsonSerializer.Serialize(issued).Length > MaxGuidedQuestionArrayCharacters) return null;
        return new TimelineFactGuidedQuestionRound(operation.SessionId, operation.Candidate, operation.Version, issued);
    }

    public bool SubmitAnswers(TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required,
        long expectedVersion, TimelineFactGuidedCandidateId candidate, IReadOnlyList<TimelineFactGuidedAnswerInput>? answers,
        CancellationToken callerLifetime = default)
    {
        var submitted = answers?.ToArray();
        if (submitted is null || submitted.Length is < 1 or > MaxGuidedQuestions
            || submitted.Any(x => x is null || x.QuestionId == Guid.Empty || string.IsNullOrWhiteSpace(x.Text)
                || x.Text.Length > MaxGuidedAnswerCharacters)
            || submitted.Select(x => x.QuestionId).Distinct().Count() != submitted.Length) return false;
        var texts = submitted.ToDictionary(x => x.QuestionId, x => x.Text);
        return Locked(_ =>
        {
            if (!Authorized(handle, required) || callerLifetime.IsCancellationRequested) return false;
            var slot = sessions[handle.Id];
            var state = slot.State;
            if (state.Version != expectedVersion || state.Version == long.MaxValue || state.Operation?.IsLive == true
                || slot.Session.Lifetime.IsCancellationRequested || state.UnansweredRound is not { } round
                || round.SessionId != handle.Id || round.Candidate != candidate
                || state.ConfirmedCount >= slot.Session.Baseline.CandidateIds.Count
                || slot.Session.Baseline.CandidateIds[state.ConfirmedCount] != candidate
                || texts.Count != round.Questions.Count || round.Questions.Any(x => !texts.ContainsKey(x.Id))) return false;
            var actual = round.Questions.Select(x => new TimelineFactGuidedActualAnswer(Guid.NewGuid(),
                slot.Session.Baseline.Identity.OwnerId, handle.Id, candidate, round.Number, x.Id, texts[x.Id])).ToArray();
            // Inspect original tokens at the mutation fence, independent of delayed linked callbacks.
            if (callerLifetime.IsCancellationRequested || slot.Session.Lifetime.IsCancellationRequested) return false;
            state.Answers.AddRange(actual);
            state.UnansweredRound = null;
            state.Version++;
            Touch(handle.Id);
            return true;
        });
    }
}
