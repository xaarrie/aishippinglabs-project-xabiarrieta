using ProjectTimeline.BusinessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests issuance and exact literal resolution of guided answer evidence within a live operation.</summary>
public sealed class TimelineFactGuidedAnswerEvidenceTests
{
    /// <summary>Provides repeated literal text and Unicode boundary cases for answer spans.</summary>
    private const string AnswerText = "  echo 😀 echo\r\n e\u0301 ";

    /// <summary>Checks that issuing a catalogue retains the actual answer and offsets without consuming the current operation.</summary>
    [Fact]
    public void Issuance_preserves_actual_identity_and_literal_offsets_without_consuming_or_advancing()
    {
        using var h = new Harness();
        h.Round("Same?", "Same?");
        using var lease = h.Reserve();
        var before = h.View;
        var catalogue = h.Issue(lease);
        Assert.Same(catalogue, h.Issue(lease));
        Assert.Same(h.Baseline, catalogue.Baseline);
        Assert.Same(lease, catalogue.Operation);
        Assert.Equal(h.Handle.Id, catalogue.SessionId);
        Assert.Equal(lease.Version, catalogue.Version);
        Assert.Equal(lease.Candidate, catalogue.RequestingCandidate);
        Assert.Equal(2, catalogue.Entries.Count);
        for (var i = 0; i < catalogue.Entries.Count; i++)
        {
            var entry = catalogue.Entries[i];
            var actual = before.Answers[i];
            Assert.Equal(new(TimelineFactGuidedAnswerReference.GuidedNamespace, actual.OwnerId, actual.SessionId,
                actual.Candidate, actual.Round, actual.QuestionId, actual.Id), entry.Reference);
            Assert.Equal("Same?", entry.Question);
            Assert.Equal(AnswerText, entry.Text);
            foreach (var start in new[] { 2, 10 })
            {
                var origin = Assert.IsType<TimelineFactGuidedAnswerOrigin>(h.Read(lease, catalogue, entry.Reference, start, 4, "echo"));
                Assert.Equal(new(entry.Reference, start, 4, "echo"), origin);
            }
            Assert.NotNull(h.Read(lease, catalogue, entry.Reference, 7, 2, "😀"));
            Assert.NotNull(h.Read(lease, catalogue, entry.Reference, 0, AnswerText.Length, AnswerText));
        }
        Assert.Equal(2, catalogue.Entries.Select(x => x.Reference.AnswerId).Distinct().Count());
        Assert.Equal(2, catalogue.Entries.Select(x => x.Reference.QuestionId).Distinct().Count());
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedAnswerEvidenceEntry>)catalogue.Entries).Clear());
        Assert.Equal(before.Version, h.View.Version);
        Assert.Equal(before.Rounds, h.View.Rounds);
        Assert.Equal(before.Answers, h.View.Answers);
        Assert.Equal(before.CurrentCandidate, h.View.CurrentCandidate);
        Assert.Empty(h.Progress.ConfirmedCandidates);
        Assert.True(h.Progress.OperationInFlight);
        Assert.True(h.Store.PublishTrustedOutcome(h.Handle, h.Baseline, lease.Version, lease.Candidate, lease,
            TimelineFactGuidedTrustedOutcome.Unresolved));
    }

    /// <summary>Starts with no evidence and carries forward all earlier rounds with their original candidate identities.</summary>
    [Fact]
    public void Empty_history_is_empty_and_later_candidates_keep_every_original_round_and_candidate()
    {
        using var h = new Harness();
        using (var emptyLease = h.Reserve())
        {
            var empty = h.Issue(emptyLease);
            Assert.Empty(empty.Entries);
            Assert.Null(h.Read(emptyLease, empty, new("GUIDED", h.Baseline.Identity.OwnerId, h.Handle.Id,
                emptyLease.Candidate, 1, Guid.NewGuid(), Guid.NewGuid())));
        }
        h.Round("Same?");
        h.Round("Same?");
        using (var advance = h.Reserve())
            Assert.True(h.Store.PublishTrustedOutcome(h.Handle, h.Baseline, advance.Version, advance.Candidate,
                advance, TimelineFactGuidedTrustedOutcome.Resolved));
        h.Round("Same?");
        using var lease = h.Reserve();
        var catalogue = h.Issue(lease);
        Assert.Equal(h.Baseline.CandidateIds[1], catalogue.RequestingCandidate);
        Assert.Equal(3, catalogue.Entries.Count);
        Assert.Equal(3, catalogue.Entries.Select(x => x.Reference.Round).Distinct().Count());
        Assert.Equal(3, catalogue.Entries.Select(x => x.Reference.AnswerId).Distinct().Count());
        Assert.Equal(3, catalogue.Entries.Select(x => x.Reference.QuestionId).Distinct().Count());
        Assert.Equal(new[] { h.Baseline.CandidateIds[0], h.Baseline.CandidateIds[0], lease.Candidate },
            catalogue.Entries.Select(x => x.Reference.Candidate));
        Assert.All(catalogue.Entries, x => Assert.NotNull(h.Read(lease, catalogue, x.Reference)));
        Assert.Single(h.Progress.ConfirmedCandidates);
    }

    /// <summary>Requires exact registration, baseline, version, candidate, and operation when issuing or resolving evidence.</summary>
    [Fact]
    public void Every_capture_and_resolution_requires_exact_authentication_baseline_version_candidate_and_operation()
    {
        using var h = new Harness();
        h.Round("Question?");
        using var lease = h.Reserve();
        var catalogue = h.Issue(lease);
        void Reject(TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline baseline, long version,
            TimelineFactGuidedCandidateId candidate, TimelineFactGuidedOperation operation)
        {
            Assert.Null(h.Store.IssueAnswerCatalogue(handle, baseline, version, candidate, operation));
            Assert.Null(h.Store.ResolveAnswerEvidence(handle, baseline, version, candidate, operation, catalogue,
                catalogue.Entries[0].Reference, 2, 4, "echo"));
        }
        var identity = h.Baseline.Identity;
        foreach (var changed in new[] { identity with { OwnerId = Guid.NewGuid() },
            identity with { Scope = identity.Scope with { ProjectId = Guid.NewGuid() } },
            identity with { Scope = identity.Scope with { TimelineId = Guid.NewGuid() } },
            identity with { Scope = identity.Scope with { EntryId = Guid.NewGuid() } },
            identity with { ExpectedRevision = identity.ExpectedRevision + 1 },
            identity with { ResultHash = "changed" }, identity with { SupportJson = null } })
            Reject(h.Handle, new(changed, h.Baseline.AdditionIds), lease.Version, lease.Candidate, lease);
        Reject(h.Handle, new(identity, h.Baseline.AdditionIds.Reverse()), lease.Version, lease.Candidate, lease);
        foreach (var handle in new[] { new TimelineFactGuidedSessionHandle(h.Handle.Id, new string('0', 64)),
            new TimelineFactGuidedSessionHandle(Guid.NewGuid(), h.Handle.Capability), h.Store.Register(h.Baseline), null! })
            Reject(handle, h.Baseline, lease.Version, lease.Candidate, lease);
        foreach (var candidate in new[] { h.Baseline.CandidateIds[1], lease.Candidate with { EntryId = Guid.NewGuid() },
            lease.Candidate with { GenerationId = Guid.NewGuid() }, lease.Candidate with { AdditionId = Guid.NewGuid() } })
            Reject(h.Handle, h.Baseline, lease.Version, candidate, lease);
        foreach (var version in new[] { -1L, lease.Version - 1, lease.Version + 1, long.MaxValue })
            Reject(h.Handle, h.Baseline, version, lease.Candidate, lease);
        using var forged = new TimelineFactGuidedOperation(h.Handle.Id, lease.Version, lease.Candidate, h.Session.Lifetime, default);
        Reject(h.Handle, h.Baseline, lease.Version, lease.Candidate, forged);
        Reject(h.Handle, h.Baseline, lease.Version, lease.Candidate, null!);
        Reject(h.Handle, null!, lease.Version, lease.Candidate, lease);
        Assert.NotNull(h.Read(lease, catalogue));
        Assert.Equal(lease.Version, h.View.Version);
        Assert.Single(h.View.Answers);
        Assert.Empty(h.Progress.ConfirmedCandidates);
    }

    /// <summary>Rejects fabricated, copied, and foreign catalogues and does not treat forged history as evidence.</summary>
    [Fact]
    public void Constructed_copied_foreign_catalogues_and_forged_history_are_not_authority()
    {
        using var h = new Harness();
        h.Round("Question?");
        using var lease = h.Reserve();
        var catalogue = h.Issue(lease);
        var actual = h.View.Answers[0] with { Text = "forged" };
        var history = new TimelineFactGuidedQuestionView(lease.Version, lease.Candidate, null, h.View.Rounds, [actual]);
        var entries = catalogue.Entries.ToArray();
        var copy = new TimelineFactGuidedAnswerCatalogue(h.Handle.Id, h.Baseline, lease.Version, lease.Candidate, lease, entries);
        entries[0] = entries[0] with { Text = history.Answers[0].Text, Question = "forged?" };
        var forged = new TimelineFactGuidedAnswerCatalogue(h.Handle.Id, h.Baseline, lease.Version, lease.Candidate, lease, entries);
        Assert.Equal(AnswerText, copy.Entries[0].Text);
        Assert.Null(h.Read(lease, copy));
        Assert.Null(h.Read(lease, forged, start: 0, length: 6, quote: "forged"));
        Assert.Null(h.Read(lease, null!, catalogue.Entries[0].Reference));
        using var foreignStore = new TimelineFactGuidedSessionStore(1, TimeSpan.FromMinutes(10));
        var foreign = foreignStore.Register(h.Baseline);
        using var foreignLease = foreignStore.ReserveOperation(foreign, h.Baseline, 0, lease.Candidate)!;
        var foreignCatalogue = foreignStore.IssueAnswerCatalogue(foreign, h.Baseline, foreignLease.Version,
            foreignLease.Candidate, foreignLease)!;
        Assert.Empty(foreignCatalogue.Entries);
        Assert.Null(h.Read(lease, foreignCatalogue, catalogue.Entries[0].Reference));
        Assert.Null(h.Store.IssueAnswerCatalogue(h.Handle, h.Baseline, lease.Version, lease.Candidate, foreignLease));
        Assert.Null(foreignStore.IssueAnswerCatalogue(h.Handle, h.Baseline, lease.Version, lease.Candidate, lease));
        Assert.Null(foreignStore.ResolveAnswerEvidence(foreign, h.Baseline, foreignLease.Version, foreignLease.Candidate,
            foreignLease, catalogue, catalogue.Entries[0].Reference, 2, 4, "echo"));
        Assert.NotNull(h.Read(lease, catalogue, catalogue.Entries[0].Reference with { }));
    }

    /// <summary>Checks that an obsolete operation or catalogue cannot authorize work in a fresh lease.</summary>
    [Theory]
    [InlineData("followup")]
    [InlineData("replacement")]
    [InlineData("advance")]
    public void Completed_or_replaced_operations_and_old_catalogues_cannot_authorize_new_work(string change)
    {
        using var h = new Harness();
        h.Round("Question?");
        using var lease = h.Reserve();
        var catalogue = h.Issue(lease);
        if (change == "replacement") lease.Dispose();
        else if (change == "advance")
            Assert.True(h.Store.PublishTrustedOutcome(h.Handle, h.Baseline, lease.Version, lease.Candidate,
                lease, TimelineFactGuidedTrustedOutcome.Resolved));
        else
        {
            Assert.True(h.Store.PublishTrustedQuestions(h.Handle, h.Baseline, lease.Version, lease.Candidate, lease, ["Followup?"]));
            Assert.Null(h.Read(lease, catalogue));
            h.Answer();
        }
        using var next = h.Reserve();
        Assert.Null(h.Store.IssueAnswerCatalogue(h.Handle, h.Baseline, lease.Version, lease.Candidate, lease));
        Assert.Null(h.Read(lease, catalogue));
        Assert.Null(h.Read(next, catalogue));
        var current = h.Issue(next);
        Assert.NotSame(catalogue, current);
        Assert.Single(catalogue.Entries);
        Assert.NotNull(h.Read(next, current, catalogue.Entries[0].Reference));
    }

    /// <summary>Checks that cancelled or retired lifetimes reject both capture and resolution.</summary>
    [Theory]
    [InlineData("lease")]
    [InlineData("caller")]
    [InlineData("cancel")]
    [InlineData("expire")]
    [InlineData("dispose")]
    public void Cancelled_disposed_or_retired_lifetimes_reject_capture_and_resolution(string reason)
    {
        using var h = new Harness();
        h.Round("Question?");
        using var caller = new CancellationTokenSource();
        using var lease = h.Reserve(caller.Token);
        var catalogue = h.Issue(lease);
        if (reason == "lease") lease.Dispose();
        else if (reason == "caller") caller.Cancel();
        else if (reason == "cancel") Assert.True(h.Store.Cancel(h.Handle, h.Baseline));
        else if (reason == "expire") h.Clock.Advance();
        else h.Store.Dispose();
        TimelineFactGuidedAnswerCatalogue? Capture() => h.Store.IssueAnswerCatalogue(h.Handle, h.Baseline,
            lease.Version, lease.Candidate, lease);
        if (reason == "dispose")
        {
            Assert.Throws<ObjectDisposedException>(() => Capture());
            Assert.Throws<ObjectDisposedException>(() => h.Read(lease, catalogue));
        }
        else
        {
            Assert.Null(Capture());
            Assert.Null(h.Read(lease, catalogue));
        }
        Assert.Equal(AnswerText, catalogue.Entries[0].Text);
    }

    /// <summary>Requires original cancellation to block evidence even when linked notification is delayed.</summary>
    [Theory]
    [InlineData("caller")]
    [InlineData("session")]
    public async Task Original_cancellation_fences_apply_before_delayed_linked_notification(string reason)
    {
        using var h = new Harness();
        h.Round("Question?");
        using var caller = new CancellationTokenSource();
        using var lease = h.Reserve(caller.Token);
        var catalogue = h.Issue(lease);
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
            Assert.Null(h.Store.IssueAnswerCatalogue(h.Handle, h.Baseline, lease.Version, lease.Candidate, lease));
            Assert.Null(h.Read(lease, catalogue));
        }
        finally
        {
            release.Set();
            await cancellation.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    /// <summary>Resolves by typed provenance and not by equality of answer text.</summary>
    [Fact]
    public void Namespace_and_each_provenance_component_are_required_even_for_equal_answer_text()
    {
        using var h = new Harness();
        h.Round("Same?", "Same?");
        using var lease = h.Reserve();
        var catalogue = h.Issue(lease);
        var reference = catalogue.Entries[0].Reference;
        foreach (var changed in new[] { reference with { Namespace = "current" }, reference with { Namespace = "review" },
            reference with { Namespace = "guided" }, reference with { OwnerId = Guid.NewGuid() },
            reference with { SessionId = Guid.NewGuid() }, reference with { Candidate = h.Baseline.CandidateIds[1] },
            reference with { Candidate = reference.Candidate with { EntryId = Guid.NewGuid() } },
            reference with { Candidate = reference.Candidate with { GenerationId = Guid.NewGuid() } },
            reference with { Round = reference.Round + 1 }, reference with { QuestionId = catalogue.Entries[1].Reference.QuestionId },
            reference with { AnswerId = catalogue.Entries[1].Reference.AnswerId } })
            Assert.Null(h.Read(lease, catalogue, changed));
        Assert.Null(h.Store.ResolveAnswerEvidence(h.Handle, h.Baseline, lease.Version, lease.Candidate, lease,
            catalogue, null!, 2, 4, "echo"));
        Assert.NotNull(h.Read(lease, catalogue));
    }

    /// <summary>Checks ordinal UTF-16 slices and rejects invalid boundaries, cross-answer ranges, and split surrogate pairs.</summary>
    [Fact]
    public void Spans_are_positive_bounded_ordinal_utf16_and_never_cross_answers_or_split_surrogate_pairs()
    {
        using var h = new Harness();
        h.Round("Same?", "Same?");
        using var lease = h.Reserve();
        var catalogue = h.Issue(lease);
        foreach (var span in new (int Start, int Length, string? Quote)[]
        {
            (-1, 4, "echo"), (int.MaxValue, 1, "e"), (2, int.MaxValue, "echo"), (2, -1, ""), (2, 0, ""),
            (3, 4, "echo"), (2, 4, "Echo"), (2, 4, null), (0, AnswerText.Length, AnswerText.Trim()),
            (AnswerText.Length - 2, 4, "  ec"), (AnswerText.Length, 1, "e"), (14, 2, "\n\n"), (17, 1, "é"),
            (7, 1, "\ud83d"), (8, 1, "\ude00"), (6, 2, " \ud83d"), (8, 2, "\ude00 ")
        })
            Assert.Null(h.Read(lease, catalogue, start: span.Start, length: span.Length, quote: span.Quote));
        Assert.NotNull(h.Read(lease, catalogue, start: 17, length: 2, quote: "e\u0301"));
        Assert.NotNull(h.Read(lease, catalogue, start: 14, length: 2, quote: "\r\n"));
        Assert.Equal(lease.Version, h.Progress.Version);
        Assert.Empty(h.Progress.ConfirmedCandidates);
        Assert.Equal(2, h.View.Answers.Count);
    }

    /// <summary>Drives answer rounds and evidence lookups through the original registered session.</summary>
    private sealed class Harness : IDisposable
    {
        /// <summary>Provides synthetic time for expiry scenarios.</summary>
        public Clock Clock { get; } = new();

        /// <summary>Maintains the live operation and actual answer records.</summary>
        public TimelineFactGuidedSessionStore Store { get; }

        /// <summary>Supplies the registered owner and ordered candidate identities.</summary>
        public TimelineFactGuidedBaseline Baseline { get; } = new(new(Guid.NewGuid(),
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), 4, "source", "Draft", DateTime.UnixEpoch,
            Guid.NewGuid(), 1, Guid.NewGuid(), 2, 1, "result", "input", "{}", "[]", new(1, 0, "Completed")),
            [Guid.NewGuid(), Guid.NewGuid()]);

        /// <summary>Holds the capability minted for the baseline.</summary>
        public TimelineFactGuidedSessionHandle Handle { get; }

        /// <summary>Holds the original session used for lifetime checks.</summary>
        public TimelineFactGuidedSession Session { get; }

        /// <summary>Reads current progress against the original registration.</summary>
        public TimelineFactGuidedProgress Progress => Store.GetProgress(Handle, Baseline)!;

        /// <summary>Reads the current question round and answer history.</summary>
        public TimelineFactGuidedQuestionView View => Store.GetQuestions(Handle, Baseline)!;

        /// <summary>Registers the baseline and retrieves the exact session.</summary>
        public Harness()
        {
            Store = new(2, TimeSpan.FromMinutes(20), Clock);
            Handle = Store.Register(Baseline);
            Session = Store.Find(Handle, Baseline)!;
        }

        /// <summary>Opens an operation for the current version and candidate.</summary>
        public TimelineFactGuidedOperation Reserve(CancellationToken caller = default) =>
            Assert.IsType<TimelineFactGuidedOperation>(Store.ReserveOperation(Handle, Baseline, Progress.Version,
                Progress.CurrentCandidate!.Value, caller));

        /// <summary>Publishes and answers a new question round through the real store.</summary>
        public void Round(params string[] questions)
        {
            using var lease = Reserve();
            Assert.True(Store.PublishTrustedQuestions(Handle, Baseline, lease.Version, lease.Candidate, lease, questions));
            Answer();
        }

        /// <summary>Submits an actual answer with the same literal text for each unanswered question.</summary>
        public void Answer() => Assert.True(Store.SubmitAnswers(Handle, Baseline, View.Version,
            Progress.CurrentCandidate!.Value, View.UnansweredRound!.Questions.Select(x =>
                new TimelineFactGuidedAnswerInput(x.Id, AnswerText)).ToArray()));

        /// <summary>Issues a catalogue bound to the supplied operation and requires success.</summary>
        public TimelineFactGuidedAnswerCatalogue Issue(TimelineFactGuidedOperation lease) =>
            Assert.IsType<TimelineFactGuidedAnswerCatalogue>(Store.IssueAnswerCatalogue(Handle, Baseline,
                lease.Version, lease.Candidate, lease));

        /// <summary>Asks the store to resolve an exact span, defaulting to the first issued reference.</summary>
        public TimelineFactGuidedAnswerOrigin? Read(TimelineFactGuidedOperation lease,
            TimelineFactGuidedAnswerCatalogue catalogue, TimelineFactGuidedAnswerReference? reference = null,
            int start = 2, int length = 4, string? quote = "echo") => Store.ResolveAnswerEvidence(Handle, Baseline,
                lease.Version, lease.Candidate, lease, catalogue, reference ?? catalogue.Entries[0].Reference, start, length, quote);

        /// <summary>Disposes the store and retires the registration.</summary>
        public void Dispose() => Store.Dispose();
    }

    /// <summary>Crosses the session expiry boundary without a real delay.</summary>
    private sealed class Clock : TimeProvider
    {
        private long ticks;

        /// <summary>Expresses synthetic timestamps in duration ticks.</summary>
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <summary>Returns the current synthetic timestamp.</summary>
        public override long GetTimestamp() => ticks;

        /// <summary>Advances the clock by one twenty-minute timeout interval.</summary>
        public void Advance() => ticks += TimeSpan.FromMinutes(20).Ticks;
    }
}
