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

/// <summary>Tests exact guided answer selection and read-only delivery under a live original binding.</summary>
public sealed class TimelineFactGuidedAnswerDeliveryTests
{
    /// <summary>Supplies the literal answer used to verify spans and ordering.</summary>
    private const string AnswerText = "  echo 😀 echo\r\ne\u0301  ";

    /// <summary>Rejects a fresh but equal capture in place of the original input object.</summary>
    [Fact]
    public async Task Equal_recapture_cannot_replace_the_retained_original_input()
    {
        using var f = await Fixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            await using var db = f.Open();
            var recapture = await TimelineFactGuidedReviewInput.CaptureAsync(db, f.Scope, f.Actor.Id, false);
            Assert.True(f.Input.Baseline.Matches(recapture.Baseline));
            var delivery = new TimelineFactGuidedAnswerDelivery(recapture, f.Store, f.Handle);
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.PrepareAsync(delivery));
            Assert.Empty(delivery.PreparedReturns);
        });
    }

    /// <summary>Preserves selection order and original ownership in detached conversation records.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Explicit_selections_preserve_original_owner_and_order_in_detached_conversation_records(bool prior)
    {
        using var f = await Fixture.CreateAsync(prior);
        await f.ReadOnlyAsync(async () =>
        {
            var delivery = new TimelineFactGuidedAnswerDelivery(f.Input, f.Store, f.Handle);
            var selections = new List<TimelineFactGuidedAnswerOrigin> { f.Span(), f.Span(10), f.Span() };
            f.OnRead = selections.Clear;
            var result = await f.PrepareAsync(delivery, selections);
            Assert.Empty(selections);
            var payload = result.Payload;
            Assert.Equal("SelectedGUIDEDAnswerPassages", payload.Kind);
            Assert.Equal(f.Operation.Candidate, payload.RequestingCandidate);
            Assert.Equal(new[] { 2, 10, 2 }, payload.Passages.Select(x => x.Start));
            foreach (var passage in payload.Passages)
            {
                Assert.Equal(f.Catalogue.Entries[0].Reference, passage.Reference);
                Assert.NotSame(f.Catalogue.Entries[0].Reference, passage.Reference);
                Assert.Equal(" Original question? ", passage.Question);
                Assert.Equal("echo", passage.Text);
                Assert.Equal(4, passage.Length);
                Assert.Equal(prior, passage.Reference.Candidate != payload.RequestingCandidate);
            }
            var json = JsonSerializer.SerializeToElement(payload);
            Assert.Equal(new[] { "Kind", "Passages", "RequestingCandidate", "ReturnId" }, json.EnumerateObject().Select(x => x.Name).Order());
            Assert.Equal(new[] { "Length", "Question", "Reference", "Start", "Text" },
                json.GetProperty("Passages")[0].EnumerateObject().Select(x => x.Name).Order());
            Assert.DoesNotContain("DO NOT DUMP", json.ToString());
            Assert.DoesNotContain(AnswerText, json.ToString());
            Assert.Equal(Math.Max(JsonSerializer.SerializeToUtf8Bytes(payload).Length,
                JsonSerializer.SerializeToUtf8Bytes(payload, JsonSerializerOptions.Web).Length), result.SerializedBytes);
            Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedAnswerPassage>)payload.Passages).Clear());
            var snapshot = delivery.PreparedReturns;
            Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedAnswerPayload>)snapshot).Clear());
            var fresh = new TimelineFactGuidedAnswerDelivery(f.Input, f.Store, f.Handle);
            Assert.Empty(fresh.PreparedReturns);
            var full = await f.PrepareAsync(fresh, [f.Span(0, AnswerText.Length, AnswerText)]);
            Assert.Equal(AnswerText, Assert.Single(full.Payload.Passages).Text);
            await f.PrepareAsync(delivery, [f.Span(7, 2, "😀"), f.Span(16, 2, "e\u0301")]);
            Assert.Single(snapshot);
            Assert.Single(fresh.PreparedReturns);
            Assert.Equal(2, delivery.PreparedReturns.Count);
            Assert.NotEqual(payload.ReturnId, full.Payload.ReturnId);
            Assert.True(f.Operation.IsLive);
            Assert.Same(f.Catalogue, f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate, f.Operation));
        });
    }

    /// <summary>Rejects the entire selection for any invalid reference or span rather than guessing or rewriting text.</summary>
    [Fact]
    public async Task Every_bad_reference_or_span_invalidates_the_entire_reply_without_normalizing_or_guessing()
    {
        using var f = await Fixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            var delivery = new TimelineFactGuidedAnswerDelivery(f.Input, f.Store, f.Handle);
            await f.PrepareAsync(delivery);
            var r = f.Span().Reference;
            var references = new[] { r with { Namespace = "current" }, r with { Namespace = "review" }, r with { Namespace = "guided" },
                r with { OwnerId = Guid.NewGuid() }, r with { SessionId = Guid.NewGuid() }, r with { Candidate = f.Input.Baseline.CandidateIds[1] },
                r with { Candidate = r.Candidate with { EntryId = Guid.NewGuid() } }, r with { Candidate = r.Candidate with { GenerationId = Guid.NewGuid() } },
                r with { Round = r.Round + 1 }, r with { QuestionId = f.Catalogue.Entries[1].Reference.QuestionId },
                r with { AnswerId = f.Catalogue.Entries[1].Reference.AnswerId }, f.Catalogue.Entries[1].Reference, null! };
            var invalid = references.Select(reference => f.Span() with { Reference = reference }).Concat(new[]
            {
                f.Span(-1), f.Span(int.MaxValue), f.Span(2, int.MaxValue), f.Span(2, 0, ""), f.Span(2, -1, ""),
                f.Span(3), f.Span(2, 4, "Echo"), f.Span(2, 4, null!), f.Span(16, 1, "é"), f.Span(14, 2, "\n\n"),
                f.Span(7, 1, "\ud83d"), f.Span(8, 1, "\ude00"), f.Span(6, 2, " \ud83d"), f.Span(AnswerText.Length), null!
            });
            foreach (var bad in invalid)
            {
                await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.PrepareAsync(delivery, [f.Span(), bad]));
                Assert.Single(delivery.PreparedReturns);
            }
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.PrepareAsync(delivery, []));
            Assert.Single(delivery.PreparedReturns);
        });
    }

    /// <summary>Checks the exact relationship between caller, retained input, issued catalogue, and live operation.</summary>
    [Theory]
    [InlineData("catalogueCopy")]
    [InlineData("foreignCatalogue")]
    [InlineData("baselineCopy")]
    [InlineData("store")]
    [InlineData("handle")]
    [InlineData("capability")]
    [InlineData("operation")]
    [InlineData("version")]
    [InlineData("candidate")]
    [InlineData("actor")]
    [InlineData("scope")]
    [InlineData("finished")]
    [InlineData("caller")]
    [InlineData("session")]
    public async Task Exact_catalogue_operation_input_and_current_caller_are_required(string change)
    {
        using var f = await Fixture.CreateAsync();
        using var other = new TimelineFactGuidedSessionStore(8, TimeSpan.FromHours(1));
        var store = change == "store" ? other : f.Store;
        var handle = change == "handle" ? store.Register(f.Input.Baseline) : f.Handle;
        if (change == "capability") handle = new(handle.Id, "foreign");
        var op = f.Operation;
        var catalogue = f.Catalogue;
        if (change == "catalogueCopy") catalogue = new(catalogue.SessionId, catalogue.Baseline, catalogue.Version,
            catalogue.RequestingCandidate, op, catalogue.Entries);
        if (change is "foreignCatalogue" or "baselineCopy")
        {
            var baseline = change == "baselineCopy" ? new(f.Input.Baseline.Identity, f.Input.Baseline.AdditionIds) : f.Input.Baseline;
            var foreign = other.Register(baseline);
            var lease = other.ReserveOperation(foreign, baseline, 0, op.Candidate)!;
            catalogue = other.IssueAnswerCatalogue(foreign, baseline, lease.Version, lease.Candidate, lease)!;
            if (change == "baselineCopy") { store = other; handle = foreign; op = lease; }
        }
        if (change is "operation" or "version" or "candidate") op = new(handle.Id,
            op.Version + (change == "version" ? 1 : 0), change == "candidate" ? f.Input.Baseline.CandidateIds[1] : op.Candidate, default, default);
        using var supplied = op;
        if (change == "finished") Assert.True(op.TryComplete());
        if (change == "caller") f.Caller.Cancel();
        if (change == "session") Assert.True(f.Store.Cancel(f.Handle, f.Input.Baseline));
        await f.ReadOnlyAsync(async () =>
        {
            var delivery = new TimelineFactGuidedAnswerDelivery(f.Input, store, handle);
            await using var db = f.Open();
            var error = await Record.ExceptionAsync(() => delivery.PrepareReturnAsync(db,
                change == "scope" ? f.Scope with { EntryId = Guid.NewGuid() } : f.Scope,
                change == "actor" ? Guid.NewGuid() : f.Actor.Id, true, op, catalogue, [f.Span()]));
            Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException, error?.ToString() ?? "Foreign authority accepted");
            Assert.Empty(delivery.PreparedReturns);
        });
    }

    /// <summary>Checks that current permission and original evidence are both revalidated before returning answers.</summary>
    [Theory]
    [InlineData("source")]
    [InlineData("generation")]
    [InlineData("history")]
    [InlineData("permission")]
    [InlineData("writePermission")]
    [InlineData("revision")]
    public async Task Retained_original_evidence_and_current_permissions_are_revalidated(string change)
    {
        using var f = await Fixture.CreateAsync();
        var original = JsonSerializer.Serialize(f.Input.Original);
        await f.ChangeAsync(change);
        await f.ReadOnlyAsync(async () =>
        {
            var delivery = new TimelineFactGuidedAnswerDelivery(f.Input, f.Store, f.Handle);
            var error = await Record.ExceptionAsync(() => f.PrepareAsync(delivery));
            Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException, error?.ToString() ?? "Drift accepted");
            Assert.Empty(delivery.PreparedReturns);
            Assert.Equal(original, JsonSerializer.Serialize(f.Input.Original));
        });
    }

    /// <summary>Changes the binding in flight and checks that no new preparation is recorded.</summary>
    [Theory]
    [InlineData("request")]
    [InlineData("caller")]
    [InlineData("finished")]
    [InlineData("replaced")]
    [InlineData("session")]
    public async Task In_flight_invalidation_cannot_append_a_preparation(string change)
    {
        using var f = await Fixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            var delivery = new TimelineFactGuidedAnswerDelivery(f.Input, f.Store, f.Handle);
            await f.PrepareAsync(delivery);
            using var request = new CancellationTokenSource();
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.OnRead = () => { entered.TrySetResult(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); };
            var pending = Task.Run(() => f.PrepareAsync(delivery, ct: request.Token));
            string? expectedProgress = null;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                if (change == "request") request.Cancel();
                if (change == "caller") f.Caller.Cancel();
                if (change is "finished" or "replaced") Assert.True(f.Operation.TryComplete());
                if (change == "replaced") Assert.NotNull(f.Store.ReserveOperation(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate));
                if (change == "session") Assert.True(f.Store.Cancel(f.Handle, f.Input.Baseline));
                expectedProgress = JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline));
            }
            finally
            {
                f.OnRead = null;
                release.Set();
                var error = await Record.ExceptionAsync(async () => await pending);
                Assert.True(error is OperationCanceledException or TimelineFactConflictException, error?.ToString() ?? "Invalidated operation accepted");
            }
            Assert.Single(delivery.PreparedReturns);
            Assert.Equal(expectedProgress, JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline)));
        }, accounting: false); // The test itself deliberately changes the operation; preparation must not advance it.
    }

    /// <summary>Checks exact wire size and atomic failure for overflow, cancellation, and dirty context.</summary>
    [Fact]
    public async Task Complete_wire_byte_boundary_overflow_cancellation_and_dirty_context_are_atomic()
    {
        using var f = await Fixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            var probe = new TimelineFactGuidedAnswerDelivery(f.Input, f.Store, f.Handle);
            var size = (await f.PrepareAsync(probe)).SerializedBytes;
            var exact = new TimelineFactGuidedAnswerDelivery(f.Input, f.Store, f.Handle, new() { MaximumToolReplyBytes = size });
            Assert.Equal(size, (await f.PrepareAsync(exact)).SerializedBytes);
            var overflow = new TimelineFactGuidedAnswerDelivery(f.Input, f.Store, f.Handle, new() { MaximumToolReplyBytes = size - 1 });
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.PrepareAsync(overflow));
            Assert.Empty(overflow.PreparedReturns);
            var large = Enumerable.Repeat(f.Span(0, AnswerText.Length, AnswerText), 1024).ToArray();
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.PrepareAsync(probe, large));
            Assert.Single(probe.PreparedReturns);
            using var request = new CancellationTokenSource();
            request.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.PrepareAsync(exact, ct: request.Token));
            await using var db = f.Open();
            (await db.TimelineEntries.SingleAsync(x => x.Id == f.Entry.Id)).Title = "Unpersisted";
            await Assert.ThrowsAsync<InvalidOperationException>(() => exact.PrepareReturnAsync(db, f.Scope, f.Actor.Id, false, f.Operation, f.Catalogue, [f.Span()]));
            Assert.Single(exact.PreparedReturns);
            Assert.Throws<ArgumentOutOfRangeException>(() => new TimelineFactGuidedAnswerDelivery(f.Input, f.Store, f.Handle, new() { MaximumToolReplyBytes = 128 * 1024 + 1 }));
        });
    }

    /// <summary>Builds a durable review input with session-owned answers that can remain visible after candidate advance.</summary>
    private sealed class Fixture : IDisposable
    {
        private readonly string database = Guid.NewGuid().ToString();
        private readonly InMemoryDatabaseRoot root = new();
        private readonly WriteGuard guard = new();
        private static readonly ReadHook hook = new();

        /// <summary>Owns the review scope and submits the fixture answers.</summary>
        public User Actor { get; } = new() { Email = "owner@example.test", DisplayName = "Owner", PasswordHash = "synthetic" };
        /// <summary>Provides the owner authorization boundary.</summary>
        public Project Project { get; } = new() { Code = "P", Name = "Project" };
        /// <summary>Holds accepted historical evidence and the current review entry.</summary>
        public Timeline Timeline { get; } = new() { Code = "T", Name = "Timeline" };
        /// <summary>Provides the source from which the two fixture candidates are generated.</summary>
        public TimelineEntry Entry { get; } = new() { EntryNumber = 2, Title = "Original", Content = "Alice owns delivery. Bob owns testing." };
        /// <summary>Maintains the registration, round history, and current operation.</summary>
        public TimelineFactGuidedSessionStore Store { get; } = new(8, TimeSpan.FromHours(1));
        /// <summary>Lets tests cancel the caller of an already reserved operation.</summary>
        public CancellationTokenSource Caller { get; } = new();
        /// <summary>Retains the original captured review input for delivery validation.</summary>
        public TimelineFactGuidedReviewInput Input { get; private set; } = null!;
        /// <summary>Holds the capability for the original registration.</summary>
        public TimelineFactGuidedSessionHandle Handle { get; private set; } = null!;
        /// <summary>Holds the live lease for the current candidate.</summary>
        public TimelineFactGuidedOperation Operation { get; private set; } = null!;
        /// <summary>Holds the original catalogue issued for the active lease.</summary>
        public TimelineFactGuidedAnswerCatalogue Catalogue { get; private set; } = null!;
        /// <summary>Identifies the exact project, timeline, and current entry.</summary>
        public TimelineFactScope Scope => new(Project.Id, Timeline.Id, Entry.Id);
        /// <summary>Injects a one-shot action on the next materialization in the current async flow.</summary>
        public Action? OnRead { set => hook.Once.Value = value; }

        /// <summary>Opens a new context with read and write probes attached.</summary>
        public ProjectTimelineDbContext Open() => new(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(database, root).AddInterceptors(guard, hook).Options);

        /// <summary>Opens the same model without domain guards for deliberate fixture edits.</summary>
        private DbContext Raw()
        {
            using var db = Open();
            return new(new DbContextOptionsBuilder().UseInMemoryDatabase(database, root).UseModel(db.Model).AddInterceptors(guard).Options);
        }

        /// <summary>Creates a real answer round and issues a catalogue for the same or a later candidate.</summary>
        public static async Task<Fixture> CreateAsync(bool priorCandidate = false)
        {
            var f = new Fixture();
            f.Project.OwnerId = f.Actor.Id;
            f.Timeline.ProjectId = f.Project.Id;
            f.Entry.TimelineId = f.Timeline.Id;
            f.Entry.AuthorId = f.Actor.Id;
            var past = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 1, Title = "Past", Content = "Past delivery." };
            await using var db = f.Open();
            db.AddRange(f.Actor, f.Project, f.Timeline, f.Entry, past);
            await db.SaveChangesAsync();
            var service = new TimelineFactService(db);
            var scope = f.Scope with { EntryId = past.Id };
            var proposal = await service.PrepareAsync(scope, f.Actor.Id, false, 0,
                new([new("Past delivery.", "delivery", "Work", "Past delivery.")], [], []));
            await service.AcceptAsync(scope, proposal.Id, f.Actor.Id, false);
            var worker = new TimelineFactProcessing(f.Open, new Provider());
            var generation = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
            Assert.Equal("Completed", await worker.ProcessAsync(generation, "synthetic"));
            await using var capture = f.Open();
            f.Input = await TimelineFactGuidedReviewInput.CaptureAsync(capture, f.Scope, f.Actor.Id, false);
            f.Handle = f.Store.Register(f.Input.Baseline);
            var id = f.Input.Baseline.CandidateIds[0];
            using var asking = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, 0, id)!;
            Assert.True(f.Store.PublishTrustedQuestions(f.Handle, f.Input.Baseline, asking.Version, id, asking, [" Original question? ", "Other question?"]));
            var view = f.Store.GetQuestions(f.Handle, f.Input.Baseline)!;
            Assert.True(f.Store.SubmitAnswers(f.Handle, f.Input.Baseline, view.Version, id,
                view.UnansweredRound!.Questions.Select((q, i) => new TimelineFactGuidedAnswerInput(q.Id, i == 0 ? AnswerText : "DO NOT DUMP answer")).ToArray()));
            var version = view.Version + 1;
            // Advance only in this variant to prove the answers still belong to the earlier candidate.
            if (priorCandidate)
            {
                using var resolving = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, version, id)!;
                Assert.True(f.Store.PublishTrustedOutcome(f.Handle, f.Input.Baseline, resolving.Version, id, resolving, TimelineFactGuidedTrustedOutcome.Resolved));
                version = f.Store.GetProgress(f.Handle, f.Input.Baseline)!.Version;
                id = f.Input.Baseline.CandidateIds[1];
            }
            f.Operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, version, id, f.Caller.Token)!;
            f.Catalogue = f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, f.Operation.Version, id, f.Operation)!;
            return f;
        }

        /// <summary>Builds a literal span request for the first issued reference.</summary>
        public TimelineFactGuidedAnswerOrigin Span(int start = 2, int length = 4, string quote = "echo")
            => new(Catalogue.Entries[0].Reference, start, length, quote);

        /// <summary>Prepares the requested selections using the original registration and a fresh context.</summary>
        public async Task<TimelineFactGuidedAnswerReturn> PrepareAsync(TimelineFactGuidedAnswerDelivery delivery,
            IReadOnlyList<TimelineFactGuidedAnswerOrigin>? selections = null, CancellationToken ct = default)
        {
            await using var db = Open();
            return await delivery.PrepareReturnAsync(db, Scope, Actor.Id, false, Operation, Catalogue, selections ?? [Span()], ct);
        }

        /// <summary>Changes one stored binding or permission after the original capture.</summary>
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
            }
            await db.SaveChangesAsync();
        }

        /// <summary>Serializes all stored scalar values in stable order for exact comparisons.</summary>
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

        /// <summary>Asserts no save attempts or durable changes and optionally checks that accounting is unchanged.</summary>
        public async Task ReadOnlyAsync(Func<Task> action, bool accounting = true)
        {
            var before = Image();
            var progress = JsonSerializer.Serialize(Store.GetProgress(Handle, Input.Baseline));
            guard.Armed = true;
            try { await action(); }
            finally
            {
                guard.Armed = false;
                Assert.Equal(0, guard.Attempts);
                Assert.Equal(before, Image());
                if (accounting) Assert.Equal(progress, JsonSerializer.Serialize(Store.GetProgress(Handle, Input.Baseline)));
            }
        }

        /// <summary>Releases the operation, session store, and caller lifetime.</summary>
        public void Dispose()
        {
            Operation.Dispose();
            Store.Dispose();
            Caller.Dispose();
        }
    }

    /// <summary>Runs a controlled race at an EF materialization boundary.</summary>
    private sealed class ReadHook : IMaterializationInterceptor
    {
        /// <summary>Isolates each async flow's barrier while sharing the EF interceptor instance.</summary>
        public AsyncLocal<Action?> Once { get; } = new();

        /// <summary>Invokes and clears the callback without changing the materialized entity.</summary>
        public object InitializedInstance(MaterializationInterceptionData data, object entity)
        {
            var action = Once.Value;
            Once.Value = null;
            action?.Invoke();
            return entity;
        }
    }

    /// <summary>Rejects writes during read-only answer preparation checks.</summary>
    private sealed class WriteGuard : SaveChangesInterceptor
    {
        /// <summary>Enables rejection for the action under test.</summary>
        public bool Armed { get; set; }

        /// <summary>Counts saves attempted while the guard is armed.</summary>
        public int Attempts { get; private set; }

        /// <summary>Records and rejects an attempted write during preparation.</summary>
        private void Check()
        {
            if (!Armed) return;
            Attempts++;
            throw new InvalidOperationException("Answer preparation attempted a write.");
        }

        /// <summary>Checks synchronous saves before they can mutate the store.</summary>
        public override InterceptionResult<int> SavingChanges(DbContextEventData data, InterceptionResult<int> result)
        {
            Check();
            return result;
        }

        /// <summary>Checks asynchronous saves before they can mutate the store.</summary>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Check();
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Creates two deterministic candidates grounded in the source body.</summary>
    private sealed class Provider : ITimelineFactProvider
    {
        /// <summary>Identifies the offline source of the fixture candidates.</summary>
        public string ExtractionModel => "offline";

        /// <summary>Disallows the legacy route that cannot return explicit support.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Disallows embedding during fixture generation.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Returns both candidates with independent support records tied to the same literal span.</summary>
        public Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            var body = TimelineFactSourceEvidence.Create(source).Single(x => x.Source == "Content");
            return Task.FromResult(new TimelineFactExtractionOutcome(
                [new("Alice owns delivery.", "owner", "Person", body.Text), new("Bob owns testing.", "owner", "Person", body.Text)], [],
                [new(0, body.Id, [body]), new(1, body.Id, [body])]));
        }
    }
}
