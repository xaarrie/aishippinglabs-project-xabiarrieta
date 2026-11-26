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

/// <summary>Tests bounded, read-only historical source delivery and authentication of original literals.</summary>
public sealed class TimelineFactGuidedHistoricalSourceDeliveryTests
{
    /// <summary>Checks attribution and literal passage coverage across imported and review-authored historical answers.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Original_literals_provenance_and_all_passages_define_prepared_scope(bool imported)
    {
        using var f = await Fixture.CreateAsync(imported);
        await f.ReadOnlyAsync(async () =>
        {
            var delivery = f.Delivery();
            var last = await f.PrepareAsync(delivery, 1, 1);
            Assert.Equal("PartialPrepared", last.Payload.Scope);
            var retained = delivery.PreparedReturns;
            var repeated = await f.PrepareAsync(delivery, 1, 1);
            Assert.Equal(last.Payload.Passages, repeated.Payload.Passages);
            Assert.Equal(1, repeated.Payload.PreparedPassages);
            f.DeactivateHistory();
            Assert.DoesNotContain(f.Reference, TimelineFactGuidedContextResolver.Discover(f.State, f.Anchor));
            var all = new Dictionary<string, TimelineFactGuidedHistoricalPassage>();
            for (var start = last.Payload.TotalPassages - 1; start >= 0; start--)
            {
                last = await f.PrepareAsync(delivery, start, 1);
                all[last.Payload.Passages[0].Id] = last.Payload.Passages[0];
                Assert.Equal(start == 0 ? "CompletePrepared" : "PartialPrepared", last.Payload.Scope);
            }
            Assert.Equal(last.Payload.TotalPassages, last.Payload.PreparedPassages);
            Assert.Null(last.Payload.NextUnpreparedPassage);
            Assert.Equal(f.Past.Title, Join("Title"));
            Assert.Equal(f.Past.Content, Join("Content"));
            Assert.Equal(f.HistoricalAnswer, Join("Answer"));
            foreach (var passage in all.Values)
            {
                var original = passage.Field == "Title" ? f.Past.Title : passage.Field == "Content" ? f.Past.Content : f.HistoricalAnswer;
                Assert.Equal(original.Substring(passage.Start, passage.Length), passage.Text);
                Assert.False(char.IsLowSurrogate(passage.Text[0]));
                Assert.False(char.IsHighSurrogate(passage.Text[^1]));
                Assert.Contains($"review:{f.Past.Id:N}:", passage.Id);
                if (passage.Field != "Answer") { Assert.Null(passage.AnswerOrigin); continue; }
                var origin = Assert.IsType<TimelineFactGuidedHistoricalAnswerOrigin>(passage.AnswerOrigin);
                Assert.Equal(imported ? "ImportedExtraction" : "Review", origin.Namespace);
                Assert.Equal(f.HistoricalQuestion, origin.Question);
                Assert.Equal(imported ? null : f.Fact.CreationReviewId, origin.ReviewId);
                Assert.Equal(f.HistoricalQuestions[0].ExtractionAnswerId, origin.ExtractionAnswerId);
                Assert.Equal(f.HistoricalQuestions[0].ExtractionGenerationId, origin.ExtractionGenerationId);
                Assert.Contains(imported ? $":generation:{f.Fact.CreationReviewId:N}:question:0:"
                    : $":review:{f.Fact.CreationReviewId:N}:question:0:", passage.AnswerReference!);
            }
            Assert.Equal(f.Operation.Candidate, last.Payload.RequestingCandidate);
            Assert.Equal(f.Fact.Id, last.Payload.FactId.Value);
            Assert.Equal(f.Past.Id, last.Payload.SourceId);
            Assert.Equal(f.Fact.SourceFingerprint, last.Payload.SourceFingerprint);
            Assert.DoesNotContain("CURRENT answer", JsonSerializer.Serialize(last.Payload));
            Assert.Equal(Math.Max(JsonSerializer.SerializeToUtf8Bytes(last.Payload).Length,
                JsonSerializer.SerializeToUtf8Bytes(last.Payload, JsonSerializerOptions.Web).Length), last.SerializedBytes);
            Assert.Single(retained);
            Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedHistoricalPayload>)retained).Clear());
            Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedHistoricalPassage>)last.Payload.Passages).Clear());
            var independent = f.Delivery();
            Assert.Empty(independent.PreparedReturns);
            var page = await f.PrepareAsync(independent, 0, 1);
            Assert.Equal("PartialPrepared", page.Payload.Scope);
            Assert.Equal(all[page.Payload.Passages[0].Id], page.Payload.Passages[0]);
            Assert.NotSame(all[page.Payload.Passages[0].Id], page.Payload.Passages[0]);
            Assert.All(typeof(TimelineFactGuidedHistoricalSourceDelivery).GetFields(
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance), field =>
                Assert.DoesNotContain(field.FieldType, new[] { typeof(ProjectTimelineDbContext), typeof(TimelineFactSearch), typeof(TimelineFactReviewEvidence) }));
            string Join(string field) => string.Concat(all.Values.Where(x => x.Field == field).OrderBy(x => x.Start).Select(x => x.Text));
        });
    }

    /// <summary>Rejects invalid authority and typed references before materializing persisted evidence.</summary>
    [Theory]
    [InlineData("unknown")]
    [InlineData("foreignHit")]
    [InlineData("fingerprint")]
    [InlineData("virtual")]
    [InlineData("anchor")]
    [InlineData("anchorFacts")]
    [InlineData("baseline")]
    [InlineData("recapture")]
    [InlineData("catalogue")]
    [InlineData("operation")]
    [InlineData("version")]
    [InlineData("candidate")]
    [InlineData("store")]
    [InlineData("handle")]
    [InlineData("actor")]
    [InlineData("scope")]
    public async Task Foreign_authority_and_typed_namespaces_fail_before_any_persisted_read(string change)
    {
        using var f = await Fixture.CreateAsync();
        using var foreignStore = new TimelineFactGuidedSessionStore(1, TimeSpan.FromHours(1));
        var input = f.Input;
        if (change == "recapture")
        {
            await using var capture = f.Open();
            input = await TimelineFactGuidedReviewInput.CaptureAsync(capture, f.Scope, f.Actor.Id, false);
            Assert.True(input.Baseline.Matches(f.Input.Baseline));
        }
        var anchor = change == "baseline" ? new(f.Handle.Id,
            new TimelineFactGuidedBaseline(input.Baseline.Identity, input.Baseline.AdditionIds), input.Original.Facts)
            : change == "anchorFacts" ? new TimelineFactGuidedAnchor(f.Handle.Id, input.Baseline, [f.Fact with { Claim = "forged" }]) : f.Anchor;
        var state = change == "anchor" ? TimelineFactGuidedEffectiveState.Empty(new(f.Handle.Id, input.Baseline, input.Original.Facts)) : f.State;
        var hit = change == "foreignHit" ? f.Fact with { EntryId = Guid.NewGuid() }
            : change == "fingerprint" ? f.Fact with { SourceFingerprint = "foreign" } : f.Fact;
        TimelineFactGuidedReference reference = change == "virtual" ? new TimelineFactGuidedReference.Virtual(new(f.Handle.Id, f.Fact.Id))
            : new TimelineFactGuidedReference.Historical(new(change == "unknown" ? Guid.NewGuid() : f.Fact.Id));
        using var forged = new TimelineFactGuidedOperation(f.Handle.Id, f.Operation.Version + (change == "version" ? 1 : 0),
            change == "candidate" ? f.Operation.Candidate with { AdditionId = Guid.NewGuid() } : f.Operation.Candidate, default, default);
        var operation = change is "operation" or "version" or "candidate" ? forged : f.Operation;
        var catalogue = change == "catalogue" ? new(f.Handle.Id, input.Baseline, operation.Version, operation.Candidate, operation, []) : f.Catalogue;
        await f.ReadOnlyAsync(async () =>
        {
            f.OnMaterialized = _ => throw new InvalidOperationException("Preflight performed a persisted read");
            try
            {
                var delivery = new TimelineFactGuidedHistoricalSourceDelivery(input, change == "store" ? foreignStore : f.Store,
                    change == "handle" ? new(f.Handle.Id, "foreign") : f.Handle, anchor);
                await using var db = f.Open();
                var error = await Record.ExceptionAsync(() => delivery.PrepareReturnAsync(db,
                    change == "scope" ? f.Scope with { EntryId = Guid.NewGuid() } : f.Scope,
                    change == "actor" ? Guid.NewGuid() : f.Actor.Id, true, operation, catalogue, state, reference, hit, 0, 1));
                Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException, error?.ToString());
                Assert.Empty(delivery.PreparedReturns);
            }
            finally { f.OnMaterialized = null; }
        });
    }

    /// <summary>Rejects persisted drift without overwriting an existing preparation.</summary>
    [Theory]
    [InlineData("historicalSource")]
    [InlineData("fact")]
    [InlineData("reviewAnswer")]
    [InlineData("reviewQuestion")]
    [InlineData("missingReview")]
    [InlineData("source")]
    [InlineData("generation")]
    [InlineData("permission")]
    [InlineData("writePermission")]
    [InlineData("revision")]
    [InlineData("importedAnswer")]
    public async Task Original_and_historical_evidence_drift_keeps_prior_preparation_unchanged(string change)
    {
        using var f = await Fixture.CreateAsync(change == "importedAnswer");
        var delivery = f.Delivery();
        await f.ReadOnlyAsync(async () => { await f.PrepareAsync(delivery); });
        await f.ChangeAsync(change);
        await f.ReadOnlyAsync(async () =>
        {
            var before = JsonSerializer.Serialize(delivery.PreparedReturns);
            var error = await Record.ExceptionAsync(() => f.PrepareAsync(delivery));
            Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException, error?.ToString());
            Assert.Equal(before, JsonSerializer.Serialize(delivery.PreparedReturns));
        });
    }

    /// <summary>Checks that every read, catalogue, and serialized byte bound fails without partial effects.</summary>
    [Fact]
    public async Task Read_expansion_document_catalogue_and_both_wire_bounds_fail_atomically()
    {
        using var f = await Fixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            var historicalReads = 0;
            f.OnMaterialized = entity => { if (entity is TimelineEntry e && e.Id == f.Past.Id) historicalReads++; };
            var probe = await f.PrepareAsync(f.Delivery());
            f.OnMaterialized = null;
            Assert.Equal(2, historicalReads);
            var exact = f.Delivery(new() { MaximumToolReplyBytes = probe.SerializedBytes });
            Assert.Equal(probe.SerializedBytes, (await f.PrepareAsync(exact)).SerializedBytes);
            var before = JsonSerializer.Serialize(exact.PreparedReturns);
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.PrepareAsync(exact, 1, 2));
            Assert.Equal(before, JsonSerializer.Serialize(exact.PreparedReturns));
            Assert.Equal(1, (await f.PrepareAsync(exact)).Payload.PreparedPassages);
            before = JsonSerializer.Serialize(exact.PreparedReturns);
            foreach (var options in new TimelineFactReviewOptions[] { new() { MaximumCaptureBytes = 1 }, new() { MaximumHistoricalDocumentBytes = 1 },
                new() { MaximumCatalogueBytes = 1 }, new() { MaximumToolReplyBytes = probe.SerializedBytes - 1 } })
            {
                var bounded = f.Delivery(options);
                await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.PrepareAsync(bounded));
                Assert.Empty(bounded.PreparedReturns);
            }
            var delivery = f.Delivery(new() { MaximumExpansionPassages = 2 });
            foreach (var (start, count) in new[] { (-1, 1), (0, 0), (0, 3), (1000000, 1) })
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.PrepareAsync(delivery, start, count));
            Assert.Empty(delivery.PreparedReturns);
            await using var dirty = f.Open();
            (await dirty.TimelineEntries.SingleAsync(x => x.Id == f.Entry.Id)).Title = "unsaved";
            await Assert.ThrowsAsync<InvalidOperationException>(() => delivery.PrepareReturnAsync(dirty, f.Scope, f.Actor.Id, false,
                f.Operation, f.Catalogue, f.State, f.Reference, f.Fact, 0, 1));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.PrepareAsync(exact, ct: cancelled.Token));
            Assert.Equal(before, JsonSerializer.Serialize(exact.PreparedReturns));
        });
    }

    /// <summary>Injects retirement or drift during reads and checks that no prepared coverage is created or extended.</summary>
    [Theory]
    [InlineData("request")]
    [InlineData("caller")]
    [InlineData("session")]
    [InlineData("finished")]
    [InlineData("replacement")]
    [InlineData("historicalSource")]
    public async Task Inflight_invalidation_cannot_record_or_extend_prepared_scope(string change)
    {
        using var f = await Fixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            var delivery = f.Delivery();
            await f.PrepareAsync(delivery);
            var before = JsonSerializer.Serialize(delivery.PreparedReturns);
            using var request = new CancellationTokenSource();
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var historyReads = 0;
            f.OnMaterialized = entity =>
            {
                if (change == "historicalSource")
                {
                    // Change only the second materialized historical image, not persisted rows.
                    if (entity is TimelineEntry e && e.Id == f.Past.Id && ++historyReads == 2) e.Content += " stale image";
                    return;
                }
                entered.TrySetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            };
            var pending = Task.Run(() => f.PrepareAsync(delivery, 1, 1, request.Token));
            TimelineFactGuidedOperation? replacement = null;
            Exception? error;
            string? accountingAfterInvalidation = null;
            try
            {
                if (change != "historicalSource")
                {
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    if (change == "request") request.Cancel();
                    if (change == "caller") f.Caller.Cancel();
                    if (change == "session") Assert.True(f.Store.Cancel(f.Handle, f.Input.Baseline));
                    if (change is "finished" or "replacement") Assert.True(f.Operation.TryComplete());
                    if (change == "replacement") replacement = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate);
                }
            }
            finally
            {
                accountingAfterInvalidation = JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline));
                release.Set();
                error = await Record.ExceptionAsync(async () => await pending);
                f.OnMaterialized = null;
                try { Assert.Equal(accountingAfterInvalidation, JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline))); }
                finally { replacement?.Dispose(); }
            }
            Assert.True(error is OperationCanceledException or TimelineFactConflictException, error?.ToString() ?? "Invalidation accepted");
            Assert.Equal(before, JsonSerializer.Serialize(delivery.PreparedReturns));
        }, accountingMayChange: change is "session" or "finished" or "replacement" or "caller");
    }

    /// <summary>Checks that attributable direct history can return its original title and body without a proposal.</summary>
    [Fact]
    public async Task Legacy_completed_direct_history_without_a_proposal_prepares_original_title_and_body()
    {
        using var f = await Fixture.CreateAsync(directHistory: true);
        await f.ReadOnlyAsync(async () =>
        {
            await using var db = f.Open();
            Assert.False(await db.TimelineFactProposals.AnyAsync(x => x.EntryId == f.Past.Id));
            Assert.True(await db.TimelineFactProposals.AnyAsync(x => x.Id == f.Input.Baseline.Identity.GenerationId
                && x.EntryId == f.Entry.Id && x.Status == "Generated"));
            Assert.NotNull(f.Fact.ExtractionJobId);
            Assert.Null(f.Fact.CreationReviewId);
            Assert.Contains(f.Fact, f.Anchor.OriginalFacts);
            var delivery = f.Delivery();
            var result = await f.PrepareAsync(delivery, count: 16);
            Assert.Equal("CompletePrepared", result.Payload.Scope);
            Assert.Equal(result.Payload.TotalPassages, result.Payload.PreparedPassages);
            Assert.Equal(f.Past.Title, Join("Title"));
            Assert.Equal(f.Past.Content, Join("Content"));
            Assert.All(result.Payload.Passages, passage =>
            {
                Assert.Contains(passage.Field, new[] { "Title", "Content" });
                Assert.Null(passage.AnswerOrigin);
                Assert.Null(passage.AnswerReference);
            });
            Assert.Single(delivery.PreparedReturns);
            string Join(string field) => string.Concat(result.Payload.Passages.Where(x => x.Field == field)
                .OrderBy(x => x.Start).Select(x => x.Text));
        });
    }

    /// <summary>Rejects claimed answers and malformed generated provenance on the legacy direct route.</summary>
    [Theory]
    [InlineData("factAnswers")]
    [InlineData("sourceKind")]
    [InlineData("jobInput")]
    [InlineData("jobSupport")]
    [InlineData("jobFingerprint")]
    [InlineData("jobFeedback")]
    [InlineData("generatedEvidence")]
    [InlineData("generatedSource")]
    [InlineData("generatedStatus")]
    public async Task Direct_history_does_not_launder_declared_answers_or_malformed_generated_evidence(string evidence)
    {
        using var f = await Fixture.CreateAsync(directHistory: true, directEvidence: evidence);
        await f.ReadOnlyAsync(async () =>
        {
            await using var db = f.Open();
            Assert.Equal(evidence.StartsWith("generated", StringComparison.Ordinal),
                await db.TimelineFactProposals.AnyAsync(x => x.EntryId == f.Past.Id));
            var delivery = f.Delivery();
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.PrepareAsync(delivery, count: 16));
            Assert.Empty(delivery.PreparedReturns);
        });
    }

    /// <summary>Sets up current review work alongside accepted review, imported answer, or direct extraction history.</summary>
    private sealed class Fixture : IDisposable
    {
        private readonly string database = Guid.NewGuid().ToString();
        private readonly InMemoryDatabaseRoot root = new();
        private readonly WriteGuard guard = new();
        private static readonly MaterializationHook hook = new();

        /// <summary>Owns the project and both fixture entries.</summary>
        public User Actor { get; } = new() { Email = "owner@example.test", DisplayName = "Owner", PasswordHash = "synthetic" };
        /// <summary>Defines the owning project checked at each delivery boundary.</summary>
        public Project Project { get; } = new() { Code = "P", Name = "Project" };
        /// <summary>Contains the historical entry and the current review source.</summary>
        public Timeline Timeline { get; } = new() { Code = "T", Name = "Timeline" };
        /// <summary>Provides the current source, whose answer must not be delivered as historical evidence.</summary>
        public TimelineEntry Entry { get; } = new() { EntryNumber = 2, Title = "Current", Content = "Current work." };
        /// <summary>Provides long historical literals with multibyte and surrogate-pair boundaries.</summary>
        public TimelineEntry Past { get; } = new() { EntryNumber = 1, Title = " Historical title ", Content = new string('x', 255) + "😀 historical body " + new string('界', 600) };
        /// <summary>Supplies the same historical question text across provenance variants.</summary>
        public string HistoricalQuestion => "Who owned historical delivery?";
        /// <summary>Supplies a multibyte answer long enough to span multiple passages.</summary>
        public string HistoricalAnswer => new string('a', 255) + "😀 historical answer " + new string('界', 400);
        /// <summary>Owns the registration and live operation used for delivery.</summary>
        public TimelineFactGuidedSessionStore Store { get; } = new(8, TimeSpan.FromHours(1));
        /// <summary>Controls the original caller's cancellation lifetime.</summary>
        public CancellationTokenSource Caller { get; } = new();
        /// <summary>Retains the original capture of current and historical metadata.</summary>
        public TimelineFactGuidedReviewInput Input { get; private set; } = null!;
        /// <summary>Holds the capability of the original registration.</summary>
        public TimelineFactGuidedSessionHandle Handle { get; private set; } = null!;
        /// <summary>Holds the live lease admitting historical reads for the current candidate.</summary>
        public TimelineFactGuidedOperation Operation { get; private set; } = null!;
        /// <summary>Holds the actual answer catalogue tied to the live operation.</summary>
        public TimelineFactGuidedAnswerCatalogue Catalogue { get; private set; } = null!;
        /// <summary>Defines the original session and historical membership.</summary>
        public TimelineFactGuidedAnchor Anchor { get; private set; } = null!;
        /// <summary>Provides the prospective state used to distinguish active and retained history.</summary>
        public TimelineFactGuidedEffectiveState State { get; private set; } = null!;
        /// <summary>Exposes the original captured historical fact.</summary>
        public TimelineFactSearchHit Fact => Assert.Single(Input.Original.Facts);
        /// <summary>Holds the historical question and answer records expected for this provenance variant.</summary>
        public TimelineFactQuestion[] HistoricalQuestions { get; private set; } = [];
        /// <summary>Names the captured fact in the historical reference namespace.</summary>
        public TimelineFactGuidedReference Reference => new TimelineFactGuidedReference.Historical(new(Fact.Id));
        /// <summary>Identifies the project, timeline, and current entry under review.</summary>
        public TimelineFactScope Scope => new(Project.Id, Timeline.Id, Entry.Id);
        /// <summary>Installs a per-flow callback that can select the entity at which to inject drift.</summary>
        public Action<object>? OnMaterialized { set => hook.Callback.Value = value; }

        /// <summary>Opens a fresh context with read and write instrumentation attached.</summary>
        public ProjectTimelineDbContext Open() => new(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(database, root).AddInterceptors(guard, hook).Options);

        /// <summary>Uses the same model without domain guards for historical or drift setup.</summary>
        private DbContext Raw()
        {
            using var db = Open();
            return new(new DbContextOptionsBuilder().UseInMemoryDatabase(database, root).UseModel(db.Model).AddInterceptors(guard).Options);
        }

        /// <summary>Creates a delivery helper tied to the exact original capture and anchor.</summary>
        public TimelineFactGuidedHistoricalSourceDelivery Delivery(TimelineFactReviewOptions? options = null) => new(Input, Store, Handle, Anchor, options);

        /// <summary>Requests a page of historical passages within a fresh read context.</summary>
        public async Task<TimelineFactGuidedHistoricalReturn> PrepareAsync(TimelineFactGuidedHistoricalSourceDelivery delivery,
            int start = 0, int count = 1, CancellationToken ct = default)
        {
            await using var db = Open();
            return await delivery.PrepareReturnAsync(db, Scope, Actor.Id, false, Operation, Catalogue, State, Reference, Fact, start, count, ct);
        }

        /// <summary>Seeds the chosen historical provenance and reserves a genuine operation on the current entry.</summary>
        public static async Task<Fixture> CreateAsync(bool imported = false, bool directHistory = false, string? directEvidence = null)
        {
            var f = new Fixture();
            f.Project.OwnerId = f.Actor.Id;
            f.Timeline.ProjectId = f.Project.Id;
            f.Entry.TimelineId = f.Past.TimelineId = f.Timeline.Id;
            f.Entry.AuthorId = f.Past.AuthorId = f.Actor.Id;
            await using var db = f.Open();
            db.AddRange(f.Actor, f.Project, f.Timeline, f.Entry, f.Past);
            await db.SaveChangesAsync();
            var pastScope = f.Scope with { EntryId = f.Past.Id };
            f.HistoricalQuestions = [new(f.HistoricalQuestion, f.HistoricalAnswer)];
            if (imported)
            {
                await f.GenerateAsync(pastScope, f.HistoricalAnswer);
                await using var capturePast = f.Open();
                var input = await TimelineFactGuidedReviewInput.CaptureAsync(capturePast, pastScope, f.Actor.Id, false);
                f.HistoricalQuestions = input.Original.Questions.ToArray();
            }
            if (directHistory)
            {
                f.HistoricalQuestions = [];
                await f.SeedDirectHistoryAsync(directEvidence);
            }
            else
            {
                await using var accepting = f.Open();
                var revision = await accepting.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
                if (imported)
                {
                    var draft = await accepting.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Past.Id && x.Status == "Draft");
                    await accepting.StageFactReconciliationAsync(draft.Id, f.Actor.Id, false, draft.Version, revision,
                        draft.SourceFingerprint, ReconciliationVerdict.Accepted());
                    await accepting.SaveChangesAsync();
                }
                else
                {
                    var service = new TimelineFactService(accepting);
                    var proposal = await service.PrepareAsync(pastScope, f.Actor.Id, false, revision,
                        new([new("Historical work", "work", "Work", f.Past.Content[..100])], [], f.HistoricalQuestions));
                    await service.AcceptAsync(pastScope, proposal.Id, f.Actor.Id, false);
                }
            }
            // Give the current source a distinct answer so accidental cross-source delivery is visible.
            await f.GenerateAsync(f.Scope, "CURRENT answer must not leak");
            await using var capture = f.Open();
            f.Input = await TimelineFactGuidedReviewInput.CaptureAsync(capture, f.Scope, f.Actor.Id, false);
            f.Handle = f.Store.Register(f.Input.Baseline);
            f.Operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, 0, f.Input.Baseline.CandidateIds[0], f.Caller.Token)!;
            f.Catalogue = f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate, f.Operation)!;
            Assert.NotNull(f.Catalogue);
            f.Anchor = new(f.Handle.Id, f.Input.Baseline, f.Input.Original.Facts);
            f.State = TimelineFactGuidedEffectiveState.Empty(f.Anchor);
            return f;
        }

        /// <summary>Seeds legacy completed direct history, optionally including inconsistent provenance for a rejection case.</summary>
        private async Task SeedDirectHistoryAsync(string? evidence)
        {
            var generated = evidence?.StartsWith("generated", StringComparison.Ordinal) == true;
            if (generated) await GenerateAsync(Scope with { EntryId = Past.Id }, HistoricalAnswer);
            // Supported pre-cleanup direct rows, not a new production extraction write path.
            await using var raw = Raw();
            var job = generated ? await raw.Set<TimelineFactJob>().SingleAsync(x => x.EntryId == Past.Id && x.State == "Completed")
                : TimelineFactProcessing.NewExtractionJob(Past);
            var addition = generated ? await raw.Set<TimelineFactAddition>().SingleAsync(x => x.ProposalId == job.Id) : null;
            var fact = new TimelineFact { EntryId = Past.Id, ExtractionJobId = job.Id,
                Claim = addition?.Claim ?? "Historical work", EntityKey = "work", EntityType = "Work",
                SourceQuote = addition?.SourceQuote ?? Past.Content[..100], SourceFingerprint = job.SourceFingerprint, Status = "Accepted" };
            switch (evidence)
            {
                case "factAnswers": fact.ClarificationEvidence = JsonSerializer.Serialize(new[] {
                    new TimelineFactQuestion(HistoricalQuestion, HistoricalAnswer, job.Id, Guid.NewGuid()) }); break;
                case "sourceKind": fact.SourceKind = "Clarification"; break;
                case "jobInput": case "generatedEvidence": job.ExtractionInputJson = "{}"; break;
                case "jobSupport": job.ExtractionSupportJson = "[]"; break;
                case "jobFingerprint": job.EffectiveInputFingerprint = "unverifiable"; break;
                case "jobFeedback": job.ExtractionFeedbackJson = "{}"; break;
                case "generatedSource": (await raw.Set<TimelineFactProposal>().SingleAsync(x => x.Id == job.Id)).SourceFingerprint = "changed"; break;
                case "generatedStatus": (await raw.Set<TimelineFactProposal>().SingleAsync(x => x.Id == job.Id)).Status = "Superseded"; break;
            }
            fact.CandidateKey = TimelineFactEvidence.CandidateKey(fact);
            job.State = "Completed";
            job.ExtractionResultHash = TimelineFactEvidence.ResultHash([fact]);
            if (!generated) raw.Add(job);
            raw.AddRange(fact, new TimelineFactJob { EntryId = Past.Id, FactId = fact.Id, Kind = "Embedding",
                WorkKey = $"embedding:{fact.Id:N}", SourceFingerprint = job.SourceFingerprint });
            await raw.SaveChangesAsync();
        }

        /// <summary>Removes the historical fact from the prospective active view without deleting original proof.</summary>
        public void DeactivateHistory()
        {
            var response = TimelineFactGuidedEffectiveStateTests.Response(State, true);
            State = TimelineFactGuidedEffectiveStateTests.Install(State, response, true);
            Assert.Empty(State.ActiveHistory);
        }

        /// <summary>Completes an extraction after persisting the supplied actual answer.</summary>
        private async Task GenerateAsync(TimelineFactScope scope, string answer)
        {
            var worker = new TimelineFactProcessing(Open, new Provider(HistoricalQuestion));
            var first = await worker.RequestGenerationAsync(scope, Actor.Id, false);
            Assert.Equal("AwaitingClarification", await worker.ProcessAsync(first, "synthetic"));
            await using var db = Open();
            var question = await db.TimelineEntryClarifications.SingleAsync(x => x.GenerationId == first);
            await new TimelineEntryClarificationService(db).AnswerAsync(scope, first, question.Id, Actor.Id, false, answer);
            var generation = await worker.RequestGenerationAsync(scope, Actor.Id, false, true, first);
            Assert.Equal("Completed", await worker.ProcessAsync(generation, "synthetic"));
        }

        /// <summary>Introduces one persisted source, evidence, generation, or permission mismatch.</summary>
        public async Task ChangeAsync(string change)
        {
            await using var db = Raw();
            switch (change)
            {
                case "historicalSource": (await db.Set<TimelineEntry>().SingleAsync(x => x.Id == Past.Id)).Content += "changed"; break;
                case "fact": (await db.Set<TimelineFact>().SingleAsync(x => x.Id == Fact.Id)).Claim += "changed"; break;
                case "reviewAnswer": (await db.Set<TimelineFactProposal>().SingleAsync(x => x.Id == Fact.CreationReviewId)).ClarificationEvidence = "[]"; break;
                case "reviewQuestion": (await db.Set<TimelineFactProposal>().SingleAsync(x => x.Id == Fact.CreationReviewId)).QuestionsJson = "[]"; break;
                case "missingReview": (await db.Set<TimelineFactProposal>().SingleAsync(x => x.Id == Fact.CreationReviewId)).Status = "Superseded"; break;
                case "source": (await db.Set<TimelineEntry>().SingleAsync(x => x.Id == Entry.Id)).Title += "changed"; break;
                case "generation": (await db.Set<TimelineFactJob>().SingleAsync(x => x.Id == Input.Baseline.Identity.GenerationId)).ExtractionResultHash = "changed"; break;
                case "permission": (await db.Set<User>().SingleAsync()).IsActive = false; break;
                case "writePermission": (await db.Set<Project>().SingleAsync()).OwnerId = Guid.NewGuid(); break;
                case "revision": (await db.Set<Timeline>().SingleAsync()).FactRevision++; break;
                case "importedAnswer": (await db.Set<TimelineEntryClarification>().SingleAsync(x => x.Id == HistoricalQuestions[0].ExtractionAnswerId)).Answer = "changed"; break;
                default: throw new ArgumentOutOfRangeException(nameof(change));
            }
            await db.SaveChangesAsync();
        }

        /// <summary>Serializes all stored scalar rows in stable order to check for unintended writes.</summary>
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

        /// <summary>Checks no write attempts or durable changes and optionally checks session accounting.</summary>
        public async Task ReadOnlyAsync(Func<Task> action, bool accountingMayChange = false)
        {
            var before = Image();
            var accounting = JsonSerializer.Serialize(Store.GetProgress(Handle, Input.Baseline));
            guard.Armed = true;
            try { await action(); }
            finally
            {
                guard.Armed = false;
                Assert.Equal(0, guard.Attempts);
                Assert.Equal(before, Image());
                if (!accountingMayChange) Assert.Equal(accounting, JsonSerializer.Serialize(Store.GetProgress(Handle, Input.Baseline)));
            }
        }

        /// <summary>Releases the operation before disposing the store and caller lifetime.</summary>
        public void Dispose()
        {
            Operation.Dispose();
            Store.Dispose();
            Caller.Dispose();
        }
    }

    /// <summary>Notifies the current test when an entity is materialized.</summary>
    private sealed class MaterializationHook : IMaterializationInterceptor
    {
        /// <summary>Isolates the callback in the current async flow.</summary>
        public AsyncLocal<Action<object>?> Callback { get; } = new();

        /// <summary>Invokes the callback and returns the unchanged entity.</summary>
        public object InitializedInstance(MaterializationInterceptionData data, object entity)
        {
            Callback.Value?.Invoke(entity);
            return entity;
        }
    }

    /// <summary>Guards against unexpected writes during historical delivery.</summary>
    private sealed class WriteGuard : SaveChangesInterceptor
    {
        /// <summary>Enables the guard around the read under test.</summary>
        public bool Armed { get; set; }

        /// <summary>Counts save attempts while the guard is armed.</summary>
        public int Attempts { get; private set; }

        /// <summary>Records and rejects a write when read-only checks are active.</summary>
        private void Check()
        {
            if (Armed)
            {
                Attempts++;
                throw new InvalidOperationException("Historical preparation attempted a write");
            }
        }

        /// <summary>Applies the guard to synchronous saves.</summary>
        public override InterceptionResult<int> SavingChanges(DbContextEventData data, InterceptionResult<int> result)
        {
            Check();
            return result;
        }

        /// <summary>Applies the guard to asynchronous saves.</summary>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data, InterceptionResult<int> result, CancellationToken ct = default)
        {
            Check();
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Provides deterministic question and candidate outcomes with no external model.</summary>
    /// <param name="question">The question to return before an actual answer is recorded.</param>
    private sealed class Provider(string question) : ITimelineFactProvider
    {
        /// <summary>Identifies the fixture provider in generated evidence.</summary>
        public string ExtractionModel => "offline";

        /// <summary>Disallows legacy extraction so the test always exercises the explicit support contract.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Disallows embedding during historical fixture generation.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Asks for clarification first, then grounds the generated fact in the literal body span.</summary>
        public Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            var spans = TimelineFactSourceEvidence.Create(source);
            if (!spans.Any(x => x.SourceKind == "Clarification")) return Task.FromResult(new TimelineFactExtractionOutcome([], [new("owner", question)], []));
            var body = spans.First(x => x.Source == "Content");
            return Task.FromResult(new TimelineFactExtractionOutcome([new("Work", "work", "Work", body.Text)], [], [new(0, body.Id, [body])]));
        }
    }
}
