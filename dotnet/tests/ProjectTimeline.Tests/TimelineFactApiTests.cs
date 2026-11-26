using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises fact generation, planning, acceptance, and safe errors at the application boundary.</summary>
public sealed class TimelineFactApiTests
{
    /// <summary>Supplies one deterministic browser fixture candidate without using an extraction service.</summary>
    /// <param name="candidate">The candidate read from the matching browser scenario.</param>
    private sealed class BrowserCandidates(TimelineFactCandidate candidate) : ITimelineFactProvider
    {
        /// <summary>Identifies the offline browser fixture in the extraction record.</summary>
        public string ExtractionModel => "offline-browser-fixture";

        /// <summary>Returns the candidate exactly as supplied by the fixture.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TimelineFactCandidate>>([candidate]);

        /// <summary>Fails if pending generation tries to create an embedding.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new Exception("Pending generation must not embed.");
    }

    /// <summary>Replays shared browser inputs through generation and legacy review to verify literal evidence and replacement links.</summary>
    [Theory]
    [InlineData("initial")]
    [InlineData("updated")]
    public async Task Browser_fixture_candidates_and_invalidation_replay_real_generation_planner_and_acceptance(string version)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "dotnet", "ProjectTimeline.sln"))) root = root.Parent;
        Assert.NotNull(root);
        // Read the same fixtures as the browser suite to catch drift in candidate shape or attribution.
        using var fixtures = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root.FullName, "dotnet", "src", "ProjectTimeline.UI.WebApi", "ClientApp", "tests", "entryFactsJourney.fixtures.json")));
        var prior = fixtures.RootElement.GetProperty("prior");
        var current = fixtures.RootElement.GetProperty(version);
        var clarification = fixtures.RootElement.GetProperty("clarification");
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var priorCandidate = prior.GetProperty("candidate").Deserialize<TimelineFactCandidate>(jsonOptions)!;
        var candidate = current.GetProperty("candidate").Deserialize<TimelineFactCandidate>(jsonOptions)!;
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        f.Entry.Title = prior.GetProperty("title").GetString()!;
        f.Entry.Content = prior.GetProperty("content").GetString()!;
        await f.Db.SaveChangesAsync();
        var service = new TimelineFactService(f.Db);
        var priorReview = await service.PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision, new([priorCandidate], [], []));
        await service.AcceptAsync(f.Scope, priorReview.Id, f.Actor.Id, false);
        var target = await f.Db.TimelineFacts.SingleAsync();
        Assert.True(target.Valid); Assert.Equal(priorReview.Id, target.CreationReviewId);
        var priorEntryId = f.Entry.Id;
        await f.NewSourceAsync();
        f.Entry.Title = current.GetProperty("title").GetString()!;
        f.Entry.Content = current.GetProperty("content").GetString()!;
        await f.Db.SaveChangesAsync();
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var fake = new FactReviewFakeAgent { Result = new() { Additions = [candidate],
            Questions = [new(clarification.GetProperty("question").GetString()!, null)], Invalidations = [new(target.Id, "Explicit correction", 0)],
            InvalidationAssessments = [TimelineFactContextReconciliationTests.Assessment(target, candidate)] } };
        var api = new TimelineFactApplication(f.Db, () => fake, new(() => new(options), new BrowserCandidates(candidate)));
        var generated = await api.GenerateAsync(f.Entry.Id, f.Actor.Id, false, new());
        Assert.Equal("Pending", generated.LifecycleState); // Rejects the old browser's EntryContent/missing-entity fixtures.
        var persisted = Assert.Single(generated.Proposals.Single(x => x.State == "Generated").Additions);
        Assert.Equal(candidate, persisted);
        var generatedDraft = Assert.Single(generated.PendingFacts!);
        Assert.Equal("Draft", generatedDraft.Status); Assert.Equal(candidate.Claim, generatedDraft.Claim);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => api.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(null, [])));
        // Exercise unchanged legacy review semantics on a genuinely unconverted historical generation.
        await f.NewSourceAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id, candidate);
        await f.Db.Entry(f.Timeline).ReloadAsync();
        var first = await api.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(null, []));
        Assert.False(first.Ready);
        var invalidation = Assert.Single(first.Invalidations);
        Assert.Equal(target.Claim, invalidation.Claim); Assert.Equal(target.SourceQuote, invalidation.SourceQuote);
        Assert.Equal(candidate.Claim, invalidation.InvalidatingClaim);
        Assert.NotNull(invalidation.InvalidatingAdditionId); Assert.Equal(0, invalidation.InvalidatingAdditionIndex);
        fake.Result.Questions = [];
        var ready = await api.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(first.ProposalId,
            [new(0, clarification.GetProperty("answer").GetString()!)]));
        Assert.True(ready.Ready);
        await api.AcceptAsync(f.Entry.Id, ready.ProposalId!.Value, f.Actor.Id, false);
        var replacement = await f.Db.TimelineFacts.SingleAsync(x => x.EntryId == f.Entry.Id);
        await f.Db.Entry(target).ReloadAsync();
        Assert.NotEqual(priorEntryId, replacement.EntryId);
        Assert.False(target.Valid); Assert.Equal(replacement.Id, target.InvalidatedByFactId);
        Assert.Equal(candidate.SourceQuote, replacement.SourceQuote); Assert.Equal("Entry", replacement.SourceKind);
        Assert.Equal(ready.ProposalId, replacement.CreationReviewId);
    }

    /// <summary>Requires native adjudication to store one pending review without activating facts during planning.</summary>
    [Theory]
    [InlineData("resolved")]
    [InlineData("unresolved")]
    [InlineData("mixed")]
    public async Task Native_adjudication_publishes_one_manual_review_and_never_activates_during_planning(string outcome)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        // The original eight-component mixed input is covered by the separate exact budget/no-effects test.
        var targets = outcome == "mixed" ? await TimelineFactMinimalMixedFixture.SeedAsync(f) : await ConflictReviewHttp.SeedAsync(f);
        using var handler = new ConflictReviewHttp(targets);
        if (outcome != "resolved") handler.UnresolvedTargets.Add(targets.Single(x => x.EntityKey == (outcome == "mixed" ? "aa" : "legacy")).Id);
        using var http = new HttpClient(handler);
        var api = new TimelineFactApplication(f.Db, () => handler.Agent(http));
        var factsBefore = JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync());
        var count = await f.Db.TimelineFactProposals.CountAsync();
        var revision = await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync();
        var review = await api.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(null, []));
        Assert.True(handler.InitialCalls > 1);
        Assert.Equal(outcome == "mixed" ? 2 : 1, handler.AdjudicationCalls);
        Assert.Equal(handler.InitialCalls + handler.AdjudicationCalls, handler.Budget!.ProviderCallCount);
        Assert.Equal(count + 1, await f.Db.TimelineFactProposals.CountAsync());
        Assert.Single(await f.Db.TimelineFactProposals.Where(x => x.Status == "Pending").ToArrayAsync());
        Assert.Equal(factsBefore, JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()));
        Assert.Equal("Pending", review.State);
        Assert.Equal(outcome == "resolved", review.Ready);
        Assert.Contains(review.Additions, x => x.EntityKey == "free");
        Assert.Equal(handler.KeptClaims.Order(), review.Additions.Where(x => x.EntityKey != "free").Select(x => x.Claim).Order());
        foreach (var intent in review.Invalidations)
        {
            var cause = review.Additions[intent.InvalidatingAdditionIndex!.Value];
            Assert.Equal(cause.Claim, intent.InvalidatingClaim);
            if (outcome == "mixed") Assert.Equal(cause.Claim, cause.SourceQuote);
            else Assert.Equal(150, cause.SourceQuote.Length);
            var stored = await f.Db.TimelineFactAdditions.AsNoTracking().SingleAsync(x => x.Id == intent.InvalidatingAdditionId);
            Assert.Equal(cause.SourceQuote, stored.SourceQuote); Assert.Equal("Entry", stored.SourceKind);
        }
        if (outcome == "resolved")
        {
            Assert.Empty(review.Questions); Assert.Single(review.Invalidations);
            await api.AcceptAsync(f.Entry.Id, review.ProposalId!.Value, f.Actor.Id, false);
            await f.Db.Entry(targets[0]).ReloadAsync();
            Assert.False(targets[0].Valid);
            Assert.Equal(Assert.Single(review.Invalidations).InvalidatingAdditionId, targets[0].InvalidatedByFactId);
            Assert.All(await f.Db.TimelineFacts.Where(x => x.EntryId == f.Entry.Id).ToArrayAsync(), x => {
                Assert.Equal(review.ProposalId, x.CreationReviewId); Assert.Equal("Entry", x.SourceKind); });
        }
        else
        {
            Assert.EndsWith("NeedsClarification", review.Status);
            Assert.Equal(outcome == "mixed" ? 1 : 0, review.Invalidations.Count);
            var data = handler.Adjudications.Select(x => x.GetProperty("evidence"))
                .Single(x => x.GetProperty("allowed_target_ids").EnumerateArray().Any(id => handler.UnresolvedTargets.Contains(id.GetGuid())));
            Assert.Equal(data.GetProperty("alternatives").GetArrayLength() + data.GetProperty("intents").GetArrayLength(), review.Questions.Count);
            Assert.All(review.Questions, q => Assert.Null(q.Answer));
            foreach (var alternative in data.GetProperty("alternatives").EnumerateArray())
                Assert.Contains(review.Questions, q => q.Question.Contains(alternative.GetProperty("Addition").GetProperty("Claim").GetString()!, StringComparison.Ordinal));
            foreach (var intent in data.GetProperty("intents").EnumerateArray())
                Assert.Contains(review.Questions, q => q.Question.Contains(intent.GetProperty("Invalidation").GetProperty("Reason").GetString()!, StringComparison.Ordinal));
            var revisionBeforeAccept = await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync();
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => api.AcceptAsync(f.Entry.Id, review.ProposalId!.Value, f.Actor.Id, false));
            Assert.Equal(revisionBeforeAccept, await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync());
            Assert.Equal(count + 1, await f.Db.TimelineFactProposals.CountAsync());
            Assert.Equal("Pending", (await f.Db.TimelineFactProposals.AsNoTracking().SingleAsync(x => x.Id == review.ProposalId)).Status);
            Assert.Equal(factsBefore, JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()));
            Assert.Equal(revision + 1, revisionBeforeAccept); // Exactly the ordinary single Prepare, not per-component writes.
            Assert.False(f.Db.ChangeTracker.HasChanges()); // Acceptance guard ran before staging any active writes.
        }
    }

    /// <summary>Checks that a long review history still supplies the active generation and latest clarification.</summary>
    [Fact]
    public async Task Bounded_history_pins_current_generation_and_latest_clarification_after_more_than_fifty_rounds()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var fake = new FactReviewFakeAgent();
        var api = new TimelineFactApplication(f.Db, () => fake);
        TimelineFactProposalDto? previous = null;
        var inputs = new List<long>();
        var expectedCount = 0;
        var answerBodyCount = 0;
        fake.Script = () =>
        {
            var envelope = JsonDocument.Parse(fake.Message!).RootElement;
            var questions = TimelineFactReviewBatchTests.ReadClarifications(envelope);
            Assert.Equal(expectedCount, questions.Length);
            Assert.Equal(Enumerable.Range(0, expectedCount).Select(i => new TimelineFactQuestion($"Confirm round {i}?", "Confirmed.")), questions);
            if (expectedCount > 0)
            {
                TimelineFactReviewBatchTests.AssertPreviousQuestionReferences(envelope, expectedCount);
                answerBodyCount = TimelineFactReviewBatchTests.CountString(envelope, "Confirmed.");
            }
            inputs.Add(TimelineFactReviewBatchTests.AssertCapacity());
            return Task.CompletedTask;
        };
        for (var round = 0; round < 54; round++)
        {
            expectedCount = round;
            fake.Result = new() { Questions = [new($"Confirm round {round}?", null)] };
            try
            {
                previous = await api.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(previous?.ProposalId,
                    previous is null ? [] : [new(previous.Questions.Count - 1, "Confirmed.")]));
            }
            catch (TimelineFactConflictException error)
            {
                throw new Xunit.Sdk.XunitException($"Round {round}, preceding measured input {inputs.LastOrDefault()}: {error.Message}");
            }
            Assert.Equal(round == 0 ? 0 : 1, answerBodyCount);
        }
        fake.Result = new() { Additions = [new("Alice owns delivery.", "alice", "Person", "Alice owns delivery.")] };
        expectedCount = 54;
        var ready = await api.PlanAsync(f.Entry.Id, f.Actor.Id, false,
            new(previous!.ProposalId, [new(previous.Questions.Count - 1, "Confirmed.")]));
        Assert.Equal(1, answerBodyCount);
        Assert.Equal(55, inputs.Count);
        // Policy delta plus LF normalization: 37 instruction and 4 limits boundaries, two escaped bytes each.
        Assert.Equal(106536 - 1734 - (37 + 4) * 2 * 6, inputs.Max());
        Assert.True(ready.Ready);
        Assert.Equal(54, ready.Questions.Count);
        Assert.Equal(54, await f.Db.TimelineFactProposals.CountAsync(x => x.Status == "Superseded"));
        var state = await api.ReadAsync(f.Entry.Id, f.Actor.Id, false);
        Assert.True(state.Truncated);
        Assert.Equal(50, state.Proposals.Count);
        Assert.Contains(state.Proposals, p => p.ProposalId == ready.ProposalId && p.Ready);
        var generated = Assert.Single(state.Proposals, p => p.State == "Generated");
        Assert.Equal(state.GenerationId, generated.ProposalId);
        Assert.Equal("Alice owns delivery.", Assert.Single(generated.Additions).Claim);
        await api.AcceptAsync(f.Entry.Id, ready.ProposalId!.Value, f.Actor.Id, false);
        Assert.Single(await f.Db.TimelineFacts.ToListAsync());
    }

    /// <summary>Checks that accepting a persisted proposal by ID preserves the original source.</summary>
    [Fact]
    public async Task Review_persists_server_proposal_accepts_id_only_and_preserves_source()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var source = f.Entry.Content;
        var fake = new FactReviewFakeAgent { Result = new() { Additions = [new("Alice owns delivery.", "alice", "Person", "Alice owns delivery.")] } };
        var service = new TimelineFactApplication(f.Db, () => fake);
        var review = await service.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(null, []));
        Assert.NotNull(review.ProposalId);
        Assert.True(review.Ready);
        Assert.NotEmpty(review.Warnings);
        Assert.Equal("Pending", review.State);
        Assert.Equal(2, await f.Db.TimelineFactProposals.CountAsync());
        var accepted = await service.AcceptAsync(f.Entry.Id, review.ProposalId!.Value, f.Actor.Id, false);
        Assert.Equal("Accepted", accepted.State);
        await service.AcceptAsync(f.Entry.Id, review.ProposalId.Value, f.Actor.Id, false);
        Assert.Single(await f.Db.TimelineFacts.ToListAsync());
        Assert.Equal(source, (await f.Db.TimelineEntries.SingleAsync()).Content);
        Assert.DoesNotContain("\"Embedding\":", JsonSerializer.Serialize(await service.ReadAsync(f.Entry.Id, f.Actor.Id, false)), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Checks authorization before agent construction and requires explicit acceptance even for no changes.</summary>
    [Fact]
    public async Task Authorization_precedes_agent_factory_and_no_changes_requires_explicit_acceptance()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var calls = 0;
        var service = new TimelineFactApplication(f.Db, () => { calls++; return new FactReviewFakeAgent(); });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PlanAsync(f.Entry.Id, Guid.NewGuid(), true, new(null, [])));
        Assert.Equal(0, calls);
        var reader = new User { Email = "reader@test.invalid", DisplayName = "Reader", PasswordHash = "test" };
        f.Db.Add(reader); await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PlanAsync(f.Entry.Id, reader.Id, false, new(null, [])));
        Assert.Equal(0, calls);
        var result = await service.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(null, []));
        Assert.NotNull(result.ProposalId);
        Assert.True(result.Ready);
        Assert.Equal(2, await f.Db.TimelineFactProposals.CountAsync());
        await service.AcceptAsync(f.Entry.Id, result.ProposalId!.Value, f.Actor.Id, false);
        Assert.Empty(await f.Db.TimelineFacts.ToListAsync());
        Assert.False((await service.ReadAsync(f.Entry.Id, f.Actor.Id, false)).CanEdit);
    }

    /// <summary>Checks indexed answer persistence and rejects acceptance of stale or foreign-entry proposals.</summary>
    [Fact]
    public async Task Clarification_rounds_persist_indexed_answers_and_stale_or_cross_entry_acceptance_fails()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var fake = new FactReviewFakeAgent { Result = new() { Questions = [new("Who owns release?", null)] } };
        var service = new TimelineFactApplication(f.Db, () => fake);
        var first = await service.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(null, []));
        Assert.False(first.Ready);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => service.AcceptAsync(f.Entry.Id, first.ProposalId!.Value, f.Actor.Id, false));
        fake.Result = new() { Additions = [new("Carol owns release.", "carol", "Person", "Carol owns release.", "Clarification")] };
        var next = await service.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(first.ProposalId, [new(0, "Carol owns release.")]));
        Assert.NotEqual(first.ProposalId, next.ProposalId);
        Assert.True(next.Ready);
        Assert.Equal("Carol owns release.", Assert.Single(next.Questions).Answer);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => service.AcceptAsync(f.Entry.Id, first.ProposalId!.Value, f.Actor.Id, false));
        var other = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 3, Title = "Other", Content = "Other" };
        f.Db.Add(other); await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.AcceptAsync(other.Id, next.ProposalId!.Value, f.Actor.Id, false));
        Assert.Empty(await f.Db.TimelineFacts.ToListAsync());
    }

    /// <summary>Checks eligibility and per-conflict limits on the links exposed to callers.</summary>
    [Fact]
    public async Task Conflict_visibility_excludes_ineligible_links_and_caps_each_conflict()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        static Guid Id(int value) => Guid.Parse($"00000000-0000-0000-0000-{value:D12}");
        var prior = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 1, Title = "Prior", Content = "Prior" };
        var later = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 3, Title = "Later", Content = "Later" };
        var otherProject = new Project { OwnerId = f.Actor.Id, Code = "O", Name = "Other" };
        var otherTimeline = new Timeline { ProjectId = f.Project.Id, Code = "T2", Name = "Other timeline" };
        var foreignTimeline = new Timeline { ProjectId = otherProject.Id, Code = "FT", Name = "Foreign timeline" };
        var otherEntry = new TimelineEntry { TimelineId = otherTimeline.Id, AuthorId = f.Actor.Id, EntryNumber = 1, Title = "Other", Content = "Other" };
        var foreignEntry = new TimelineEntry { TimelineId = foreignTimeline.Id, AuthorId = f.Actor.Id, EntryNumber = 1, Title = "Foreign", Content = "Foreign" };
        var review = new TimelineFactProposal { EntryId = prior.Id, Status = "Accepted" };
        TimelineFact Related(int id, Guid entry, string claim, string status = "Accepted") => new()
        {
            Id = Id(id), EntryId = entry, Claim = claim, Status = status,
            CreationReviewId = review.Id, AdditionId = Guid.NewGuid()
        };
        var eligible = Enumerable.Range(10, 51).Select(i => Related(i, prior.Id, $"allowed-{i}")).ToArray();
        var forbidden = new[] { Related(1, later.Id, "hidden-later"), Related(2, otherEntry.Id, "hidden-timeline"),
            Related(3, foreignEntry.Id, "hidden-project"), Related(4, prior.Id, "hidden-ineffective", "Draft") };
        var missing = Id(5);
        var conflicts = new[] { new TimelineFact { EntryId = f.Entry.Id, Claim = "conflict-one", Status = "Conflict", ConflictReason = "Reason one" },
            new TimelineFact { EntryId = f.Entry.Id, Claim = "conflict-two", Status = "Conflict", ConflictReason = "Reason two" } };
        await using (var raw = f.Unguarded())
        {
            raw.AddRange(otherProject, otherTimeline, foreignTimeline, prior, later, otherEntry, foreignEntry, review);
            raw.AddRange(eligible); raw.AddRange(forbidden); raw.AddRange(conflicts);
            raw.AddRange(forbidden.Select(x => new TimelineFactRelation { FactId = conflicts[0].Id, RelatedFactId = x.Id }));
            raw.Add(new TimelineFactRelation { FactId = conflicts[0].Id, RelatedFactId = missing });
            raw.Add(new TimelineFactRelation { FactId = conflicts[0].Id, RelatedFactId = eligible[0].Id });
            raw.AddRange(eligible.Select(x => new TimelineFactRelation { FactId = conflicts[1].Id, RelatedFactId = x.Id }));
            await raw.SaveChangesAsync();
        }
        var api = new TimelineFactApplication(f.Db, () => throw new InvalidOperationException("Read constructed agent"));
        var json = JsonSerializer.Serialize(await api.ReadAsync(f.Entry.Id, f.Actor.Id, false), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var document = JsonDocument.Parse(json);
        var rows = document.RootElement.GetProperty("pendingFacts").EnumerateArray().ToArray();
        var filtered = rows.Single(x => x.GetProperty("id").GetGuid() == conflicts[0].Id);
        Assert.True(filtered.GetProperty("relatedFactsIncomplete").GetBoolean());
        Assert.Equal(eligible[0].Id, Assert.Single(filtered.GetProperty("relatedFacts").EnumerateArray()).GetProperty("id").GetGuid());
        foreach (var fact in forbidden)
        {
            Assert.DoesNotContain(fact.Id.ToString(), json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(fact.Claim, json, StringComparison.Ordinal);
        }
        Assert.DoesNotContain(missing.ToString(), json, StringComparison.OrdinalIgnoreCase);
        var capped = rows.Single(x => x.GetProperty("id").GetGuid() == conflicts[1].Id);
        Assert.True(capped.GetProperty("relatedFactsIncomplete").GetBoolean());
        Assert.Equal(eligible.OrderBy(x => x.Id).Take(50).Select(x => x.Id),
            capped.GetProperty("relatedFacts").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()));
        await using (var raw = f.Unguarded())
        {
            raw.Add(new TimelineFactJob { EntryId = f.Entry.Id, Kind = "Extraction", State = "Pending", SourceFingerprint = "stale" });
            await raw.SaveChangesAsync();
        }
        var staleJson = JsonSerializer.Serialize(await api.ReadAsync(f.Entry.Id, f.Actor.Id, false), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var stale = JsonDocument.Parse(staleJson);
        Assert.True(stale.RootElement.GetProperty("refreshRequired").GetBoolean());
        foreach (var row in stale.RootElement.GetProperty("pendingFacts").EnumerateArray())
        {
            Assert.Equal(JsonValueKind.Null, row.GetProperty("conflictReason").ValueKind);
            Assert.Equal(JsonValueKind.Null, row.GetProperty("relatedFacts").ValueKind);
            Assert.Equal(JsonValueKind.Null, row.GetProperty("relatedFactsIncomplete").ValueKind);
        }
        Assert.DoesNotContain(eligible[0].Id.ToString(), staleJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(eligible[0].Claim, staleJson, StringComparison.Ordinal);
    }

    /// <summary>Checks that invalidation results retain the existing claim, literal quote, and reason.</summary>
    [Fact]
    public async Task Invalidations_return_existing_claim_quote_and_reason()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        const string correctionClaim = "Bob now owns delivery instead of Alice.";
        var correction = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 3,
            Title = f.Entry.Title, Content = f.Entry.Content + "\n" + correctionClaim };
        f.Db.Add(correction); await f.Db.SaveChangesAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, correction, f.Actor.Id, f.Project.Id);
        var fake = new FactReviewFakeAgent { Result = new() {
            Additions = [new("Alice owns delivery.", "alice", "Person", "Alice owns delivery."),
                new(correctionClaim, "bob", "Person", correctionClaim)],
            Invalidations = [new(fact.Id, "Responsibility changed", 1)],
            InvalidationAssessments = [TimelineFactContextReconciliationTests.Assessment(fact,
                new(correctionClaim, "bob", "Person", correctionClaim), "ExplicitSupersession", 1)] } };
        var inputs = new List<long>();
        fake.Script = () => { inputs.Add(TimelineFactReviewBatchTests.AssertCapacity()); return Task.CompletedTask; };
        var service = new TimelineFactApplication(f.Db, () => fake);
        var result = await service.PlanAsync(correction.Id, f.Actor.Id, false, new(null, []));
        var invalidation = Assert.Single(result.Invalidations);
        Assert.Equal(fact.Claim, invalidation.Claim);
        Assert.Equal(fact.SourceQuote, invalidation.SourceQuote);
        Assert.Equal("Responsibility changed", invalidation.Reason);
        var storedCause = await f.Db.TimelineFactInvalidations.AsNoTracking().SingleAsync(x => x.ProposalId == result.ProposalId);
        var orderedAdditions = await f.Db.TimelineFactAdditions.AsNoTracking().Where(x => x.ProposalId == result.ProposalId).OrderBy(x => x.Id).ToListAsync();
        var causeIndex = orderedAdditions.FindIndex(x => x.Id == storedCause.InvalidatingAdditionId);
        using var preview = JsonDocument.Parse(JsonSerializer.Serialize(invalidation, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.True(preview.RootElement.TryGetProperty("invalidatingAdditionId", out var additionId), "Preview must expose the stored cause addition ID.");
        Assert.Equal(storedCause.InvalidatingAdditionId, additionId.GetGuid());
        Assert.Equal(causeIndex, preview.RootElement.GetProperty("invalidatingAdditionIndex").GetInt32());
        Assert.Equal(correctionClaim, preview.RootElement.GetProperty("invalidatingClaim").GetString());
        Assert.Equal(correctionClaim, result.Additions[causeIndex].Claim);
        Assert.True(fact.Valid);
        Assert.False(preview.RootElement.TryGetProperty("invalidatedByFactId", out _)); // Pending intent is not persisted causality.
        await service.AcceptAsync(correction.Id, result.ProposalId!.Value, f.Actor.Id, false);
        var state = await service.ReadAsync(f.Entry.Id, f.Actor.Id, false);
        using var old = JsonDocument.Parse(JsonSerializer.Serialize(state.Facts.Single(x => x.Id == fact.Id), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.False(old.RootElement.GetProperty("valid").GetBoolean());
        Assert.Equal(additionId.GetGuid(), old.RootElement.GetProperty("invalidatedByFactId").GetGuid());

        // The original link must remain readable when the cause itself is later invalidated.
        var cause = await f.Db.TimelineFacts.SingleAsync(x => x.Id == additionId.GetGuid());
        var laterReplacement = new TimelineFactCandidate("Alice owns delivery again instead of Bob.", "alice", "Person",
            "Alice owns delivery again instead of Bob.");
        fake.Result = new() { Additions = [laterReplacement],
            Invalidations = [new(additionId.GetGuid(), "Later correction", 0)],
            InvalidationAssessments = [TimelineFactContextReconciliationTests.Assessment(cause, laterReplacement, "ExplicitSupersession")] };
        var laterEntry = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 4,
            Title = f.Entry.Title, Content = f.Entry.Content + "\n" + laterReplacement.Claim };
        f.Db.Add(laterEntry); await f.Db.SaveChangesAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, laterEntry, f.Actor.Id, f.Project.Id);
        var later = await service.PlanAsync(laterEntry.Id, f.Actor.Id, false, new(null, []));
        await service.AcceptAsync(laterEntry.Id, later.ProposalId!.Value, f.Actor.Id, false);
        var laterState = await service.ReadAsync(correction.Id, f.Actor.Id, false);
        state = await service.ReadAsync(f.Entry.Id, f.Actor.Id, false);
        using var history = JsonDocument.Parse(JsonSerializer.Serialize(state, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var historical = history.RootElement.GetProperty("facts").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == fact.Id);
        Assert.Equal(additionId.GetGuid(), historical.GetProperty("invalidatedByFactId").GetGuid());
        Assert.Equal(correctionClaim, laterState.Facts.Single(x => x.Id == additionId.GetGuid()).Claim);
        Assert.False(laterState.Facts.Single(x => x.Id == additionId.GetGuid()).Valid);
        Assert.Equal(2, inputs.Count);
        // Policy delta plus LF normalization: 37 instruction and 4 limits boundaries, two escaped bytes each.
        Assert.Equal(109488 - 1734 - (37 + 4) * 2 * 6, inputs.Max());
    }

    /// <summary>Leaves a missing historical invalidation cause null rather than populating it during a read.</summary>
    [Fact]
    public async Task Historical_null_cause_is_returned_without_backfill_or_agent_calls()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await using (var raw = f.Unguarded())
        {
            var legacy = new TimelineFactProposal { EntryId = f.Entry.Id, Status = "Accepted",
                SourceFingerprint = TimelineFactEvidence.Fingerprint(f.Entry), AcceptedAtUtc = DateTime.UtcNow, AcceptedById = f.Actor.Id };
            raw.Add(legacy);
            raw.Add(new TimelineFactInvalidation { ProposalId = legacy.Id, FactId = fact.Id, Reason = "Historical correction" });
            var old = await raw.Set<TimelineFact>().SingleAsync();
            old.Valid = false;
            old.InvalidationReviewId = legacy.Id;
            old.InvalidatedAtUtc = legacy.AcceptedAtUtc;
            await raw.SaveChangesAsync();
        }
        var service = new TimelineFactApplication(f.Db, () => throw new Exception("Read must not construct an agent"));
        using var state = JsonDocument.Parse(JsonSerializer.Serialize(await service.ReadAsync(f.Entry.Id, f.Actor.Id, false), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var historical = Assert.Single(state.RootElement.GetProperty("facts").EnumerateArray());
        Assert.True(historical.TryGetProperty("invalidatedByFactId", out var cause), "Historical DTO must expose nullable causality.");
        Assert.Equal(JsonValueKind.Null, cause.ValueKind);
        var invalidation = state.RootElement.GetProperty("proposals").EnumerateArray()
            .SelectMany(x => x.GetProperty("invalidations").EnumerateArray()).Single();
        foreach (var name in new[] { "invalidatingAdditionId", "invalidatingAdditionIndex", "invalidatingClaim" })
            Assert.Equal(JsonValueKind.Null, invalidation.GetProperty(name).ValueKind);
    }

    /// <summary>Checks that mapped application failures return safe HTTP responses without exception details.</summary>
    [Fact]
    public async Task Endpoint_mapping_returns_safe_statuses_without_exception_text()
    {
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([
            new(System.Security.Claims.ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "test"));
        async Task<int?> Status(Exception error)
        {
            var result = await TimelineFactEndpoints.RespondAsync<int>(principal, (_, _) => Task.FromException<int>(error));
            return result is Microsoft.AspNetCore.Http.HttpResults.ForbidHttpResult ? 403 : ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)result).StatusCode;
        }
        Assert.Equal(403, await Status(new UnauthorizedAccessException("secret")));
        Assert.Equal(404, await Status(new KeyNotFoundException("secret")));
        Assert.Equal(409, await Status(new TimelineFactConflictException("secret")));
        Assert.Equal(502, await Status(new TimelineFactProviderException("Unavailable")));
        var unauth = await TimelineFactEndpoints.RespondAsync<int>(new(), (_, _) => throw new Exception("must not execute"));
        Assert.Equal(401, ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)unauth).StatusCode);
    }

    /// <summary>Rejects acceptance bodies rather than trusting client-supplied draft content or readiness.</summary>
    [Theory]
    [InlineData("{\"ready\":true,\"additions\":[]}")]
    [InlineData("{}")]
    [InlineData(" ")]
    public async Task Acceptance_rejects_any_body_without_trusting_replacement_or_readiness(string body)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body));
        var result = await TimelineFactEndpoints.AcceptIdOnlyAsync(context.Request, () => throw new Exception("must not accept"));
        Assert.Equal(400, ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)result).StatusCode);
        context.Request.Body = Stream.Null;
        var calls = 0;
        await TimelineFactEndpoints.AcceptIdOnlyAsync(context.Request, () => { calls++; return Task.FromResult<Microsoft.AspNetCore.Http.IResult>(Microsoft.AspNetCore.Http.Results.Ok()); });
        Assert.Equal(1, calls);
    }

    /// <summary>Rejects client-authored draft fields in the plan request contract.</summary>
    [Fact]
    public void Plan_request_rejects_unknown_client_draft_fields()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TimelineFactPlanRequest>("{\"draft\":{\"ready\":true}}", new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    /// <summary>Checks that provider exception details do not reach the public failure response.</summary>
    [Fact]
    public async Task Provider_failures_are_redacted()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var service = new TimelineFactApplication(f.Db, () => throw new Exception("credential and provider body"));
        var error = await Assert.ThrowsAsync<TimelineFactProviderException>(() => service.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(null, [])));
        Assert.Equal("Fact provider failed.", error.Message);
        Assert.Null(error.InnerException);
    }
}
