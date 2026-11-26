using System.Text.Json;
using ProjectTimeline.BusinessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests guided question rounds, atomic answer submission, and retained answer history.</summary>
public sealed class TimelineFactGuidedSessionQuestionTests
{
    /// <summary>Separates answering from confirmation and retains actual answers through followups and candidate advance.</summary>
    [Fact]
    public void Required_rounds_gate_work_answers_never_confirm_and_history_survives_followups_and_advance()
    {
        using var h = new Harness();
        var text = new[] { "Same question?", "Same question?" };
        using var first = h.Reserve();
        Assert.True(h.Publish(first, text));
        var before = h.View;
        var round = Assert.IsType<TimelineFactGuidedQuestionRound>(before.UnansweredRound);
        text[0] = "client replacement";
        Assert.Equal("Same question?", round.Questions[0].Text);
        Assert.Equal(h.Handle.Id, round.SessionId);
        Assert.Equal(h.First, round.Candidate);
        Assert.Equal(first.Version, round.Number);
        Assert.Equal(2, round.Questions.Select(x => x.Id).Distinct().Count());
        Assert.All(round.Questions, x => Assert.NotEqual(Guid.Empty, x.Id));
        Assert.Null(h.Store.ReserveOperation(h.Handle, h.Baseline, before.Version, h.First));
        Assert.False(h.Store.PublishTrustedOutcome(h.Handle, h.Baseline, before.Version, h.First, first,
            TimelineFactGuidedTrustedOutcome.Resolved));
        var submitted = h.Inputs("  exact\ntext  ");
        Assert.True(h.Answer(submitted));
        submitted[0] = submitted[0] with { Text = "replacement" };
        var answered = h.View;
        Assert.Null(answered.UnansweredRound);
        Assert.Empty(h.Progress.ConfirmedCandidates);
        Assert.Equal(h.First, answered.CurrentCandidate);
        Assert.Equal(before.Version + 1, answered.Version);
        Assert.All(answered.Answers, x =>
        {
            Assert.Equal("  exact\ntext  ", x.Text);
            Assert.Equal(h.Baseline.Identity.OwnerId, x.OwnerId);
            Assert.Equal(h.Handle.Id, x.SessionId);
            Assert.Equal(h.First, x.Candidate);
            Assert.Equal(round.Number, x.Round);
            Assert.Contains(round.Questions, q => q.Id == x.QuestionId);
            Assert.NotEqual(Guid.Empty, x.Id);
            Assert.DoesNotContain(x.Id, round.Questions.Select(q => q.Id));
        });
        Assert.Equal(2, answered.Answers.Select(x => x.Id).Distinct().Count());
        Assert.Empty(before.Answers);
        Assert.NotNull(before.UnansweredRound);
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedQuestion>)round.Questions).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedQuestionRound>)answered.Rounds).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedActualAnswer>)answered.Answers).Clear());
        h.Ask("Same question?");
        var followup = h.View.UnansweredRound!;
        Assert.True(followup.Number > round.Number);
        Assert.DoesNotContain(followup.Questions[0].Id, round.Questions.Select(x => x.Id));
        Assert.False(h.Answer([submitted[0]]));
        Assert.True(h.Answer(h.Inputs("still exact")));
        h.Resolve();
        Assert.Equal(h.Baseline.CandidateIds[1], h.View.CurrentCandidate);
        Assert.Equal(answered.Answers, h.View.Answers.Take(2));
        h.Ask("Same question?");
        Assert.False(h.Answer([h.Inputs(view: before)[0]]));
        Assert.Equal(h.Baseline.CandidateIds[1], h.View.UnansweredRound!.Candidate);
        Assert.True(h.Answer(h.Inputs()));
        h.Resolve();
        Assert.Null(h.View.CurrentCandidate);
        Assert.Equal(3, h.View.Rounds.Count);
        Assert.Equal(4, h.View.Answers.Count);
        Assert.Equal(4, h.View.Answers.Select(x => x.Id).Distinct().Count());
        Assert.Equal(h.Baseline.CandidateIds, h.Progress.ConfirmedCandidates);
    }

    /// <summary>Requires the original registration and exact current candidate, round, and version for answer work.</summary>
    [Fact]
    public void Answers_and_views_require_exact_owner_capability_baseline_version_candidate_and_current_round()
    {
        using var h = new Harness();
        h.Ask("First?", "Second?");
        var before = h.View;
        var input = h.Inputs();
        var identity = h.Baseline.Identity;
        foreach (var changed in new[] { identity with { OwnerId = Guid.NewGuid() },
            identity with { Scope = identity.Scope with { ProjectId = Guid.NewGuid() } },
            identity with { Scope = identity.Scope with { TimelineId = Guid.NewGuid() } },
            identity with { Scope = identity.Scope with { EntryId = Guid.NewGuid() } },
            identity with { ResultHash = "changed" }, identity with { SupportJson = null } })
        {
            var other = new TimelineFactGuidedBaseline(changed, h.Baseline.AdditionIds);
            Assert.Null(h.Store.GetQuestions(h.Handle, other));
            Assert.False(h.Store.SubmitAnswers(h.Handle, other, before.Version, h.First, input));
        }
        foreach (var handle in new[] { new TimelineFactGuidedSessionHandle(h.Handle.Id, new string('0', 64)),
            new TimelineFactGuidedSessionHandle(Guid.NewGuid(), h.Handle.Capability) })
        {
            Assert.Null(h.Store.GetQuestions(handle, h.Baseline));
            Assert.False(h.Store.SubmitAnswers(handle, h.Baseline, before.Version, h.First, input));
        }
        foreach (var candidate in new[] { h.Baseline.CandidateIds[1], h.First with { EntryId = Guid.NewGuid() },
            h.First with { GenerationId = Guid.NewGuid() }, h.First with { AdditionId = Guid.NewGuid() } })
            Assert.False(h.Store.SubmitAnswers(h.Handle, h.Baseline, before.Version, candidate, input));
        foreach (var version in new[] { -1L, before.Version - 1, before.Version + 1, long.MaxValue })
            Assert.False(h.Store.SubmitAnswers(h.Handle, h.Baseline, version, h.First, input));
        var foreign = h.Store.Register(h.Baseline);
        using var lease = h.Store.ReserveOperation(foreign, h.Baseline, 0, h.First)!;
        Assert.True(h.Store.PublishTrustedQuestions(foreign, h.Baseline, lease.Version, h.First, lease, ["First?", "Second?"]));
        var foreignRound = h.Store.GetQuestions(foreign, h.Baseline)!.UnansweredRound!;
        Assert.False(h.Answer(foreignRound.Questions.Select(x => new TimelineFactGuidedAnswerInput(x.Id, "answer")).ToArray()));
        Assert.Equal(before.Version, h.View.Version);
        Assert.Empty(h.View.Answers);
        Assert.True(h.Answer(input));
    }

    /// <summary>Rejects incomplete or invalid answers as a unit without replacing stored answers.</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("empty-array")]
    [InlineData("count")]
    [InlineData("duplicate")]
    [InlineData("foreign")]
    [InlineData("empty-id")]
    [InlineData("empty-text")]
    [InlineData("blank-text")]
    [InlineData("long-text")]
    [InlineData("null-text")]
    [InlineData("null-item")]
    [InlineData("null-array")]
    public void Invalid_answer_payloads_are_atomic_and_never_replace_actual_answers(string kind)
    {
        using var h = new Harness();
        h.Ask("One?", "Two?");
        var before = h.View;
        var valid = h.Inputs();
        TimelineFactGuidedAnswerInput[]? invalid = kind switch
        {
            "missing" => valid.Take(1).ToArray(),
            "empty-array" => [],
            "count" => Enumerable.Repeat(valid[0], 101).ToArray(),
            "duplicate" => [valid[0], valid[0]],
            "foreign" => [valid[0], valid[1] with { QuestionId = Guid.NewGuid() }],
            "empty-id" => [valid[0], valid[1] with { QuestionId = Guid.Empty }],
            "null-array" => null,
            "null-item" => [valid[0], null!],
            _ => [valid[0], valid[1] with { Text = kind switch
                { "empty-text" => "", "blank-text" => " \t\n", "long-text" => new string('a', 4001), _ => null! } }]
        };
        Assert.False(h.Answer(invalid));
        Assert.Equal(before.Version, h.View.Version);
        Assert.Same(before.UnansweredRound, h.View.UnansweredRound);
        Assert.Empty(h.View.Answers);
        Assert.Empty(h.Progress.ConfirmedCandidates);
        Assert.True(h.Answer(valid));
        var actual = h.View.Answers;
        Assert.False(h.Answer(valid));
        Assert.Equal(actual, h.View.Answers);
    }

    /// <summary>Rejects invalid questions without consuming the live lease or updating progress.</summary>
    [Theory]
    [InlineData("empty")]
    [InlineData("count")]
    [InlineData("blank")]
    [InlineData("long")]
    [InlineData("null-item")]
    [InlineData("null-array")]
    [InlineData("serialized")]
    public void Invalid_question_payloads_leave_the_live_lease_and_state_untouched(string kind)
    {
        using var h = new Harness();
        using var lease = h.Reserve();
        string[]? invalid = kind switch
        {
            "empty" => [],
            "count" => Enumerable.Repeat("?", 101).ToArray(),
            "blank" => [" \n"],
            "long" => [new string('q', 2001)],
            "null-item" => [null!],
            "null-array" => null,
            _ => Enumerable.Repeat(new string('"', 2000), 2).ToArray()
        };
        Assert.False(h.Publish(lease, invalid));
        Assert.Equal(lease.Version, h.View.Version);
        Assert.Empty(h.View.Rounds);
        Assert.True(h.Progress.OperationInFlight);
        Assert.True(h.Publish(lease, ["valid?"]));
        Assert.False(h.Publish(lease, ["replay?"]));
    }

    /// <summary>Checks that the character budget applies to the question array, not its wrapper or accumulated history.</summary>
    [Fact]
    public void Question_array_character_limits_exclude_round_envelopes_and_cumulative_history()
    {
        using var h = new Harness();
        h.Ask(Enumerable.Repeat("?", 100).ToArray());
        Assert.Equal(100, h.View.UnansweredRound!.Questions.Count);
        Assert.True(h.Answer(h.Inputs(new string('a', 4000))));
        var texts = Enumerable.Repeat(new string('q', 2000), 9).Append("").ToArray();
        var prototype = texts.Select(x => new TimelineFactGuidedQuestion(Guid.Empty, x)).ToArray();
        texts[9] = new string('q', 20000 - JsonSerializer.Serialize(prototype).Length);
        h.Ask(texts);
        Assert.Equal(20000, JsonSerializer.Serialize(h.View.UnansweredRound!.Questions).Length);
        Assert.True(JsonSerializer.Serialize(h.View).Length > 20000);
        Assert.True(h.Answer(h.Inputs()));
        using var lease = h.Reserve();
        texts[9] += "q";
        Assert.False(h.Publish(lease, texts));
        Assert.True(h.Publish(lease, [new string('q', 2000)]));
    }

    /// <summary>Checks that late question publication still requires live membership and the original lifetime.</summary>
    [Theory]
    [InlineData("lease")]
    [InlineData("caller")]
    [InlineData("cancel")]
    [InlineData("expire")]
    [InlineData("dispose")]
    public void Late_question_publications_reuse_the_live_membership_and_original_token_fence(string reason)
    {
        using var h = new Harness();
        using var caller = new CancellationTokenSource();
        using var lease = h.Reserve(caller.Token);
        var retained = h.View;
        using var forged = new TimelineFactGuidedOperation(h.Handle.Id, lease.Version, h.First, h.Session.Lifetime, default);
        Assert.False(h.Publish(forged, ["forged?"]));
        Assert.False(h.Store.PublishTrustedQuestions(h.Handle, h.Baseline, lease.Version + 1, h.First, lease, ["stale?"]));
        Assert.False(h.Store.PublishTrustedQuestions(h.Handle, h.Baseline, lease.Version, h.Baseline.CandidateIds[1], lease, ["other?"]));
        if (reason == "lease") lease.Dispose();
        else if (reason == "caller") caller.Cancel();
        else h.Retire(reason);
        if (reason == "dispose") Assert.Throws<ObjectDisposedException>(() => h.Publish(lease, ["late?"]));
        else Assert.False(h.Publish(lease, ["late?"]));
        Assert.Empty(retained.Rounds);
        Assert.Empty(retained.Answers);
    }

    /// <summary>Checks cancellation precedence while callbacks delay notification to a linked token.</summary>
    [Theory]
    [InlineData("caller")]
    [InlineData("cancel")]
    public async Task Questions_cannot_publish_while_original_cancellation_callbacks_delay_linked_notification(string reason)
    {
        using var h = new Harness();
        using var caller = new CancellationTokenSource();
        using var lease = h.Reserve(caller.Token);
        var retained = h.View;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var token = reason == "caller" ? caller.Token : h.Session.Lifetime;
        using var blocking = token.Register(() => { entered.Set(); release.Wait(); });
        var cancellation = Task.Run(() =>
        {
            if (reason == "caller") caller.Cancel();
            else Assert.True(h.Store.Cancel(h.Handle, h.Baseline));
        });
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(lease.Lifetime.IsCancellationRequested);
            Assert.False(h.Publish(lease, ["late?"]));
        }
        finally
        {
            release.Set();
            await cancellation.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Empty(retained.Rounds);
    }

    /// <summary>Checks that a previously issued question view cannot replace live authority for submitting answers.</summary>
    [Theory]
    [InlineData("caller")]
    [InlineData("cancel")]
    [InlineData("expire")]
    [InlineData("dispose")]
    public void Cached_question_views_and_cancelled_callers_do_not_authorize_answers(string reason)
    {
        using var h = new Harness();
        h.Ask("Question?");
        var retained = h.View;
        var input = h.Inputs();
        using var caller = new CancellationTokenSource();
        if (reason == "caller") caller.Cancel();
        else h.Retire(reason);
        bool Submit() => h.Store.SubmitAnswers(h.Handle, h.Baseline, retained.Version, h.First, input, caller.Token);
        if (reason == "dispose") Assert.Throws<ObjectDisposedException>(() => Submit());
        else Assert.False(Submit());
        Assert.Empty(retained.Answers);
        Assert.NotNull(retained.UnansweredRound);
        if (reason == "caller") Assert.True(h.Answer(input));
    }

    /// <summary>Allows only one complete round submission to win while retaining a distinct ID for each answer.</summary>
    [Fact]
    public void Concurrent_complete_round_submissions_have_one_winner_and_preserve_distinct_actual_answer_ids()
    {
        using var h = new Harness();
        h.Ask("One?", "Two?");
        var input = h.Inputs();
        var version = h.View.Version;
        var winners = 0;
        Parallel.For(0, 24, _ =>
        {
            if (h.Store.SubmitAnswers(h.Handle, h.Baseline, version, h.First, input)) Interlocked.Increment(ref winners);
        });
        Assert.Equal(1, winners);
        Assert.Equal(version + 1, h.View.Version);
        Assert.Equal(2, h.View.Answers.Select(x => x.Id).Distinct().Count());
        Assert.Empty(h.Progress.ConfirmedCandidates);
    }

    /// <summary>Registers a two-candidate session and drives real question, answer, and resolution transitions.</summary>
    private sealed class Harness : IDisposable
    {
        private readonly Clock clock = new();

        /// <summary>Owns the in-memory round state and operation leases.</summary>
        public TimelineFactGuidedSessionStore Store { get; }

        /// <summary>Defines the original owner, source, and two-candidate order.</summary>
        public TimelineFactGuidedBaseline Baseline { get; } = new(new(Guid.NewGuid(),
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), 4, "source", "Draft", DateTime.UnixEpoch,
            Guid.NewGuid(), 1, Guid.NewGuid(), 2, 1, "result", "input", "{}", "[]", new(1, 0, "Completed")),
            [Guid.NewGuid(), Guid.NewGuid()]);

        /// <summary>Holds the session capability returned by the store.</summary>
        public TimelineFactGuidedSessionHandle Handle { get; }

        /// <summary>Holds the original session for cancellation and retirement checks.</summary>
        public TimelineFactGuidedSession Session { get; }

        /// <summary>Identifies the first registered candidate.</summary>
        public TimelineFactGuidedCandidateId First => Baseline.CandidateIds[0];

        /// <summary>Reads the currently published progress.</summary>
        public TimelineFactGuidedProgress Progress => Store.GetProgress(Handle, Baseline)!;

        /// <summary>Reads the current unanswered round and retained history.</summary>
        public TimelineFactGuidedQuestionView View => Store.GetQuestions(Handle, Baseline)!;

        /// <summary>Registers the baseline and captures the original live session.</summary>
        public Harness()
        {
            Store = new(2, TimeSpan.FromMinutes(20), clock);
            Handle = Store.Register(Baseline);
            Session = Store.Find(Handle, Baseline)!;
        }

        /// <summary>Reserves a lease for the current version and candidate.</summary>
        public TimelineFactGuidedOperation Reserve(CancellationToken caller = default) =>
            Assert.IsType<TimelineFactGuidedOperation>(Store.ReserveOperation(Handle, Baseline, Progress.Version,
                Progress.CurrentCandidate!.Value, caller));

        /// <summary>Attempts to publish the supplied question array under the exact lease.</summary>
        public bool Publish(TimelineFactGuidedOperation lease, string[]? texts) => Store.PublishTrustedQuestions(
            Handle, Baseline, lease.Version, lease.Candidate, lease, texts);

        /// <summary>Reserves a lease and requires a successful question publication.</summary>
        public void Ask(params string[] texts)
        {
            using var lease = Reserve();
            Assert.True(Publish(lease, texts));
        }

        /// <summary>Builds one answer per unanswered question in the chosen view.</summary>
        public TimelineFactGuidedAnswerInput[] Inputs(string text = "answer", TimelineFactGuidedQuestionView? view = null) =>
            (view ?? View).UnansweredRound!.Questions.Select(x => new TimelineFactGuidedAnswerInput(x.Id, text)).ToArray();

        /// <summary>Submits the payload for the current candidate at the current question-view version.</summary>
        public bool Answer(TimelineFactGuidedAnswerInput[]? input) => Store.SubmitAnswers(Handle, Baseline,
            View.Version, Progress.CurrentCandidate!.Value, input);

        /// <summary>Publishes an explicit resolved outcome, separately from answering questions.</summary>
        public void Resolve()
        {
            using var lease = Reserve();
            Assert.True(Store.PublishTrustedOutcome(Handle, Baseline, lease.Version, lease.Candidate, lease,
                TimelineFactGuidedTrustedOutcome.Resolved));
        }

        /// <summary>Retires the session through explicit cancellation, disposal, or expiry cleanup.</summary>
        public void Retire(string reason)
        {
            if (reason == "cancel") Assert.True(Store.Cancel(Handle, Baseline));
            else if (reason == "dispose") Store.Dispose();
            else
            {
                clock.Advance();
                Assert.Equal(1, Store.Cleanup());
            }
        }

        /// <summary>Releases the session store and its registrations.</summary>
        public void Dispose() => Store.Dispose();
    }

    /// <summary>Moves fixture time directly to the expiry boundary on demand.</summary>
    private sealed class Clock : TimeProvider
    {
        private long ticks;

        /// <summary>Reports timestamps in duration ticks.</summary>
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <summary>Returns the current synthetic timestamp.</summary>
        public override long GetTimestamp() => ticks;

        /// <summary>Advances by the fixture's twenty-minute expiry interval.</summary>
        public void Advance() => ticks += TimeSpan.FromMinutes(20).Ticks;
    }
}
