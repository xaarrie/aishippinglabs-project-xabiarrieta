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

/// <summary>Tests read-only capture and revalidation of the durable inputs to a guided fact review.</summary>
public sealed class TimelineFactGuidedReviewInputTests
{
    /// <summary>Checks exact identity, nullable legacy metadata, and defensive ownership of candidate order.</summary>
    [Theory]
    [InlineData("legacy")]
    [InlineData("input")]
    [InlineData("answers")]
    public async Task Capture_preserves_full_identity_nullable_metadata_and_owned_order(string mode)
    {
        var f = await Fixture.CreateAsync(mode);
        var input = await f.CaptureAsync();
        await f.ReadOnlyAsync(async () =>
        {
            await using var db = f.Open();
            var source = await db.TimelineEntries.SingleAsync(x => x.Id == f.Entry.Id);
            var job = await db.TimelineFactJobs.SingleAsync(x => x.Id == f.Generation);
            var proposal = await db.TimelineFactProposals.SingleAsync(x => x.Id == f.Generation);
            var ids = await db.TimelineFactAdditions.Where(x => x.ProposalId == f.Generation).OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync();
            Assert.Equal(new TimelineFactGuidedIdentity(f.Actor.Id, f.Scope, await db.Timelines.Select(x => x.FactRevision).SingleAsync(),
                TimelineFactEvidence.Fingerprint(source), source.Status, source.CreatedAtUtc, source.AuthorId, source.EntryNumber,
                job.Id, proposal.ExpectedRevision, job.ExtractionRevision!.Value, job.ExtractionResultHash!,
                job.EffectiveInputFingerprint, job.ExtractionInputJson, job.ExtractionSupportJson, input.Original.Coverage), input.Baseline.Identity);
            Assert.NotEqual(f.Actor.Id, source.AuthorId);
            Assert.Equal(ids, input.Baseline.AdditionIds);
            Assert.Equal(ids.Select(id => new TimelineFactGuidedCandidateId(source.Id, job.Id, id)), input.Baseline.CandidateIds);
            Assert.Equal(mode == "legacy", input.Baseline.Identity.InputJson is null);
            Assert.Equal(mode == "legacy", input.Baseline.Identity.EffectiveInputFingerprint is null);
            Assert.Equal(mode == "legacy", input.Baseline.Identity.SupportJson is null);
            Assert.Null(input.Original.PreviousProposal);
            Assert.Empty(input.Original.Answers);
            Assert.Single(input.Original.Facts);
            Assert.Equal(new TimelineFactCoverage(2, 1, "Completed"), input.Original.Coverage);
            var original = JsonSerializer.Serialize(input.Original);
            source.Content = "Unpersisted replacement";
            Assert.Equal(original, JsonSerializer.Serialize(input.Original));
            Assert.Throws<NotSupportedException>(() => ((IList<Guid>)input.Baseline.AdditionIds).Clear());
            Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedCandidateId>)input.Baseline.CandidateIds).Clear());
            Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactReviewCandidate>)input.Original.Generation!.Candidates).Clear());
            Assert.Throws<ArgumentException>(() => new TimelineFactGuidedBaseline(input.Baseline.Identity, [ids[0], ids[0]]));
            var selected = input.Baseline.CandidateIds.Select(input.Select).ToArray();
            Assert.NotEqual(selected[0].Candidate.Claim, selected[1].Candidate.Claim);
            Assert.Equal(selected[0].Candidate.EntityKey, selected[1].Candidate.EntityKey);
            var passages = selected[0].Passages.ToList();
            var copy = new TimelineFactGuidedReviewSelection(selected[0].Id, selected[0].Candidate, passages);
            passages.Clear();
            Assert.NotEmpty(copy.Passages);
            Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactReviewPassage>)selected[0].Passages).Clear());
            await using var fresh = f.Open();
            await input.RevalidateAsync(fresh, f.Scope, f.Actor.Id, false);
        });
    }

    /// <summary>Requires the exact entry, generation, and addition identities when selecting a candidate.</summary>
    [Theory]
    [InlineData("entry")]
    [InlineData("generation")]
    [InlineData("unknown")]
    [InlineData("missing")]
    public async Task Selection_requires_the_exact_durable_triple(string change)
    {
        var f = await Fixture.CreateAsync();
        var input = await f.CaptureAsync();
        var id = input.Baseline.CandidateIds[0];
        id = change switch
        {
            "entry" => id with { EntryId = Guid.NewGuid() },
            "generation" => id with { GenerationId = Guid.NewGuid() },
            "unknown" => id with { AdditionId = Guid.NewGuid() },
            _ => id with { AdditionId = Guid.Empty }
        };
        await f.ReadOnlyAsync(() =>
        {
            Assert.Throws<TimelineFactConflictException>(() => input.Select(id));
            return Task.CompletedTask;
        });
    }

    /// <summary>Checks that imported actual answers are grounded in their original persisted provenance.</summary>
    [Fact]
    public async Task Literal_catalogue_preserves_real_imported_answer_provenance_not_virtual_lineage()
    {
        var f = await Fixture.CreateAsync("answers");
        var input = await f.CaptureAsync();
        await f.ReadOnlyAsync(async () =>
        {
            await using var db = f.Open();
            var answer = await db.TimelineEntryClarifications.SingleAsync();
            var question = Assert.Single(input.Original.Questions);
            Assert.Equal(answer.Id, question.ExtractionAnswerId);
            Assert.Equal(f.Generation, question.ExtractionGenerationId);
            Assert.NotEqual(f.Generation, answer.GenerationId);
            var imported = Assert.Single(JsonSerializer.Deserialize<TimelineExtractionSnapshot>(input.Baseline.Identity.InputJson!)!.Input.Answers);
            Assert.Equal(answer.GenerationId, imported.GenerationId);
            Assert.Equal(answer.Id, imported.Id);
            var selected = input.Baseline.CandidateIds.Select(input.Select).Single(x => x.Candidate.SourceKind == "Clarification");
            var passage = Assert.Single(selected.Passages, x => x.Field == "Answer");
            Assert.Equal(answer.Answer, passage.Text);
            Assert.Contains($"generation:{f.Generation:N}:answer:{answer.Id:N}", passage.AnswerReference!);
            Assert.Equal(0, passage.Start);
            Assert.Equal(answer.Answer!.Length, passage.Length);
            Assert.Contains(selected.Passages, x => x.Field == "Title" && x.Text == f.Entry.Title && x.AnswerReference is null);
            var entry = input.Baseline.CandidateIds.Select(input.Select).Single(x => x.Candidate.SourceKind == "Entry");
            Assert.Equal(f.Entry.Content, Assert.Single(entry.Passages, x => x.Field == "Content").Text);
            Assert.DoesNotContain(entry.Passages, x => x.Field == "Answer");
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => TimelineFactReviewSnapshot.CaptureAsync(db,
                new(db, f.Scope, f.Actor.Id, false), answers: [new(0, "Cannot append by recapture")]));
        });
    }

    /// <summary>Refuses to select legacy candidate text that lacks an exact literal source binding.</summary>
    [Fact]
    public async Task Legacy_candidate_without_a_literal_binding_cannot_be_selected()
    {
        var f = await Fixture.CreateAsync("legacy");
        await f.ChangeAsync("literal");
        var input = await f.CaptureAsync();
        await f.ReadOnlyAsync(() =>
        {
            Assert.Throws<TimelineFactConflictException>(() => input.Select(input.Baseline.CandidateIds[0]));
            return Task.CompletedTask;
        });
    }

    /// <summary>Checks that capture requires a complete, valid durable generation.</summary>
    [Theory]
    [InlineData("absent")]
    [InlineData("empty")]
    [InlineData("incomplete")]
    [InlineData("foreignGeneration")]
    [InlineData("foreignAddition")]
    [InlineData("duplicate")]
    [InlineData("result")]
    public async Task Capture_rejects_missing_or_invalid_durable_generation(string change)
    {
        var f = await Fixture.CreateAsync();
        await f.ChangeAsync(change);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.CaptureAsync());
    }

    /// <summary>Rejects persisted drift without replacing the original capture or installing authority.</summary>
    [Theory]
    [InlineData("candidateIdentity")]
    [InlineData("resultContent")]
    [InlineData("source")]
    [InlineData("status")]
    [InlineData("author")]
    [InlineData("created")]
    [InlineData("revision")]
    [InlineData("permission")]
    [InlineData("writePermission")]
    [InlineData("answerPermission")]
    [InlineData("coverage")]
    [InlineData("history")]
    [InlineData("historyLineage")]
    [InlineData("input")]
    [InlineData("support")]
    [InlineData("answer")]
    [InlineData("absent")]
    public async Task Revalidation_rejects_drift_without_installing_new_authority(string change)
    {
        var f = await Fixture.CreateAsync("answers");
        var input = await f.CaptureAsync();
        var original = JsonSerializer.Serialize(input.Original);
        await f.ChangeAsync(change); // Explicit stale-scenario setup, before arming the read-only guard.
        await f.ReadOnlyAsync(async () =>
        {
            await using var db = f.Open();
            var error = await Record.ExceptionAsync(() => input.RevalidateAsync(db, f.Scope, f.Actor.Id, false));
            Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException, error?.ToString() ?? "Drift accepted");
            Assert.Equal(original, JsonSerializer.Serialize(input.Original));
        });
    }

    /// <summary>Checks current permission and original owner scope separately, including administrator calls.</summary>
    [Fact]
    public async Task Current_authorization_and_original_owner_scope_are_required_even_for_an_administrator()
    {
        var f = await Fixture.CreateAsync();
        var input = await f.CaptureAsync();
        await f.ReadOnlyAsync(async () =>
        {
            await using var db = f.Open();
            await input.RevalidateAsync(db, f.Scope, f.Actor.Id, false);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => input.RevalidateAsync(db, f.Scope, f.Author.Id, true));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => input.RevalidateAsync(db, f.Scope with { EntryId = Guid.NewGuid() }, f.Actor.Id, true));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => TimelineFactGuidedReviewInput.CaptureAsync(db, f.Scope, Guid.NewGuid(), false));
        });
    }

    /// <summary>Separates the project owner from the entry author and seeds durable history and generation variants.</summary>
    private sealed class Fixture
    {
        private readonly string database = Guid.NewGuid().ToString();
        private readonly InMemoryDatabaseRoot root = new();
        private readonly WriteGuard guard = new();

        /// <summary>Owns the fixture project and captures review input.</summary>
        public User Actor { get; } = new() { Email = "owner@example.test", DisplayName = "Owner", PasswordHash = "synthetic" };
        /// <summary>Authors the entries and supplies the imported answer when requested.</summary>
        public User Author { get; } = new() { Email = "author@example.test", DisplayName = "Author", PasswordHash = "synthetic" };
        /// <summary>Defines the authorization scope containing both entries.</summary>
        public Project Project { get; } = new() { Code = "P", Name = "Project" };
        /// <summary>Contains the accepted historical entry and the current source.</summary>
        public Timeline Timeline { get; } = new() { Code = "T", Name = "Timeline" };
        /// <summary>Provides the current title and content for literal evidence capture.</summary>
        public TimelineEntry Entry { get; } = new() { EntryNumber = 2, Title = " Original title ", Content = "Alice owns delivery.\nBob owns testing. " };
        /// <summary>Identifies the completed generation selected for capture.</summary>
        public Guid Generation { get; private set; }
        /// <summary>Identifies the accepted fact retained in the original review context.</summary>
        public Guid HistoricalFactId { get; private set; }
        /// <summary>Names the current entry in its exact project and timeline.</summary>
        public TimelineFactScope Scope => new(Project.Id, Timeline.Id, Entry.Id);
        /// <summary>Opens the guarded context with the test's write interceptor attached.</summary>
        public ProjectTimelineDbContext Open() => new(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(database, root).AddInterceptors(guard).Options);
        /// <summary>Uses the same model without domain guards to set up deliberate persistence drift.</summary>
        private DbContext Raw()
        {
            using var db = Open();
            return new(new DbContextOptionsBuilder().UseInMemoryDatabase(database, root).UseModel(db.Model).AddInterceptors(guard).Options);
        }

        /// <summary>Persists history and creates current, clarified, or legacy generation evidence for capture.</summary>
        public static async Task<Fixture> CreateAsync(string mode = "input")
        {
            var f = new Fixture();
            f.Project.OwnerId = f.Actor.Id;
            f.Timeline.ProjectId = f.Project.Id;
            f.Entry.TimelineId = f.Timeline.Id;
            f.Entry.AuthorId = f.Author.Id;
            var past = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Author.Id, EntryNumber = 1, Title = "History", Content = "Past delivery." };
            await using var db = f.Open();
            db.AddRange(f.Actor, f.Author, f.Project, f.Timeline, f.Entry, past,
                new ProjectParticipant { ProjectId = f.Project.Id, UserId = f.Author.Id, ProjectRoleName = "Contributor" });
            await db.SaveChangesAsync();
            var service = new TimelineFactService(db);
            var scope = new TimelineFactScope(f.Project.Id, f.Timeline.Id, past.Id);
            var proposal = await service.PrepareAsync(scope, f.Actor.Id, false, 0,
                new([new("Past delivery.", "delivery", "Work", "Past delivery.")], [], []));
            await service.AcceptAsync(scope, proposal.Id, f.Actor.Id, false);
            f.HistoricalFactId = await db.TimelineFacts.Where(x => x.CreationReviewId == proposal.Id && x.EntryId == past.Id && x.Status == "Accepted").Select(x => x.Id).SingleAsync();
            var worker = new TimelineFactProcessing(f.Open, new Provider(mode == "answers"));
            f.Generation = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
            var state = await worker.ProcessAsync(f.Generation, "synthetic");
            // Record the answer as the entry author, rather than the project owner who captures the review.
            if (mode == "answers")
            {
                Assert.Equal("AwaitingClarification", state);
                await using var answering = f.Open();
                var question = await answering.TimelineEntryClarifications.SingleAsync();
                await new TimelineEntryClarificationService(answering).AnswerAsync(f.Scope, f.Generation, question.Id, f.Author.Id, false, "Carol owns release.");
                f.Generation = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false, true, f.Generation);
                state = await worker.ProcessAsync(f.Generation, "synthetic");
            }
            Assert.Equal("Completed", state);
            if (mode == "legacy") await f.ChangeAsync("legacy");
            return f;
        }

        /// <summary>Captures review input through a fresh context while asserting that the operation is read-only.</summary>
        public async Task<TimelineFactGuidedReviewInput> CaptureAsync()
        {
            TimelineFactGuidedReviewInput input = null!;
            await ReadOnlyAsync(async () =>
            {
                await using var db = Open();
                input = await TimelineFactGuidedReviewInput.CaptureAsync(db, Scope, Actor.Id, false);
            });
            return input;
        }

        /// <summary>Applies one deliberate upstream change after the original was captured.</summary>
        public async Task ChangeAsync(string change)
        {
            await using var db = Raw();
            var job = await db.Set<TimelineFactJob>().SingleAsync(x => x.Id == Generation);
            var proposal = await db.Set<TimelineFactProposal>().SingleAsync(x => x.Id == Generation);
            var entry = await db.Set<TimelineEntry>().SingleAsync(x => x.Id == Entry.Id);
            var additions = await db.Set<TimelineFactAddition>().Where(x => x.ProposalId == Generation).OrderBy(x => x.Id).ToArrayAsync();
            var addition = additions[0];
            switch (change)
            {
                case "legacy": job.ExtractionInputJson = null; job.EffectiveInputFingerprint = null; job.ExtractionSupportJson = null; break;
                case "absent": proposal.Status = "Superseded"; job.State = "Superseded"; break;
                case "empty": foreach (var row in additions) row.ProposalId = Guid.NewGuid(); job.ExtractionResultHash = TimelineFactEvidence.ResultHash([]); break;
                case "incomplete": job.State = "Failed"; break;
                case "foreignGeneration": job.EntryId = Guid.NewGuid(); break;
                case "foreignAddition": addition.ProposalId = Guid.NewGuid(); break;
                case "duplicate": db.Add(new TimelineFactAddition { ProposalId = Generation, Claim = addition.Claim, EntityKey = addition.EntityKey,
                    EntityType = addition.EntityType, SourceQuote = addition.SourceQuote }); break;
                case "candidateIdentity": addition.ProposalId = Guid.NewGuid(); db.Add(new TimelineFactAddition { ProposalId = Generation, Claim = addition.Claim,
                    EntityKey = addition.EntityKey, EntityType = addition.EntityType, SourceQuote = addition.SourceQuote, SourceKind = addition.SourceKind }); break;
                case "literal": addition.SourceQuote = "Not in the original source";
                    job.ExtractionResultHash = TimelineFactEvidence.ResultHash(additions.Select(TimelineFactEvidence.CandidateEvidence)); break;
                case "resultContent": addition.Claim += " Changed"; job.ExtractionResultHash = TimelineFactEvidence.ResultHash(additions.Select(TimelineFactEvidence.CandidateEvidence)); break;
                case "result": job.ExtractionResultHash = "changed"; break;
                case "source": entry.Content += " changed"; break;
                case "status": entry.Status = "Published"; break;
                case "author": entry.AuthorId = Actor.Id; break;
                case "created": entry.CreatedAtUtc = entry.CreatedAtUtc.AddSeconds(1); break;
                case "revision": (await db.Set<Timeline>().SingleAsync()).FactRevision++; break;
                case "permission": (await db.Set<User>().SingleAsync(x => x.Id == Actor.Id)).IsActive = false; break;
                case "writePermission": (await db.Set<Project>().SingleAsync()).OwnerId = Author.Id;
                    db.Add(new ProjectParticipant { ProjectId = Project.Id, UserId = Actor.Id, ProjectRoleName = "Reader" }); break;
                case "answerPermission": (await db.Set<ProjectParticipant>().SingleAsync()).ProjectRoleName = "Reader"; break;
                case "coverage": db.Add(new TimelineEntry { TimelineId = Timeline.Id, AuthorId = Author.Id, EntryNumber = 0, Title = "Earlier", Content = "New coverage" }); break;
                case "history": (await db.Set<TimelineFact>().SingleAsync(x => x.Id == HistoricalFactId)).SourceQuote += " changed"; break;
                case "historyLineage": (await db.Set<TimelineFact>().SingleAsync(x => x.Id == HistoricalFactId)).AdditionId = Guid.NewGuid(); break;
                case "input": job.ExtractionInputJson += " "; break;
                case "support": job.ExtractionSupportJson += " "; break;
                case "answer": (await db.Set<TimelineEntryClarification>().SingleAsync()).Answer = "Changed answer"; break;
                default: throw new ArgumentOutOfRangeException(nameof(change));
            }
            await db.SaveChangesAsync();
        }

        /// <summary>Serializes all persisted scalar rows in stable order, including revision and audit metadata.</summary>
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

        /// <summary>Rejects any save attempt and compares all stored data before and after the action.</summary>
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
    }

    /// <summary>Detects and rejects writes during guided input reads.</summary>
    private sealed class WriteGuard : SaveChangesInterceptor
    {
        /// <summary>Enables the write guard only around the read being tested.</summary>
        public bool Armed { get; set; }

        /// <summary>Counts writes attempted while the guard is armed.</summary>
        public int Attempts { get; private set; }

        /// <summary>Records and rejects a write if the guard is active.</summary>
        private void Check()
        {
            if (!Armed) return;
            Attempts++;
            throw new InvalidOperationException("Adapter attempted a write.");
        }

        /// <summary>Applies the write guard to synchronous saves.</summary>
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Check();
            return result;
        }

        /// <summary>Applies the write guard to asynchronous saves.</summary>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Check();
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Produces literal-backed candidates for capture with optional imported clarification.</summary>
    /// <param name="ask">Whether to request a question before issuing the candidates.</param>
    private sealed class Provider(bool ask) : ITimelineFactProvider
    {
        /// <summary>Identifies the offline extractor in the generation record.</summary>
        public string ExtractionModel => "offline";

        /// <summary>Disallows the legacy extraction route so support is always supplied through the typed outcome.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Disallows embeddings in the input capture fixture.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Returns a question or two supported candidates using entry and optional answer spans.</summary>
        public Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            var spans = TimelineFactSourceEvidence.Create(source);
            var answer = spans.FirstOrDefault(x => x.SourceKind == "Clarification");
            if (ask && answer is null) return Task.FromResult(new TimelineFactExtractionOutcome([], [new("owner", "Who owns release?")], []));
            var body = spans.Single(x => x.Source == "Content");
            var second = answer ?? body;
            return Task.FromResult(new TimelineFactExtractionOutcome(
                [new("Alice owns delivery.", "owner", "Person", body.Text), new("Carol owns release.", "owner", "Person", second.Text, second.SourceKind)], [],
                [new(0, body.Id, [body]), new(1, second.Id, [second])]));
        }
    }
}
