using System.Text.Json;

namespace ProjectTimeline.BusinessLogic;

/// <summary>A server-issued question for a guided round.</summary>
/// <param name="Id">The issued question identity.</param>
/// <param name="Text">The question asked of the session owner.</param>
internal sealed record TimelineFactGuidedQuestion(Guid Id, string Text);

/// <summary>Caller-supplied text associated with an issued question.</summary>
/// <param name="QuestionId">The question being answered.</param>
/// <param name="Text">The submitted answer text.</param>
internal sealed record TimelineFactGuidedAnswerInput(Guid QuestionId, string Text);

/// <summary>A submitted answer bound to its originating round by the store.</summary>
/// <param name="Id">The server-issued answer identity.</param>
/// <param name="OwnerId">The owner of the originating guided session.</param>
/// <param name="SessionId">The session in which the answer was recorded.</param>
/// <param name="Candidate">The candidate that prompted the question.</param>
/// <param name="Round">The originating round number.</param>
/// <param name="QuestionId">The issued question that was answered.</param>
/// <param name="Text">The literal submitted answer.</param>
internal sealed record TimelineFactGuidedActualAnswer(
    Guid Id,
    Guid OwnerId,
    Guid SessionId,
    TimelineFactGuidedCandidateId Candidate,
    long Round,
    Guid QuestionId,
    string Text);

/// <summary>An immutable round carrying the server's session and candidate binding.</summary>
internal sealed class TimelineFactGuidedQuestionRound
{
    /// <summary>Gets the session that issued the round.</summary>
    public Guid SessionId { get; }

    /// <summary>Gets the candidate that raised the questions.</summary>
    public TimelineFactGuidedCandidateId Candidate { get; }

    /// <summary>Gets the round number taken from the issuing operation version.</summary>
    public long Number { get; }

    /// <summary>Gets the issued questions in their original order.</summary>
    public IReadOnlyList<TimelineFactGuidedQuestion> Questions { get; }

    /// <summary>Copies the issued questions and records their round binding.</summary>
    internal TimelineFactGuidedQuestionRound(
        Guid sessionId,
        TimelineFactGuidedCandidateId candidate,
        long number,
        IEnumerable<TimelineFactGuidedQuestion> questions)
    {
        SessionId = sessionId;
        Candidate = candidate;
        Number = number;
        Questions = Array.AsReadOnly(questions.ToArray());
    }
}

/// <summary>A detached snapshot of a session's guided questions and submitted answers.</summary>
internal sealed class TimelineFactGuidedQuestionView
{
    /// <summary>Gets the session version at capture.</summary>
    public long Version { get; }

    /// <summary>Gets the next candidate to account for, if one remains.</summary>
    public TimelineFactGuidedCandidateId? CurrentCandidate { get; }

    /// <summary>Gets the pending round, if any.</summary>
    public TimelineFactGuidedQuestionRound? UnansweredRound { get; }

    /// <summary>Gets all issued rounds, including any pending round.</summary>
    public IReadOnlyList<TimelineFactGuidedQuestionRound> Rounds { get; }

    /// <summary>Gets the actual answers recorded so far.</summary>
    public IReadOnlyList<TimelineFactGuidedActualAnswer> Answers { get; }

    /// <summary>Copies the round and answer histories into a versioned snapshot.</summary>
    internal TimelineFactGuidedQuestionView(
        long version,
        TimelineFactGuidedCandidateId? candidate,
        TimelineFactGuidedQuestionRound? unanswered,
        IEnumerable<TimelineFactGuidedQuestionRound> rounds,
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
    /// <summary>Maximum number of questions or submitted answers in one round.</summary>
    private const int MaxGuidedQuestions = 100;

    /// <summary>Maximum number of UTF-16 code units in one question.</summary>
    private const int MaxGuidedQuestionCharacters = 2000;

    /// <summary>Maximum number of UTF-16 code units in one answer.</summary>
    private const int MaxGuidedAnswerCharacters = 4000;

    /// <summary>Maximum serialized JSON string length of the issued question array.</summary>
    private const int MaxGuidedQuestionArrayCharacters = 20000;

    /// <summary>Copies the authorized session's current questions and answers, or returns null.</summary>
    public TimelineFactGuidedQuestionView? GetQuestions(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required) => Locked<TimelineFactGuidedQuestionView?>(_ =>
    {
        if (!Authorized(handle, required))
            return null;
        var slot = sessions[handle.Id];
        var state = slot.State;
        var candidates = slot.Session.Baseline.CandidateIds;
        Touch(handle.Id);
        return new(state.Version, state.ConfirmedCount < candidates.Count ? candidates[state.ConfirmedCount] : null,
            state.UnansweredRound, state.Rounds, state.Answers);
    });

    /// <summary>Publishes a server-bound question round for an unresolved candidate.</summary>
    /// <remarks>The trusted caller must perform semantic validation; text does not supply identities or answers.</remarks>
    public bool PublishTrustedQuestions(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required,
        long expectedVersion,
        TimelineFactGuidedCandidateId candidate,
        TimelineFactGuidedOperation operation,
        IReadOnlyList<string>? questions)
    {
        var round = PrepareQuestionRound(operation, questions);
        return round is not null && PublishOutcome(handle, required, expectedVersion, candidate, operation,
            TimelineFactGuidedTrustedOutcome.Unresolved, round);
    }

    /// <summary>Validates question text and size, then issues question IDs in the operation's round.</summary>
    private static TimelineFactGuidedQuestionRound? PrepareQuestionRound(
        TimelineFactGuidedOperation operation,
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

    /// <summary>Records exactly one answer per pending question and closes the round for the authorized session.</summary>
    public bool SubmitAnswers(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required,
        long expectedVersion,
        TimelineFactGuidedCandidateId candidate,
        IReadOnlyList<TimelineFactGuidedAnswerInput>? answers,
        CancellationToken callerLifetime = default)
    {
        var submitted = answers?.ToArray();
        if (submitted is null || submitted.Length is < 1 or > MaxGuidedQuestions
            || submitted.Any(x => x is null || x.QuestionId == Guid.Empty || string.IsNullOrWhiteSpace(x.Text)
                || x.Text.Length > MaxGuidedAnswerCharacters)
            || submitted.Select(x => x.QuestionId).Distinct().Count() != submitted.Length)
            return false;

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
                || texts.Count != round.Questions.Count || round.Questions.Any(x => !texts.ContainsKey(x.Id)))
                return false;

            // Store answers in issued question order and take ownership information from the session.
            var actual = round.Questions.Select(x => new TimelineFactGuidedActualAnswer(
                Guid.NewGuid(),
                slot.Session.Baseline.Identity.OwnerId,
                handle.Id,
                candidate,
                round.Number,
                x.Id,
                texts[x.Id])).ToArray();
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
