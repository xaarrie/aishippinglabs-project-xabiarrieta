using System.Collections;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests delivery of exact entry and imported-answer literals from the retained current source.</summary>
public sealed class TimelineFactGuidedCurrentSourceDeliveryTests
{
    /// <summary>Rejects an equal but separately captured baseline as a substitute for the original binding.</summary>
    [Fact]
    public async Task Equal_recaptured_baseline_is_not_the_original_store_binding()
    {
        using var f = await Fixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            await using var db = f.Open();
            var recaptured = await TimelineFactGuidedReviewInput.CaptureAsync(db, f.Scope, f.Actor.Id, false);
            Assert.True(f.Input.Baseline.Matches(recaptured.Baseline));
            Assert.NotSame(f.Input.Baseline, recaptured.Baseline);
            var delivery = new TimelineFactGuidedCurrentSourceDelivery(recaptured, f.Store, f.Handle);
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.PrepareAsync(delivery));
            Assert.Empty(delivery.PreparedReturns);
        });
    }

    /// <summary>Checks immutable, bounded source literals without candidate accounting changes.</summary>
    [Theory]
    [InlineData("Entry")]
    [InlineData("Clarification")]
    public async Task Selected_original_literals_are_bounded_immutable_and_do_not_advance_accounting(string kind)
    {
        using var f = await Fixture.CreateAsync(kind);
        await f.ReadOnlyAsync(async () =>
        {
            var delivery = new TimelineFactGuidedCurrentSourceDelivery(f.Input, f.Store, f.Handle);
            var before = JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline));
            var catalogue = f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate, f.Operation);
            Assert.Equal("GUIDED replacement must not leak", Assert.Single(catalogue!.Entries).Text);
            var result = await f.PrepareAsync(delivery);
            var payload = result.Payload;
            var selected = f.Input.Select(f.Operation.Candidate);
            Assert.Equal("SelectedOriginalPassages", payload.Kind);
            Assert.Equal(selected.Id, payload.CandidateId);
            Assert.Equal(f.Input.Original.SourceFingerprint, payload.SourceFingerprint);
            Assert.Equal(selected.Candidate, payload.Candidate);
            Assert.Equal(selected.Passages, payload.Passages);
            Assert.NotSame(selected.Candidate, payload.Candidate);
            Assert.NotSame(selected.Passages[0], payload.Passages[0]);
            Assert.DoesNotContain("GUIDED replacement must not leak", JsonSerializer.Serialize(payload));
            foreach (var passage in payload.Passages)
            {
                var text = passage.Field switch
                {
                    "Title" => f.Entry.Title,
                    "Content" => f.Entry.Content,
                    _ => Assert.Single(f.Input.Original.Questions).Answer!
                };
                Assert.Equal(text.Substring(passage.Start, passage.Length), passage.Text);
                if (passage.Field == "Answer")
                {
                    var question = Assert.Single(f.Input.Original.Questions);
                    Assert.Contains($"generation:{question.ExtractionGenerationId:N}:answer:{question.ExtractionAnswerId:N}", passage.AnswerReference!);
                }
            }
            Assert.Equal(kind == "Clarification", payload.Passages.Any(x => x.Field == "Answer"));
            var json = JsonSerializer.SerializeToElement(payload);
            Assert.Equal(new[] { "Candidate", "CandidateId", "Kind", "Passages", "ReturnId", "SourceFingerprint" },
                json.EnumerateObject().Select(x => x.Name).Order());
            Assert.Equal(Math.Max(JsonSerializer.SerializeToUtf8Bytes(payload).Length,
                JsonSerializer.SerializeToUtf8Bytes(payload, JsonSerializerOptions.Web).Length), result.SerializedBytes);
            Assert.Equal(before, JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline)));
            Assert.True(f.Operation.IsLive);
            Assert.Same(catalogue, f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate, f.Operation));
            var snapshot = delivery.PreparedReturns;
            Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedCurrentSourcePayload>)snapshot).Clear());
            Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactReviewPassage>)payload.Passages).Clear());
            var fresh = new TimelineFactGuidedCurrentSourceDelivery(f.Input, f.Store, f.Handle);
            Assert.Empty(fresh.PreparedReturns);
            await f.PrepareAsync(delivery);
            Assert.Single(snapshot);
            Assert.Equal(2, delivery.PreparedReturns.Count);
            Assert.Empty(fresh.PreparedReturns);
        });
    }

    /// <summary>Requires authority failures to leave delivery records and accounting untouched.</summary>
    [Theory]
    [InlineData("baseline")]
    [InlineData("store")]
    [InlineData("handle")]
    [InlineData("capability")]
    [InlineData("operation")]
    [InlineData("version")]
    [InlineData("entry")]
    [InlineData("generation")]
    [InlineData("addition")]
    [InlineData("finished")]
    [InlineData("callerCancelled")]
    [InlineData("sessionCancelled")]
    [InlineData("actor")]
    [InlineData("scope")]
    public async Task Authority_failures_leave_preparations_and_accounting_unchanged(string change)
    {
        using var f = await Fixture.CreateAsync();
        using var otherStore = new TimelineFactGuidedSessionStore(1, TimeSpan.FromHours(1));
        var store = change == "store" ? otherStore : f.Store;
        var handle = f.Handle;
        var operation = f.Operation;
        if (change == "baseline")
        {
            var clone = new TimelineFactGuidedBaseline(f.Input.Baseline.Identity, f.Input.Baseline.AdditionIds);
            handle = store.Register(clone);
            operation = store.ReserveOperation(handle, clone, 0, operation.Candidate)!;
        }
        if (change == "handle") handle = store.Register(f.Input.Baseline);
        if (change == "capability") handle = new(handle.Id, "foreign");
        if (change is "operation" or "version" or "entry" or "generation" or "addition")
        {
            var id = operation.Candidate;
            if (change == "entry") id = id with { EntryId = Guid.NewGuid() };
            if (change == "generation") id = id with { GenerationId = Guid.NewGuid() };
            if (change == "addition") id = id with { AdditionId = Guid.NewGuid() };
            operation = new(handle.Id, operation.Version + (change == "version" ? 1 : 0), id, default, default);
        }
        using var supplied = operation;
        if (change == "finished") Assert.True(operation.TryComplete());
        if (change == "callerCancelled") f.Caller.Cancel();
        if (change == "sessionCancelled") Assert.True(f.Store.Cancel(f.Handle, f.Input.Baseline));
        await f.ReadOnlyAsync(async () =>
        {
            var delivery = new TimelineFactGuidedCurrentSourceDelivery(f.Input, store, handle);
            var before = JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline));
            await using var db = f.Open();
            var error = await Record.ExceptionAsync(() => delivery.PrepareReturnAsync(db,
                change == "scope" ? f.Scope with { EntryId = Guid.NewGuid() } : f.Scope,
                change == "actor" ? Guid.NewGuid() : f.Actor.Id, true, operation));
            Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException, error?.ToString() ?? "Foreign authority accepted");
            Assert.Empty(delivery.PreparedReturns);
            Assert.Equal(before, JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline)));
        });
    }

    /// <summary>Rejects persisted drift without substituting new evidence for the original capture.</summary>
    [Theory]
    [InlineData("source")]
    [InlineData("generation")]
    [InlineData("history")]
    [InlineData("permission")]
    [InlineData("writePermission")]
    [InlineData("revision")]
    [InlineData("answer")]
    public async Task Persisted_drift_rejects_original_evidence_without_replacing_it(string change)
    {
        using var f = await Fixture.CreateAsync();
        var original = JsonSerializer.Serialize(f.Input.Original);
        await f.ChangeAsync(change);
        await f.ReadOnlyAsync(async () =>
        {
            var delivery = new TimelineFactGuidedCurrentSourceDelivery(f.Input, f.Store, f.Handle);
            var error = await Record.ExceptionAsync(() => f.PrepareAsync(delivery));
            Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException, error?.ToString() ?? "Drift accepted");
            Assert.Empty(delivery.PreparedReturns);
            Assert.Equal(original, JsonSerializer.Serialize(f.Input.Original));
            Assert.True(f.Operation.IsLive);
        });
    }

    /// <summary>Rejects a dirty scoped context without saving it or recording a successful return.</summary>
    [Fact]
    public async Task Dirty_scoped_context_is_rejected_without_persisting_or_recording()
    {
        using var f = await Fixture.CreateAsync();
        await using var db = f.Open();
        (await db.TimelineEntries.SingleAsync(x => x.Id == f.Entry.Id)).Title = "Unpersisted replacement";
        await f.ReadOnlyAsync(async () =>
        {
            var delivery = new TimelineFactGuidedCurrentSourceDelivery(f.Input, f.Store, f.Handle);
            await Assert.ThrowsAsync<InvalidOperationException>(() => delivery.PrepareReturnAsync(db, f.Scope, f.Actor.Id, false, f.Operation));
            Assert.Empty(delivery.PreparedReturns);
        });
    }

    /// <summary>Checks an inclusive serialized byte boundary and atomic failure for overflow or invalid limits.</summary>
    [Fact]
    public async Task Exact_serialized_boundary_fits_overflow_and_invalid_options_are_atomic()
    {
        using var f = await Fixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            var probe = new TimelineFactGuidedCurrentSourceDelivery(f.Input, f.Store, f.Handle);
            var size = (await f.PrepareAsync(probe)).SerializedBytes;
            var exact = new TimelineFactGuidedCurrentSourceDelivery(f.Input, f.Store, f.Handle, new() { MaximumToolReplyBytes = size });
            Assert.Equal(size, (await f.PrepareAsync(exact)).SerializedBytes);
            var overflow = new TimelineFactGuidedCurrentSourceDelivery(f.Input, f.Store, f.Handle, new() { MaximumToolReplyBytes = size - 1 });
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.PrepareAsync(overflow));
            Assert.Empty(overflow.PreparedReturns);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.PrepareAsync(exact, cancelled.Token));
            Assert.Single(exact.PreparedReturns);
            Assert.Throws<ArgumentOutOfRangeException>(() => new TimelineFactGuidedCurrentSourceDelivery(f.Input, f.Store, f.Handle,
                new() { MaximumToolReplyBytes = 128 * 1024 + 1 }));
        });
    }

    /// <summary>Injects cancellation or operation changes at revalidation and checks that success is not recorded.</summary>
    [Theory]
    [InlineData("request")]
    [InlineData("caller")]
    [InlineData("finished")]
    [InlineData("replaced")]
    [InlineData("session")]
    public async Task Cancellation_or_operation_change_during_revalidation_cannot_record_success(string change)
    {
        using var f = await Fixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            var delivery = new TimelineFactGuidedCurrentSourceDelivery(f.Input, f.Store, f.Handle);
            await f.PrepareAsync(delivery);
            using var request = new CancellationTokenSource();
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.OnMaterialized = () =>
            {
                entered.TrySetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            };
            var pending = Task.Run(() => f.PrepareAsync(delivery, request.Token));
            TimelineFactGuidedOperation? replacement = null;
            Exception? error = null;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                if (change == "request") request.Cancel();
                if (change == "caller") f.Caller.Cancel();
                if (change is "finished" or "replaced") Assert.True(f.Operation.TryComplete());
                if (change == "replaced") replacement = Assert.IsType<TimelineFactGuidedOperation>(
                    f.Store.ReserveOperation(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate));
                if (change == "session") Assert.True(f.Store.Cancel(f.Handle, f.Input.Baseline));
            }
            finally
            {
                f.OnMaterialized = null;
                release.Set();
                error = await Record.ExceptionAsync(async () => await pending);
                replacement?.Dispose();
            }
            Assert.True(error is OperationCanceledException or TimelineFactConflictException, error?.ToString() ?? "Changed operation accepted");
            Assert.Single(delivery.PreparedReturns);
        });
    }

    /// <summary>Seeds a current source with both persisted and session-local answers so their evidence scopes can be distinguished.</summary>
    private sealed class Fixture : IDisposable
    {
        private readonly string database = Guid.NewGuid().ToString();
        private readonly InMemoryDatabaseRoot root = new();
        private readonly WriteGuard guard = new();

        /// <summary>Owns the project and the captured current source.</summary>
        public User Actor { get; } = new() { Email = "owner@example.test", DisplayName = "Owner", PasswordHash = "synthetic" };
        /// <summary>Provides the project authorization boundary.</summary>
        public Project Project { get; } = new() { Code = "P", Name = "Project" };
        /// <summary>Contains the historical and current entries used by the fixture.</summary>
        public Timeline Timeline { get; } = new() { Code = "T", Name = "Timeline" };
        /// <summary>Provides the current source literals, including whitespace and a surrogate pair.</summary>
        public TimelineEntry Entry { get; } = new() { EntryNumber = 2, Title = " Original title ", Content = "😀 Alice owns delivery.\nBob owns testing. " };
        /// <summary>Owns the registered review and session-local decisions and answers.</summary>
        public TimelineFactGuidedSessionStore Store { get; } = new(8, TimeSpan.FromHours(1));
        /// <summary>Controls the caller lifetime of the active guided operation.</summary>
        public CancellationTokenSource Caller { get; } = new();
        /// <summary>Retains the original captured review input.</summary>
        public TimelineFactGuidedReviewInput Input { get; private set; } = null!;
        /// <summary>Identifies the original store registration.</summary>
        public TimelineFactGuidedSessionHandle Handle { get; private set; } = null!;
        /// <summary>Holds the live lease for the candidate being tested.</summary>
        public TimelineFactGuidedOperation Operation { get; private set; } = null!;
        /// <summary>Identifies the fixture's current entry and its containing scope.</summary>
        public TimelineFactScope Scope => new(Project.Id, Timeline.Id, Entry.Id);
        // EF treats materialization interceptors as singleton services. Share the interceptor,
        // but isolate each async test's one-shot barrier instead of creating service providers.
        private static readonly MaterializationHook hook = new();

        /// <summary>Installs a one-shot action at the next materialization in the current async flow.</summary>
        public Action? OnMaterialized { set => hook.Once.Value = value; }

        /// <summary>Opens a fresh read context with write and materialization probes.</summary>
        public ProjectTimelineDbContext Open() => new(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(database, root).AddInterceptors(guard, hook).Options);

        /// <summary>Opens the underlying store without domain persistence guards for deliberate drift.</summary>
        private DbContext Raw()
        {
            using var db = Open();
            return new(new DbContextOptionsBuilder().UseInMemoryDatabase(database, root).UseModel(db.Model).AddInterceptors(guard).Options);
        }

        /// <summary>Creates history, completes an answered extraction, and reserves work on a candidate of the requested source kind.</summary>
        public static async Task<Fixture> CreateAsync(string? kind = null)
        {
            var f = new Fixture();
            f.Project.OwnerId = f.Actor.Id;
            f.Timeline.ProjectId = f.Project.Id;
            f.Entry.TimelineId = f.Timeline.Id;
            f.Entry.AuthorId = f.Actor.Id;
            var past = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 1, Title = "History", Content = "Past delivery." };
            await using var db = f.Open();
            db.AddRange(f.Actor, f.Project, f.Timeline, f.Entry, past);
            await db.SaveChangesAsync();
            var service = new TimelineFactService(db);
            var scope = f.Scope with { EntryId = past.Id };
            var proposal = await service.PrepareAsync(scope, f.Actor.Id, false, 0,
                new([new("Past delivery.", "delivery", "Work", "Past delivery.")], [], []));
            await service.AcceptAsync(scope, proposal.Id, f.Actor.Id, false);
            var worker = new TimelineFactProcessing(f.Open, new Provider());
            var first = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
            Assert.Equal("AwaitingClarification", await worker.ProcessAsync(first, "synthetic"));
            // Persist the extraction answer before capture; the later guided answer has a different provenance.
            await using var answering = f.Open();
            var question = await answering.TimelineEntryClarifications.SingleAsync();
            await new TimelineEntryClarificationService(answering).AnswerAsync(f.Scope, first, question.Id, f.Actor.Id, false, "  😀 Carol owns release. ");
            var generation = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false, true, first);
            Assert.Equal("Completed", await worker.ProcessAsync(generation, "synthetic"));
            await using var capture = f.Open();
            f.Input = await TimelineFactGuidedReviewInput.CaptureAsync(capture, f.Scope, f.Actor.Id, false);
            f.Handle = f.Store.Register(f.Input.Baseline);
            long version = 0;
            foreach (var id in f.Input.Baseline.CandidateIds)
            {
                f.Operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, version, id, f.Caller.Token)!;
                if (kind is null || f.Input.Select(id).Candidate.SourceKind == kind) break;
                Assert.True(f.Store.PublishTrustedOutcome(f.Handle, f.Input.Baseline, f.Operation.Version, id, f.Operation, TimelineFactGuidedTrustedOutcome.Resolved));
                f.Operation.Dispose();
                version = f.Store.GetProgress(f.Handle, f.Input.Baseline)!.Version;
            }
            // Add a later session answer so delivery can prove it did not substitute new text for the original.
            if (kind is not null)
            {
                var id = f.Operation.Candidate;
                Assert.True(f.Store.PublishTrustedQuestions(f.Handle, f.Input.Baseline, f.Operation.Version, id, f.Operation, ["Current owner?"]));
                f.Operation.Dispose();
                var view = f.Store.GetQuestions(f.Handle, f.Input.Baseline)!;
                var questionId = Assert.Single(view.UnansweredRound!.Questions).Id;
                Assert.True(f.Store.SubmitAnswers(f.Handle, f.Input.Baseline, view.Version, id, [new(questionId, "GUIDED replacement must not leak")]));
                f.Operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, view.Version + 1, id, f.Caller.Token)!;
            }
            return f;
        }

        /// <summary>Prepares a current source return in a fresh scoped context.</summary>
        public async Task<TimelineFactGuidedCurrentSourceReturn> PrepareAsync(TimelineFactGuidedCurrentSourceDelivery delivery,
            CancellationToken ct = default)
        {
            await using var db = Open();
            return await delivery.PrepareReturnAsync(db, Scope, Actor.Id, false, Operation, ct);
        }

        /// <summary>Introduces one kind of persisted drift after capture.</summary>
        public async Task ChangeAsync(string change)
        {
            await using var db = Raw();
            switch (change)
            {
                case "source": (await db.Set<TimelineEntry>().SingleAsync(x => x.Id == Entry.Id)).Content += " changed"; break;
                case "generation": (await db.Set<TimelineFactJob>().SingleAsync(x => x.Id == Input.Baseline.Identity.GenerationId)).ExtractionResultHash = "changed"; break;
                case "history": (await db.Set<TimelineFact>().SingleAsync(x => x.Id == Assert.Single(Input.Original.Facts).Id)).SourceQuote += " changed"; break;
                case "permission": (await db.Set<User>().SingleAsync()).IsActive = false; break;
                case "writePermission": (await db.Set<Project>().SingleAsync()).OwnerId = Guid.NewGuid(); break;
                case "revision": (await db.Set<Timeline>().SingleAsync()).FactRevision++; break;
                case "answer": (await db.Set<TimelineEntryClarification>().SingleAsync()).Answer = "Changed answer"; break;
                default: throw new ArgumentOutOfRangeException(nameof(change));
            }
            await db.SaveChangesAsync();
        }

        /// <summary>Serializes the scalar state of all store rows in a stable order.</summary>
        private string Image()
        {
            using var db = Raw();
            var set = typeof(DbContext).GetMethods().Single(x => x.Name == "Set" && x.IsGenericMethod && x.GetParameters().Length == 0);
            return JsonSerializer.Serialize(db.Model.GetEntityTypes().OrderBy(x => x.Name).Select(type => new
            {
                type.Name,
                Rows = ((IEnumerable)set.MakeGenericMethod(type.ClrType).Invoke(db, null)!).Cast<object>()
                    .Select(row => JsonSerializer.Serialize(type.GetProperties().OrderBy(p => p.Name)
                        .Select(p => new { p.Name, Value = db.Entry(row).Property(p.Name).CurrentValue }))).Order().ToArray()
            }));
        }

        /// <summary>Verifies that delivery neither attempts a save nor changes the stored rows.</summary>
        public async Task ReadOnlyAsync(Func<Task> action)
        {
            var before = Image();
            guard.Armed = true;
            try { await action(); }
            finally
            {
                guard.Armed = false;
                Assert.Equal(0, guard.Attempts);
                Assert.Equal(before, Image());
            }
        }

        /// <summary>Releases the operation, session store, and caller token source.</summary>
        public void Dispose()
        {
            Operation.Dispose();
            Store.Dispose();
            Caller.Dispose();
        }
    }

    /// <summary>Injects a race during entity materialization without changing the returned entity.</summary>
    private sealed class MaterializationHook : IMaterializationInterceptor
    {
        /// <summary>Stores the one-shot callback per async flow.</summary>
        public AsyncLocal<Action?> Once { get; } = new();

        /// <summary>Clears and invokes the callback before returning the original materialized entity.</summary>
        public object InitializedInstance(MaterializationInterceptionData materializationData, object entity)
        {
            var callback = Once.Value;
            Once.Value = null;
            callback?.Invoke();
            return entity;
        }
    }

    /// <summary>Rejects saves when source delivery is under test.</summary>
    private sealed class WriteGuard : SaveChangesInterceptor
    {
        /// <summary>Enables the guard for the duration of a delivery assertion.</summary>
        public bool Armed { get; set; }

        /// <summary>Counts save attempts while the guard is active.</summary>
        public int Attempts { get; private set; }

        /// <summary>Records and rejects a save while delivery is running.</summary>
        private void Check()
        {
            if (!Armed) return;
            Attempts++;
            throw new InvalidOperationException("Source delivery attempted a write.");
        }

        /// <summary>Applies the guard to synchronous saves.</summary>
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Check();
            return result;
        }

        /// <summary>Applies the guard to asynchronous saves.</summary>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Check();
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Produces one entry-based candidate and one answer-based candidate after clarification.</summary>
    private sealed class Provider : ITimelineFactProvider
    {
        /// <summary>Identifies the offline generation fixture.</summary>
        public string ExtractionModel => "offline";

        /// <summary>Disallows the untyped legacy extraction route.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Disallows embedding in the source delivery fixture.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Requests clarification until an answer exists, then returns explicitly attributed entry and answer spans.</summary>
        public Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            var spans = TimelineFactSourceEvidence.Create(source);
            var answer = spans.FirstOrDefault(x => x.SourceKind == "Clarification");
            if (answer is null) return Task.FromResult(new TimelineFactExtractionOutcome([], [new("owner", "Who owns release?")], []));
            var body = spans.Single(x => x.Source == "Content");
            return Task.FromResult(new TimelineFactExtractionOutcome(
                [new("Alice owns delivery.", "owner", "Person", body.Text), new("Carol owns release.", "owner", "Person", answer.Text, answer.SourceKind)], [],
                [new(0, body.Id, [body]), new(1, answer.Id, [answer])]));
        }
    }
}
