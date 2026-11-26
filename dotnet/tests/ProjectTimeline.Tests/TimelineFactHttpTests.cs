using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.UI.WebApi;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises fact generation, reconciliation and continuation through the HTTP contract with offline providers.</summary>
public sealed class TimelineFactHttpTests
{
    /// <summary>Requires a successful response before inspecting its JSON representation.</summary>
    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
    }

    /// <summary>Invalid explanation text avoids provider execution, and a provider failure leaves the stored conflict unchanged.</summary>
    [Theory]
    [InlineData("  ", HttpStatusCode.BadRequest, 0)]
    [InlineData("The roles refer to different years.", HttpStatusCode.BadGateway, 1)]
    public async Task Clarification_request_validation_and_provider_failure_leave_conflict_unchanged(
        string explanation, HttpStatusCode expected, int additionalCalls)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync(provider: new PendingGenerationProvider());
        using var generated = await h.PostAsync($"/api/entries/{h.Entry.Id}/fact-generation", "{}");
        await JsonAsync(generated);
        var draft = await h.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == h.Entry.Id);
        h.ReconciliationState = "Conflict";
        var initialPath = $"/api/entries/{h.Entry.Id}/fact-reconciliation/{draft.Id}";
        using var initial = await h.PostAsync(initialPath);
        await JsonAsync(initial);
        var before = await ReconciliationStoreSnapshotAsync(h);
        var beforeCalls = h.ReconciliationCalls;
        var beforeClients = h.ReconciliationClientConstructions;
        h.FailReconciliation = true;
        using var response = await h.PostAsync(initialPath + "/clarify", JsonSerializer.Serialize(new { explanation }));
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(beforeCalls + additionalCalls, h.ReconciliationCalls);
        Assert.Equal(beforeClients + additionalCalls, h.ReconciliationClientConstructions);
        Assert.Equal(before, await ReconciliationStoreSnapshotAsync(h));
        Assert.Equal("Conflict", (await h.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id)).Status);
    }

    /// <summary>Reconciliation is bodyless even with chunked transfer, and rejected input cannot construct a provider.</summary>
    [Theory]
    [InlineData(false, "{}")]
    [InlineData(true, " ")]
    [InlineData(true, "{\"state\":\"Accepted\",\"relatedIds\":[]}")]
    public async Task Reconciliation_rejects_every_supplied_body_without_constructing_provider(bool chunked, string body)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        var path = $"/api/entries/{h.Entry.Id}/fact-reconciliation/{Guid.NewGuid()}";
        using var response = await h.PostAsync(path, body, chunked);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, h.AgentConstructions);
        Assert.Equal(0, h.ReconciliationClientConstructions);
        Assert.Equal(0, h.ReconciliationCalls);
        Assert.Empty(await h.Db.TimelineFacts.ToListAsync());
    }

    /// <summary>Only an active actor with write access may reach reconciliation provider construction.</summary>
    [Theory]
    [InlineData("anonymous", HttpStatusCode.Unauthorized)]
    [InlineData("outsider", HttpStatusCode.Forbidden)]
    [InlineData("inactive", HttpStatusCode.Forbidden)]
    [InlineData("reader", HttpStatusCode.Forbidden)]
    public async Task Reconciliation_requires_an_active_scoped_writer_before_provider_access(string identity, HttpStatusCode expected)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        h.Client.DefaultRequestHeaders.Remove("X-Test-Actor");
        if (identity == "inactive")
        {
            h.Actor.IsActive = false;
            await h.Db.SaveChangesAsync();
            h.Client.DefaultRequestHeaders.Add("X-Test-Actor", h.Actor.Id.ToString());
        }
        if (identity is "reader" or "outsider")
        {
            var user = new User { Email = "reconcile-reader@example.test", DisplayName = "Reader", PasswordHash = "test" };
            h.Db.Add(user);
            if (identity == "reader") h.Db.ProjectParticipants.Add(new() { ProjectId = h.Project.Id, UserId = user.Id, ProjectRoleName = "Reader" });
            await h.Db.SaveChangesAsync();
            h.Client.DefaultRequestHeaders.Add("X-Test-Actor", user.Id.ToString());
        }
        using var response = await h.PostAsync($"/api/entries/{h.Entry.Id}/fact-reconciliation/{Guid.NewGuid()}");
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(0, h.AgentConstructions);
        Assert.Equal(0, h.ReconciliationClientConstructions);
        Assert.Equal(0, h.ReconciliationCalls);
        Assert.Empty(await h.Db.TimelineFacts.ToListAsync());
    }

    /// <summary>Targets the fixture entry's continuation route, not its generation or acceptance routes.</summary>
    private static string DiscardPath(TimelineFactHttpHost h) => $"/api/entries/{h.Entry.Id}/fact-generation/discard-unsupported";

    /// <summary>Sends only the expected generation identity; candidate authority remains on the server.</summary>
    private static string DiscardBody(Guid generationId) => JsonSerializer.Serialize(new { expectedGenerationId = generationId });

    /// <summary>Checks one-to-one agreement between pending wire facts and stored additions, with no acceptance or embeddings.</summary>
    private static async Task AssertDraftsAsync(TimelineFactHttpHost h, Guid generation, JsonElement state, int count)
    {
        var additions = await h.Db.TimelineFactAdditions.AsNoTracking().Where(x => x.ProposalId == generation).ToArrayAsync();
        var facts = await h.Db.TimelineFacts.AsNoTracking().Where(x => x.EntryId == h.Entry.Id).ToArrayAsync();
        Assert.Equal(count, additions.Length);
        Assert.Equal(count, facts.Length);
        Assert.Equal(additions.Select(x => x.Id).Order(), facts.Select(x => x.Id).Order());
        Assert.Equal(facts.Select(x => x.Id).Order(), state.GetProperty("pendingFacts").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).Order());
        Assert.Empty(state.GetProperty("facts").EnumerateArray());
        foreach (var fact in facts)
        {
            var addition = Assert.Single(additions, x => x.Id == fact.Id);
            Assert.Equal("Draft", fact.Status);
            Assert.Equal(generation, fact.CreationReviewId);
            Assert.Equal(addition.Id, fact.AdditionId);
            Assert.Equal(addition.Claim, fact.Claim);
            Assert.Equal(addition.EntityKey, fact.EntityKey);
            Assert.Equal(addition.EntityType, fact.EntityType);
            Assert.Equal(addition.SourceQuote, fact.SourceQuote);
            Assert.Equal(addition.SourceKind, fact.SourceKind);
            Assert.Null(fact.EmbeddedAtUtc);
        }
        Assert.All(state.GetProperty("pendingFacts").EnumerateArray(), x => Assert.Equal("Draft", x.GetProperty("status").GetString()));
        Assert.False(await h.Db.TimelineFactJobs.AnyAsync(x => x.EntryId == h.Entry.Id && x.Kind == "Embedding"));
        Assert.Equal("Draft", (await h.Db.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == h.Entry.Id)).Status);
        Assert.Equal(0, h.ReconciliationClientConstructions);
        Assert.Equal(0, h.ReconciliationCalls);
    }

    /// <summary>Creates rejected or clarification-bound feedback through guarded extraction, optionally carrying an actual recorded answer.</summary>
    internal static async Task<TimelineFactJob> SeedRejectedAsync(TimelineFactHttpHost h, int supported = 17,
        int unsupported = 1, bool clarification = false, bool carriedAnswer = false)
    {
        var job = TimelineFactProcessing.NewExtractionJob(h.Entry);
        await h.Db.StageExtractionInputAsync(job, h.Entry);
        h.Db.Add(job);
        await h.Db.SaveChangesAsync();
        await LeaseAsync(h, job);
        if (carriedAnswer)
        {
            // Record a real answer before creating the generation that references its evidence.
            await h.Db.StageEntryQuestionsForLeaseAsync(job.Id, "http-fixture", job.Version, [new("owner", "Who owns delivery?")]);
            await h.Db.SaveChangesAsync();
            var question = await h.Db.TimelineEntryClarifications.SingleAsync();
            await new TimelineEntryClarificationService(h.Db).AnswerAsync(new(h.Project.Id, h.Timeline.Id, h.Entry.Id),
                job.Id, question.Id, h.Actor.Id, false, "Actual answer: Alice owns delivery.");
            var next = TimelineFactProcessing.NewExtractionJob(h.Entry);
            next.WorkKey = $"extraction:{h.Entry.Id:N}:{next.Id:N}";
            await h.Db.StageExtractionInputAsync(next, h.Entry, job.Id);
            await h.Db.SupersedeFactProposalsAsync(h.Entry.Id, true);
            h.Db.Add(next);
            await h.Db.SaveChangesAsync();
            job = next;
            await LeaseAsync(h, job);
        }
        var input = (await h.Db.ReadExtractionInputAsync(job, h.Entry)).Input;
        var ids = TimelineExtractionEvidence.Create(h.Entry.Title, h.Entry.Content, h.Entry.Id, input)
            .Where(x => x.Source == "Content" || carriedAnswer && x.Source == "Answer").Select(x => x.Id).ToArray();
        var findings = Enumerable.Range(0, supported + unsupported).Select(i => new TimelineExtractionFinding(i,
            $"Original claim {i}.", $"entity-{i}", "OriginalType", "Claimed quote <script>not verified</script>.",
            i < supported, i < supported ? 1 : 0, i < supported ? [] : ["Unsupported"], i < supported ? ids : [])).ToArray();
        await h.Db.StageExtractionFeedbackForLeaseAsync(job.Id, "http-fixture", job.Version,
            new(1, job.Id, h.Entry.Id, job.SourceFingerprint, input.EffectiveFingerprint,
                clarification ? "NeedsClarification" : "Rejected", findings,
                clarification ? [new("owner", "Who owns delivery?", "MissingInformation", ids)] : []));
        await h.Db.SaveChangesAsync();
        return job;
    }

    /// <summary>Assigns the fixture worker a live lease and reserves the current extraction revision.</summary>
    private static async Task LeaseAsync(TimelineFactHttpHost h, TimelineFactJob job)
    {
        job.State = "Running";
        job.Model = "offline-http-fixture";
        job.LeaseOwner = "http-fixture";
        job.LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(5);
        job.ExtractionRevision = (await h.Db.Timelines.SingleAsync()).FactRevision;
        await h.Db.SaveChangesAsync();
    }

    /// <summary>Reads complete findings, then creates exactly seventeen canonical drafts without a provider call or acceptance.</summary>
    [Fact]
    public async Task Discard_http_mixed_batch_exposes_findings_then_keeps_exactly_17_generated_without_provider_or_acceptance()
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        h.FailFactory = true;
        var predecessor = await SeedRejectedAsync(h);
        var audit = predecessor.ExtractionFeedbackJson;
        var inputAudit = predecessor.ExtractionInputJson;
        var revision = (await h.Db.Timelines.AsNoTracking().SingleAsync()).FactRevision;
        using var read = await h.Client.GetAsync(h.Facts);
        var state = await JsonAsync(read);
        Assert.True(state.GetProperty("canDiscardUnsupported").GetBoolean());
        var feedback = state.GetProperty("extractionFeedback");
        Assert.Equal(18, feedback.GetProperty("candidateCount").GetInt32());
        Assert.Equal(1, feedback.GetProperty("unsupportedCount").GetInt32());
        var findings = feedback.GetProperty("findings").EnumerateArray().ToArray();
        Assert.Equal(18, findings.Length);
        for (var i = 0; i < findings.Length; i++)
        {
            Assert.Equal(i, findings[i].GetProperty("candidateIndex").GetInt32());
            Assert.Equal($"Original claim {i}.", findings[i].GetProperty("claim").GetString());
            Assert.Equal($"entity-{i}", findings[i].GetProperty("entityKey").GetString());
            Assert.Equal("OriginalType", findings[i].GetProperty("entityType").GetString());
            Assert.Equal(i < 17, findings[i].GetProperty("fullySupported").GetBoolean());
            Assert.Equal("Claimed quote <script>not verified</script>.", findings[i].GetProperty("claimedSourceQuote").GetString());
            Assert.False(findings[i].TryGetProperty("sourceQuote", out _));
            if (i < 17)
            {
                Assert.Empty(findings[i].GetProperty("issues").EnumerateArray());
                var evidence = Assert.Single(findings[i].GetProperty("evidence").EnumerateArray());
                Assert.Equal(h.Entry.Content, evidence.GetProperty("text").GetString());
                Assert.Equal("Content", evidence.GetProperty("source").GetString());
                Assert.False(evidence.TryGetProperty("id", out _));
            }
            else
            {
                Assert.Equal("Unsupported", Assert.Single(findings[i].GetProperty("issues").EnumerateArray()).GetString());
                Assert.Empty(findings[i].GetProperty("evidence").EnumerateArray());
            }
        }
        Assert.Equal(revision, (await h.Db.Timelines.AsNoTracking().SingleAsync()).FactRevision);
        Assert.Equal(audit, (await h.Db.TimelineFactJobs.AsNoTracking().SingleAsync()).ExtractionFeedbackJson);
        Assert.Empty(await h.Db.TimelineFactProposals.ToListAsync());
        using var response = await h.PostAsync(DiscardPath(h), DiscardBody(predecessor.Id));
        state = await JsonAsync(response);
        Assert.Equal("Pending", state.GetProperty("lifecycleState").GetString());
        Assert.False(state.GetProperty("canDiscardUnsupported").GetBoolean());
        Assert.Empty(state.GetProperty("facts").EnumerateArray());
        var proposal = Assert.Single(state.GetProperty("proposals").EnumerateArray());
        Assert.Equal("Generated", proposal.GetProperty("state").GetString());
        Assert.False(proposal.GetProperty("ready").GetBoolean());
        Assert.Equal(17, proposal.GetProperty("additions").GetArrayLength());
        var successor = await h.Db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Id != predecessor.Id);
        Assert.Equal("Completed", successor.State);
        Assert.Equal(0, successor.Attempts);
        var snapshot = await h.Db.ReadExtractionInputAsync(successor, h.Entry);
        Assert.Equal(predecessor.Id, snapshot.PredecessorId);
        Assert.Equal(audit, TimelineExtractionFeedbackCodec.Encode(snapshot.ExtractionFeedback!));
        var original = await h.Db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Id == predecessor.Id);
        Assert.Equal(audit, original.ExtractionFeedbackJson);
        Assert.Equal(inputAudit, original.ExtractionInputJson);
        var support = JsonSerializer.Deserialize<TimelineExtractionSupport[]>(successor.ExtractionSupportJson!)!;
        var additions = await h.Db.TimelineFactAdditions.AsNoTracking().ToDictionaryAsync(x => x.Id);
        Assert.Equal(Enumerable.Range(0, 17), support.Select(x => x.CandidateIndex));
        foreach (var item in support)
        {
            var addition = additions[item.AdditionId!.Value];
            Assert.Equal($"Original claim {item.CandidateIndex}.", addition.Claim);
            Assert.Equal($"entity-{item.CandidateIndex}", addition.EntityKey);
            Assert.Equal("OriginalType", addition.EntityType);
            Assert.Equal(h.Entry.Content, addition.SourceQuote);
            Assert.All(item.Spans, span => Assert.Contains($":{successor.Id:N}:", span.Id));
        }
        await h.Db.ReadReconciliationEvidenceAsync(h.Entry, successor.Id);
        await AssertDraftsAsync(h, successor.Id, state, 17);
        Assert.Empty(await h.Db.TimelineFactInvalidations.ToListAsync());
        Assert.Equal(0, h.AgentConstructions);
        Assert.All(await h.Db.TimelineFactJobs.ToListAsync(), x => Assert.Equal("Extraction", x.Kind));
    }

    /// <summary>Excluding every finding yields an explicit empty result rather than an accepted fact set.</summary>
    [Fact]
    public async Task Discard_http_all_unsupported_returns_existing_explicit_empty_state()
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        var job = await SeedRejectedAsync(h, 0, 3);
        using var response = await h.PostAsync(DiscardPath(h), DiscardBody(job.Id));
        var state = await JsonAsync(response);
        Assert.Equal("Empty", state.GetProperty("lifecycleState").GetString());
        Assert.Empty(Assert.Single(state.GetProperty("proposals").EnumerateArray()).GetProperty("additions").EnumerateArray());
        Assert.Empty(state.GetProperty("facts").EnumerateArray());
        Assert.False(state.GetProperty("canDiscardUnsupported").GetBoolean());
        Assert.Equal(0, h.AgentConstructions);
    }

    /// <summary>Uses the host store and model without domain save guards to stage deliberately inconsistent fixture data.</summary>
    private static DbContext RawDatabase(TimelineFactHttpHost h)
    {
        var builder = new DbContextOptionsBuilder();
        foreach (var extension in h.Db.GetService<IDbContextOptions>().Extensions)
            ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(extension);
        return new(builder.UseModel(h.Db.Model).Options);
    }

    /// <summary>Captures persisted generation and review state for side-effect checks around reads and rejected requests.</summary>
    private static async Task<string> StoreSnapshotAsync(TimelineFactHttpHost h) => JsonSerializer.Serialize(new
    {
        Jobs = await h.Db.TimelineFactJobs.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
        Revisions = await h.Db.Timelines.AsNoTracking().OrderBy(x => x.Id).Select(x => x.FactRevision).ToArrayAsync(),
        Sources = await h.Db.TimelineEntries.AsNoTracking().Select(x => new { x.Id, x.Title, x.Content, x.Status }).ToArrayAsync(),
        Proposals = await h.Db.TimelineFactProposals.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.Status, x.ExpectedRevision }).ToArrayAsync(),
        Additions = await h.Db.TimelineFactAdditions.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.ProposalId, x.Claim, x.EntityKey, x.EntityType, x.SourceQuote, x.SourceKind }).ToArrayAsync(),
        Facts = await h.Db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.EntryId, x.Status, x.Version, x.ConflictReason, x.CreationReviewId, x.AdditionId, x.EmbeddedAtUtc }).ToArrayAsync(),
        Relations = await h.Db.Set<TimelineFactRelation>().AsNoTracking().OrderBy(x => x.FactId).ThenBy(x => x.RelatedFactId).ToArrayAsync(),
        Invalidations = await h.Db.TimelineFactInvalidations.AsNoTracking().CountAsync(),
        Questions = await h.Db.TimelineEntryClarifications.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Question, x.Answer, x.AnsweredById, x.AnsweredAtUtc, x.Version }).ToArrayAsync()
    });

    /// <summary>Captures mapped persisted state with a fresh tracker so rejected reconciliation writes cannot hide in tracked values.</summary>
    private static async Task<string> ReconciliationStoreSnapshotAsync(TimelineFactHttpHost h)
    {
        var options = (DbContextOptions<ProjectTimelineDbContext>)h.Db.GetService<IDbContextOptions>();
        await using var db = new ProjectTimelineDbContext(options);

        // Normalize vectors to their values so equality includes stored embedding contents.
        static SortedDictionary<string, object?> Scalars(ProjectTimelineDbContext context, object entity) =>
            new(context.Entry(entity).Properties.ToDictionary(x => x.Metadata.Name,
                x => x.CurrentValue is Pgvector.Vector vector ? (object?)vector.ToArray() : x.CurrentValue));

        return JsonSerializer.Serialize(new
        {
            Facts = (await db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Timelines = (await db.Timelines.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Entries = (await db.TimelineEntries.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Relations = (await db.Set<TimelineFactRelation>().AsNoTracking().OrderBy(x => x.FactId).ThenBy(x => x.RelatedFactId).ToArrayAsync()).Select(x => Scalars(db, x)),
            Jobs = (await db.TimelineFactJobs.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Proposals = (await db.TimelineFactProposals.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Additions = (await db.TimelineFactAdditions.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Invalidations = (await db.TimelineFactInvalidations.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Clarifications = (await db.TimelineEntryClarifications.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x))
        });
    }

    /// <summary>Requires the continuation-specific refresh response rather than proposal regeneration advice.</summary>
    private static async Task AssertDiscardConflictAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var error = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync()).GetProperty("error").GetString()!;
        Assert.Contains("Refresh", error);
        Assert.DoesNotContain("regenerate", error, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reading findings is side-effect free and taking the successor path preserves verified answer lineage.</summary>
    [Fact]
    public async Task Discard_findings_get_is_side_effect_free_and_actual_answer_evidence_keeps_validated_lineage()
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        h.FailFactory = true;
        var job = await SeedRejectedAsync(h, 1, 1, carriedAnswer: true);
        var before = await StoreSnapshotAsync(h);
        for (var i = 0; i < 2; i++)
        {
            using var read = await h.Client.GetAsync(h.Facts);
            var state = await JsonAsync(read);
            Assert.True(state.GetProperty("canDiscardUnsupported").GetBoolean());
            var evidence = state.GetProperty("extractionFeedback").GetProperty("findings")[0].GetProperty("evidence");
            Assert.Equal(2, evidence.GetArrayLength());
            var answer = Assert.Single(evidence.EnumerateArray(), x => x.GetProperty("source").GetString() == "Answer");
            Assert.Equal("Actual answer: Alice owns delivery.", answer.GetProperty("text").GetString());
            Assert.Equal("Clarification", answer.GetProperty("sourceKind").GetString());
            Assert.Equal(0, answer.GetProperty("start").GetInt32());
            Assert.Equal(answer.GetProperty("text").GetString()!.Length, answer.GetProperty("length").GetInt32());
            Assert.DoesNotContain("http-fixture", state.GetRawText());
        }
        Assert.Equal(before, await StoreSnapshotAsync(h));
        using var response = await h.PostAsync(DiscardPath(h), DiscardBody(job.Id));
        await JsonAsync(response);
        var successor = await h.Db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.State == "Completed");
        await h.Db.ReadReconciliationEvidenceAsync(h.Entry, successor.Id);
        var addition = await h.Db.TimelineFactAdditions.AsNoTracking().SingleAsync();
        Assert.Equal("Actual answer: Alice owns delivery.", addition.SourceQuote);
        Assert.Equal("Clarification", addition.SourceKind);
        Assert.Equal(0, h.AgentConstructions);
    }

    /// <summary>Reports closed issue categories and unsupported findings precisely without rewriting the audit payload.</summary>
    [Theory]
    [InlineData("Numeric")]
    [InlineData("Date")]
    [InlineData("Actor")]
    [InlineData("Negation")]
    [InlineData("Unsupported")]
    public async Task Discard_closed_issues_and_false_without_issues_have_precise_findings_and_do_not_rewrite_audit(string reason)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        var job = await SeedRejectedAsync(h, 2, 1);
        string audit;
        await using (var raw = RawDatabase(h))
        {
            var stored = await raw.Set<TimelineFactJob>().SingleAsync();
            var feedback = TimelineExtractionFeedbackCodec.Decode(stored.ExtractionFeedbackJson!);
            var findings = feedback.Findings.ToArray();
            findings[0] = findings[0] with { Issues = [reason] };
            findings[2] = findings[2] with { Issues = [], EvidenceIds = findings[0].EvidenceIds };
            audit = stored.ExtractionFeedbackJson = TimelineExtractionFeedbackCodec.Encode(feedback with { Findings = findings });
            await raw.SaveChangesAsync();
        }
        using var read = await h.Client.GetAsync(h.Facts);
        var state = await JsonAsync(read);
        var summary = state.GetProperty("extractionFeedback");
        Assert.Equal(3, summary.GetProperty("candidateCount").GetInt32());
        Assert.Equal(2, summary.GetProperty("unsupportedCount").GetInt32());
        Assert.Equal(reason, Assert.Single(summary.GetProperty("issues").EnumerateArray()).GetString());
        var findingsDto = summary.GetProperty("findings");
        Assert.False(findingsDto[0].GetProperty("fullySupported").GetBoolean());
        Assert.Equal(reason, Assert.Single(findingsDto[0].GetProperty("issues").EnumerateArray()).GetString());
        Assert.False(findingsDto[2].GetProperty("fullySupported").GetBoolean());
        Assert.Equal("Unsupported", Assert.Single(findingsDto[2].GetProperty("issues").EnumerateArray()).GetString());
        Assert.Equal(h.Entry.Content, Assert.Single(findingsDto[2].GetProperty("evidence").EnumerateArray()).GetProperty("text").GetString());
        using var response = await h.PostAsync(DiscardPath(h), DiscardBody(job.Id));
        state = await JsonAsync(response);
        Assert.Equal("Original claim 1.", Assert.Single(state.GetProperty("proposals")[0].GetProperty("additions").EnumerateArray()).GetProperty("claim").GetString());
        Assert.Equal(audit, (await h.Db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Id == job.Id)).ExtractionFeedbackJson);
    }

    /// <summary>A reader may inspect findings but cannot use them to authorize the continuation write.</summary>
    [Theory]
    [InlineData("anonymous", HttpStatusCode.Unauthorized)]
    [InlineData("outsider", HttpStatusCode.Forbidden)]
    [InlineData("inactive", HttpStatusCode.Forbidden)]
    [InlineData("reader", HttpStatusCode.Forbidden)]
    public async Task Discard_http_requires_active_scoped_writer_but_readers_can_see_findings(string identity, HttpStatusCode expected)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        var job = await SeedRejectedAsync(h, 1, 1);
        h.Client.DefaultRequestHeaders.Remove("X-Test-Actor");
        if (identity == "inactive")
        {
            h.Actor.IsActive = false;
            await h.Db.SaveChangesAsync();
            h.Client.DefaultRequestHeaders.Add("X-Test-Actor", h.Actor.Id.ToString());
        }
        if (identity is "reader" or "outsider")
        {
            var user = new User { Email = "reader@example.test", DisplayName = "Reader", PasswordHash = "test" };
            h.Db.Users.Add(user);
            if (identity == "reader") h.Db.ProjectParticipants.Add(new() { ProjectId = h.Project.Id, UserId = user.Id, ProjectRoleName = "Reader" });
            await h.Db.SaveChangesAsync();
            h.Client.DefaultRequestHeaders.Add("X-Test-Actor", user.Id.ToString());
        }
        var before = await StoreSnapshotAsync(h);
        using var read = await h.Client.GetAsync(h.Facts);
        if (identity == "reader")
        {
            var state = await JsonAsync(read);
            Assert.False(state.GetProperty("canDiscardUnsupported").GetBoolean());
            Assert.False(state.GetProperty("canEdit").GetBoolean());
            Assert.Equal(2, state.GetProperty("extractionFeedback").GetProperty("findings").GetArrayLength());
        }
        else Assert.Equal(expected, read.StatusCode);
        using var response = await h.PostAsync(DiscardPath(h), DiscardBody(job.Id));
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(before, await StoreSnapshotAsync(h));
        Assert.Equal(0, h.AgentConstructions);
    }

    /// <summary>Earlier read eligibility does not carry authority if either the actor or source author loses access.</summary>
    [Theory]
    [InlineData("actor-permission")]
    [InlineData("author-inactive")]
    [InlineData("author-permission")]
    public async Task Discard_http_rechecks_actor_and_source_author_after_an_eligible_read(string change)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        var job = await SeedRejectedAsync(h, 1, 1);
        var writer = new User { Email = "writer@example.test", DisplayName = "Writer", PasswordHash = "test" };
        var membership = new ProjectParticipant { ProjectId = h.Project.Id, UserId = writer.Id, ProjectRoleName = "Contributor" };
        h.Db.AddRange(writer, membership);
        await h.Db.SaveChangesAsync();
        h.Client.DefaultRequestHeaders.Remove("X-Test-Actor");
        h.Client.DefaultRequestHeaders.Add("X-Test-Actor", writer.Id.ToString());
        using var initial = await h.Client.GetAsync(h.Facts);
        Assert.True((await JsonAsync(initial)).GetProperty("canDiscardUnsupported").GetBoolean());
        if (change == "actor-permission") membership.ProjectRoleName = "Reader";
        if (change == "author-inactive") h.Actor.IsActive = false;
        if (change == "author-permission") h.Project.OwnerId = writer.Id;
        await h.Db.SaveChangesAsync();
        var before = await StoreSnapshotAsync(h);
        using var read = await h.Client.GetAsync(h.Facts);
        Assert.False((await JsonAsync(read)).GetProperty("canDiscardUnsupported").GetBoolean());
        using var response = await h.PostAsync(DiscardPath(h), DiscardBody(job.Id));
        if (change == "actor-permission") Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        else await AssertDiscardConflictAsync(response);
        Assert.Equal(before, await StoreSnapshotAsync(h));
    }

    /// <summary>Ineligible jobs or inconsistent persisted evidence cannot authorize continuation or change the store.</summary>
    [Theory]
    [InlineData("Pending")]
    [InlineData("Running")]
    [InlineData("Retry")]
    [InlineData("Completed")]
    [InlineData("Skipped")]
    [InlineData("Superseded")]
    [InlineData("technical-failure")]
    [InlineData("no-feedback")]
    [InlineData("lease")]
    [InlineData("next-attempt")]
    [InlineData("error")]
    [InlineData("result")]
    [InlineData("support")]
    [InlineData("revision")]
    [InlineData("bad-workkey")]
    [InlineData("noncurrent")]
    [InlineData("proposal")]
    [InlineData("locked")]
    [InlineData("source")]
    [InlineData("restore")]
    [InlineData("malformed-feedback")]
    [InlineData("foreign-generation")]
    [InlineData("foreign-effective")]
    [InlineData("unknown-retained")]
    [InlineData("unknown-excluded")]
    [InlineData("duplicate-identity")]
    [InlineData("duplicate-index")]
    [InlineData("bad-reason")]
    [InlineData("bad-input")]
    [InlineData("all-supported")]
    public async Task Discard_http_ineligible_or_invalid_feedback_is_never_authority_and_does_not_mutate(string change)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        h.FailFactory = true;
        var job = await SeedRejectedAsync(h, 1, 1);
        if (change is "source" or "restore")
        {
            var options = (DbContextOptions<ProjectTimelineDbContext>)h.Db.GetService<IDbContextOptions>();
            await using (var edit = new ProjectTimelineDbContext(options))
            {
                (await edit.TimelineEntries.SingleAsync()).Content = "Changed source";
                await edit.SaveChangesAsync();
            }
            if (change == "restore")
            {
                await using var restore = new ProjectTimelineDbContext(options);
                (await restore.TimelineEntries.SingleAsync()).Content = h.Entry.Content;
                await restore.SaveChangesAsync();
            }
        }
        else
        {
            await using var raw = RawDatabase(h);
            var stored = await raw.Set<TimelineFactJob>().SingleAsync();
            var feedback = TimelineExtractionFeedbackCodec.Decode(stored.ExtractionFeedbackJson!);
            var findings = feedback.Findings.ToArray();
            switch (change)
            {
                case "Pending": case "Running": case "Retry": case "Completed": case "Skipped": case "Superseded": stored.State = change; break;
                case "technical-failure": stored.ExtractionFeedbackJson = null; stored.LastErrorCode = "InvalidResponse"; break;
                case "no-feedback": stored.ExtractionFeedbackJson = null; break;
                case "lease": stored.LeaseOwner = "HTTP_SECRET_SENTINEL"; stored.LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(1); break;
                case "next-attempt": stored.NextAttemptAtUtc = DateTime.UtcNow.AddMinutes(1); break;
                case "error": stored.LastErrorCode = "HTTP_SECRET_SENTINEL"; break;
                case "result": stored.ExtractionResultHash = "invalid"; break;
                case "support": stored.ExtractionSupportJson = "[]"; break;
                case "revision": (await raw.Set<Timeline>().SingleAsync()).FactRevision++; break;
                case "bad-workkey": stored.WorkKey = "invalid"; break;
                case "noncurrent": stored.State = "Superseded"; raw.Add(TimelineFactProcessing.NewExtractionJob(h.Entry)); break;
                case "proposal": case "locked":
                    raw.Add(new TimelineFactProposal { EntryId = h.Entry.Id, Status = change == "locked" ? "Accepted" : "Pending",
                        SourceFingerprint = stored.SourceFingerprint, ExpectedRevision = (await raw.Set<Timeline>().SingleAsync()).FactRevision });
                    break;
                case "malformed-feedback": stored.ExtractionFeedbackJson = "{}"; break;
                case "foreign-generation": stored.ExtractionFeedbackJson = TimelineExtractionFeedbackCodec.Encode(feedback with { GenerationId = Guid.NewGuid() }); break;
                case "foreign-effective": stored.ExtractionFeedbackJson = TimelineExtractionFeedbackCodec.Encode(feedback with { EffectiveInputFingerprint = "foreign" }); break;
                case "unknown-retained": findings[0] = findings[0] with { EvidenceIds = ["HTTP_SECRET_SENTINEL"] }; break;
                case "unknown-excluded": findings[1] = findings[1] with { EvidenceIds = ["HTTP_SECRET_SENTINEL"] }; break;
                case "duplicate-identity": findings[1] = findings[1] with { Claim = findings[0].Claim, EntityKey = findings[0].EntityKey, EntityType = findings[0].EntityType }; break;
                case "duplicate-index": findings[1] = findings[1] with { CandidateIndex = 0 }; break;
                case "bad-reason": findings[1] = findings[1] with { Issues = ["HTTP_SECRET_SENTINEL"] }; break;
                case "bad-input": stored.ExtractionInputJson = "{}"; break;
                case "all-supported":
                    stored.ExtractionFeedbackJson = TimelineExtractionFeedbackCodec.Encode(feedback with
                    { Disposition = "Approved", Findings = findings.Select(x => x with { Supported = true, Issues = [], EvidenceIds = findings[0].EvidenceIds }).ToArray() });
                    break;
            }
            if (change is "unknown-retained" or "unknown-excluded" or "duplicate-identity" or "duplicate-index" or "bad-reason")
                stored.ExtractionFeedbackJson = TimelineExtractionFeedbackCodec.Encode(feedback with { Findings = findings });
            await raw.SaveChangesAsync();
        }
        var before = await StoreSnapshotAsync(h);
        using var read = await h.Client.GetAsync(h.Facts);
        var state = await JsonAsync(read);
        Assert.False(state.GetProperty("canDiscardUnsupported").GetBoolean());
        Assert.DoesNotContain("HTTP_SECRET_SENTINEL", state.GetRawText());
        if (change is "malformed-feedback" or "foreign-generation" or "foreign-effective" or "unknown-retained"
            or "unknown-excluded" or "duplicate-identity" or "duplicate-index" or "bad-reason" or "bad-input" or "all-supported")
        {
            Assert.True(state.GetProperty("refreshRequired").GetBoolean());
            Assert.Equal(JsonValueKind.Null, state.GetProperty("extractionFeedback").ValueKind);
        }
        using var response = await h.PostAsync(DiscardPath(h), DiscardBody(job.Id));
        await AssertDiscardConflictAsync(response);
        Assert.Equal(before, await StoreSnapshotAsync(h));
        Assert.Equal(0, h.AgentConstructions);
    }

    /// <summary>Neither a real open clarification nor forged answer lineage may be discarded via continuation.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Discard_http_genuine_clarification_or_tampered_actual_answer_lineage_cannot_continue(bool tamperAnswer)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        var job = await SeedRejectedAsync(h, 1, 1, clarification: !tamperAnswer, carriedAnswer: tamperAnswer);
        if (tamperAnswer)
        {
            await using var raw = RawDatabase(h);
            (await raw.Set<TimelineEntryClarification>().SingleAsync()).Answer = "Tampered actual answer";
            await raw.SaveChangesAsync();
        }
        var before = await StoreSnapshotAsync(h);
        using var read = await h.Client.GetAsync(h.Facts);
        var state = await JsonAsync(read);
        Assert.False(state.GetProperty("canDiscardUnsupported").GetBoolean());
        if (tamperAnswer) Assert.True(state.GetProperty("refreshRequired").GetBoolean());
        else
        {
            Assert.Equal("AwaitingClarification", state.GetProperty("lifecycleState").GetString());
            Assert.Equal("NeedsClarification", state.GetProperty("extractionFeedback").GetProperty("disposition").GetString());
            Assert.Equal(1, state.GetProperty("extractionFeedback").GetProperty("questionCount").GetInt32());
        }
        using var response = await h.PostAsync(DiscardPath(h), DiscardBody(job.Id));
        await AssertDiscardConflictAsync(response);
        Assert.Equal(before, await StoreSnapshotAsync(h));
    }

    /// <summary>Only a bounded request containing a valid expected generation ID can reach the continuation operation.</summary>
    [Theory]
    [InlineData(false, "missing")]
    [InlineData(false, "null")]
    [InlineData(false, "malformed")]
    [InlineData(false, "empty")]
    [InlineData(false, "empty-guid")]
    [InlineData(false, "invalid-guid")]
    [InlineData(false, "candidates")]
    [InlineData(true, "candidates")]
    [InlineData(false, "authority")]
    [InlineData(true, "authority")]
    [InlineData(false, "oversized")]
    [InlineData(true, "oversized")]
    public async Task Discard_http_strict_body_and_existing_bounds_reject_client_selected_authority(bool chunked, string kind)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        var job = await SeedRejectedAsync(h, 1, 1);
        var valid = DiscardBody(job.Id);
        var body = kind switch
        {
            "missing" => null, "null" => "null", "malformed" => "{", "empty" => "{}",
            "empty-guid" => DiscardBody(Guid.Empty), "invalid-guid" => "{\"expectedGenerationId\":\"invalid\"}",
            "candidates" => valid[..^1] + ",\"candidates\":[],\"unsupportedCount\":0,\"evidenceIds\":[]}",
            "authority" => valid[..^1] + ",\"actorId\":\"" + h.Actor.Id + "\",\"admin\":true,\"approved\":true}",
            _ => valid + new string(' ', 65536)
        };
        var before = await StoreSnapshotAsync(h);
        using var response = await h.PostAsync(DiscardPath(h), body, chunked);
        Assert.Equal(kind == "oversized" ? HttpStatusCode.RequestEntityTooLarge : HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await StoreSnapshotAsync(h));
        Assert.Equal(0, h.AgentConstructions);
    }

    /// <summary>The continuation body limit is inclusive with or without a known content length.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Discard_http_exact_body_boundary_is_allowed(bool chunked)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        var job = await SeedRejectedAsync(h, 1, 1);
        var body = DiscardBody(job.Id);
        using var response = await h.PostAsync(DiscardPath(h), body.PadRight(65536), chunked);
        await JsonAsync(response);
        Assert.Equal(0, h.AgentConstructions);
    }

    /// <summary>Stale and replayed predecessor IDs produce conflicts without creating a second successor.</summary>
    [Fact]
    public async Task Discard_http_stale_and_repeated_generations_conflict_without_duplicate_successors()
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        var job = await SeedRejectedAsync(h, 2, 1);
        var before = await StoreSnapshotAsync(h);
        using var stale = await h.PostAsync(DiscardPath(h), DiscardBody(Guid.NewGuid()));
        await AssertDiscardConflictAsync(stale);
        Assert.Equal(before, await StoreSnapshotAsync(h));
        using var first = await h.PostAsync(DiscardPath(h), DiscardBody(job.Id));
        var state = await JsonAsync(first);
        var successor = await h.Db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.State == "Completed");
        var completed = await StoreSnapshotAsync(h);
        using var repeated = await h.PostAsync(DiscardPath(h), DiscardBody(job.Id));
        using var currentButNotRejected = await h.PostAsync(DiscardPath(h), DiscardBody(successor.Id));
        await AssertDiscardConflictAsync(repeated);
        await AssertDiscardConflictAsync(currentButNotRejected);
        Assert.Equal(completed, await StoreSnapshotAsync(h));
        Assert.Equal(2, await h.Db.TimelineFactJobs.CountAsync());
        Assert.Equal(2, await h.Db.TimelineFactAdditions.CountAsync());
        Assert.Equal("Generated", (await h.Db.TimelineFactProposals.SingleAsync()).Status);
        var additions = await h.Db.TimelineFactAdditions.OrderBy(x => x.Claim).ToArrayAsync();
        Assert.Equal(new[] { "Original claim 0.", "Original claim 1." }, additions.Select(x => x.Claim));
        Assert.Equal(new[] { "entity-0", "entity-1" }, additions.Select(x => x.EntityKey));
        Assert.All(additions, x => { Assert.Equal("OriginalType", x.EntityType); Assert.Equal(h.Entry.Content, x.SourceQuote); });
        await AssertDraftsAsync(h, successor.Id, state, 2);
        Assert.All(await h.Db.TimelineFactJobs.AsNoTracking().ToListAsync(), x => Assert.Equal("Extraction", x.Kind));
        Assert.Equal(0, h.AgentConstructions);
    }

    /// <summary>Disposing a host does not delete a store supplied and owned by its caller.</summary>
    [Fact]
    public async Task Http_host_disposal_preserves_externally_owned_database()
    {
        var options = new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var owner = new ProjectTimelineDbContext(options);
        try
        {
            Guid entryId;
            await using (var h = await TimelineFactHttpHost.CreateAsync(options)) entryId = h.Entry.Id;
            Assert.Equal(entryId, (await owner.TimelineEntries.SingleAsync()).Id);
        }
        finally { await owner.Database.EnsureDeletedAsync(); }
    }

    /// <summary>Creates overlapping drafts so later reconciliation turns can test refreshed accepted history.</summary>
    private sealed class ThreeOverlappingFacts : ITimelineFactProvider
    {
        /// <summary>Marks generation with an offline model identifier.</summary>
        public string ExtractionModel => "offline";

        /// <summary>Returns three related, source-grounded candidates in fixture order.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TimelineFactCandidate>>([
                new("Alice owns delivery.", "alice", "Person", "Alice owns delivery."),
                new("Alice coordinates delivery.", "alice", "Person", "Alice coordinates delivery."),
                new("Alice verifies delivery.", "alice", "Person", "Alice verifies delivery.")]);

        /// <summary>Fails if a request tries to run embedding work synchronously.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new InvalidOperationException("No embedding execution");
    }

    /// <summary>Generates three drafts through HTTP and returns their public IDs for reconciliation.</summary>
    private static async Task<Guid[]> GenerateThreeAsync(TimelineFactHttpHost h)
    {
        h.Entry.Content = "Alice owns delivery. Alice coordinates delivery. Alice verifies delivery.";
        await h.Db.SaveChangesAsync();
        using var response = await h.PostAsync($"/api/entries/{h.Entry.Id}/fact-generation", "{}");
        var result = await JsonAsync(response);
        Assert.Equal("Pending", result.GetProperty("lifecycleState").GetString());
        var facts = result.GetProperty("pendingFacts").EnumerateArray().ToArray();
        Assert.Equal(3, facts.Length);
        Assert.All(facts, x => Assert.Equal("Draft", x.GetProperty("status").GetString()));
        Assert.Empty(result.GetProperty("facts").EnumerateArray());
        return facts.OrderBy(x => x.GetProperty("claim").GetString()).Select(x => x.GetProperty("id").GetGuid()).ToArray();
    }

    /// <summary>Passes a scripted verdict through the bodyless route and checks the resulting status.</summary>
    private static async Task ReconcileHttpAsync(TimelineFactHttpHost h, Guid id, string status)
    {
        using var response = await h.PostAsync($"/api/entries/{h.Entry.Id}/fact-reconciliation/{id}");
        var result = await JsonAsync(response);
        Assert.Equal(id, result.GetProperty("factId").GetGuid());
        Assert.Equal(status, result.GetProperty("status").GetString());
        Assert.Equal(status == "Accepted" ? JsonValueKind.Null : JsonValueKind.String, result.GetProperty("reason").ValueKind);
        if (status == "Conflict") Assert.Equal("Claims conflict.", result.GetProperty("reason").GetString());
        Assert.Empty(result.GetProperty("relatedIds").EnumerateArray());
        Assert.Equal("BoundedLexicalSearchNotExhaustive", result.GetProperty("coverage").GetProperty("searchStatus").GetString());
    }

    /// <summary>Checks the candidate in the new search frame and returns the frame's evidence identities.</summary>
    private static Guid[] AssertFreshFrame(TimelineFactHttpHost h, int start, Guid expectedCandidate, out string inputId)
    {
        var first = h.ReconciliationRequests[start]["messages"]!.AsArray();
        var second = h.ReconciliationRequests[start + 1]["messages"]!.AsArray();
        Assert.Equal(new[] { "system", "user" }, first.Select(x => x!["role"]!.GetValue<string>()));
        Assert.Equal(new[] { "system", "user", "assistant", "tool" }, second.Select(x => x!["role"]!.GetValue<string>()));
        var input = JsonNode.Parse(first[1]!["content"]!.GetValue<string>())!;
        Assert.Equal(expectedCandidate, Guid.Parse(input["candidate"]!["id"]!.GetValue<string>()));
        Assert.False(input["clarification"]!.GetValue<bool>());
        Assert.Null(input["explanation"]);
        inputId = input["inputId"]!.GetValue<string>();
        Assert.Equal(first[1]!["content"]!.GetValue<string>(), second[1]!["content"]!.GetValue<string>());
        var tool = JsonNode.Parse(second[3]!["content"]!.GetValue<string>())!;
        Assert.Equal("Available", tool["status"]!.GetValue<string>());
        return tool["facts"]!.AsArray().Select(x => Guid.Parse(x!["id"]!.GetValue<string>())).ToArray();
    }

    /// <summary>Each draft gets a fresh accepted search, while the public entry remains pending until unresolved siblings are handled.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reconcile_multiple_public_drafts_uses_fresh_accepted_search_and_pending_aggregation(bool conflict)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync(provider: new ThreeOverlappingFacts());
        var ids = await GenerateThreeAsync(h);
        var initial = await h.Db.TimelineFacts.AsNoTracking().Where(x => x.EntryId == h.Entry.Id).ToDictionaryAsync(x => x.Id);
        var revision = await h.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
        var content = h.Entry.Content; var title = h.Entry.Title;
        var inputs = new List<string>();
        for (var i = 0; i < ids.Length; i++)
        {
            h.ReconciliationState = conflict && i == 1 ? "Conflict" : "Accepted";
            await ReconcileHttpAsync(h, ids[i], h.ReconciliationState);
            var returned = AssertFreshFrame(h, i * 2, ids[i], out var inputId); inputs.Add(inputId);
            Assert.Equal((i == 0 ? Array.Empty<Guid>() : i == 1 || conflict ? [ids[0]] : new[] { ids[0], ids[1] }).Order(), returned.Order());
            Assert.DoesNotContain(ids[i], returned);
            if (i < 2) Assert.DoesNotContain(ids[2], returned);
            using var read = await h.Client.GetAsync(h.Facts);
            var state = await JsonAsync(read);
            Assert.False(state.GetProperty("refreshRequired").GetBoolean());
            Assert.Equal(i == 2 && !conflict ? "Reconciled" : "Pending", state.GetProperty("lifecycleState").GetString());
            Assert.Equal(i == 2 && !conflict ? "Accepted" : "Draft", state.GetProperty("source").GetProperty("status").GetString());
            var publicFacts = state.GetProperty("facts").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).Order().ToArray();
            var pending = state.GetProperty("pendingFacts").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).Order().ToArray();
            Assert.Equal(ids.Take(i + 1).Where((_, n) => !conflict || n != 1).Order(), publicFacts);
            Assert.Equal(ids.Skip(i + 1).Concat(conflict && i >= 1 ? [ids[1]] : Array.Empty<Guid>()).Order(), pending);
            var options = (DbContextOptions<ProjectTimelineDbContext>)h.Db.GetService<IDbContextOptions>();
            await using var fresh = new ProjectTimelineDbContext(options);
            var persisted = await fresh.TimelineFacts.AsNoTracking().Where(x => x.EntryId == h.Entry.Id).ToDictionaryAsync(x => x.Id);
            foreach (var (id, index) in ids.Select((id, index) => (id, index)))
            {
                Assert.Equal(index > i ? "Draft" : conflict && index == 1 ? "Conflict" : "Accepted", persisted[id].Status);
                Assert.True(persisted[id].Valid); Assert.Null(persisted[id].InvalidatedAtUtc); Assert.Null(persisted[id].InvalidatedByFactId);
                if (index <= i) Assert.NotEqual(initial[id].Version, persisted[id].Version);
                else Assert.Equal(initial[id].Version, persisted[id].Version);
            }
            Assert.Equal(revision + i + 1, await fresh.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
            var source = await fresh.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == h.Entry.Id);
            Assert.Equal(title, source.Title); Assert.Equal(content, source.Content);
            Assert.Equal(i == 2 && !conflict ? "Accepted" : "Draft", source.Status);
            var jobs = await fresh.TimelineFactJobs.AsNoTracking().Where(x => x.EntryId == h.Entry.Id && x.Kind == "Embedding").ToArrayAsync();
            Assert.Equal(publicFacts, jobs.Select(x => x.FactId!.Value).Order());
            Assert.All(jobs, x => Assert.Equal($"embedding:{x.FactId:N}", x.WorkKey));
            Assert.Empty(await fresh.TimelineFactInvalidations.ToListAsync());
        }
        Assert.Equal(3, inputs.Distinct().Count());
        Assert.Equal(3, h.ReconciliationClientConstructions); Assert.Equal(6, h.ReconciliationCalls);
        var before = await ReconciliationStoreSnapshotAsync(h);
        using var repeat = await h.PostAsync($"/api/entries/{h.Entry.Id}/fact-reconciliation/{ids[0]}");
        Assert.Equal(HttpStatusCode.Conflict, repeat.StatusCode);
        Assert.Equal(before, await ReconciliationStoreSnapshotAsync(h));
        Assert.Equal(6, h.ReconciliationCalls);
    }

    /// <summary>A genuinely invalidated sibling no longer prevents entry acceptance when the remaining draft is accepted.</summary>
    [Fact]
    public async Task Last_draft_accepts_entry_with_genuinely_clarification_invalidated_sibling()
    {
        await using var h = await TimelineFactHttpHost.CreateAsync(provider: new ThreeOverlappingFacts());
        var ids = await GenerateThreeAsync(h);
        var revision = await h.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
        await ReconcileHttpAsync(h, ids[0], "Accepted");
        h.ReconciliationState = "Conflict";
        await ReconcileHttpAsync(h, ids[1], "Conflict");
        h.EnableClarificationFixture = true; h.ReconciliationState = "Accepted"; h.ClarificationInvalidationId = ids[0];
        using var clarify = await h.PostAsync($"/api/entries/{h.Entry.Id}/fact-reconciliation/{ids[1]}/clarify",
            JsonSerializer.Serialize(new { explanation = "The later statement supersedes the earlier one." }));
        var result = await JsonAsync(clarify);
        Assert.Equal(ids[1], result.GetProperty("factId").GetGuid());
        Assert.Equal("Accepted", result.GetProperty("status").GetString());
        Assert.True(result.GetProperty("changed").GetBoolean());
        var revisionId = result.GetProperty("revisionId").GetGuid();
        var options = (DbContextOptions<ProjectTimelineDbContext>)h.Db.GetService<IDbContextOptions>();
        await using (var fresh = new ProjectTimelineDbContext(options))
        {
            var invalid = await fresh.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == ids[0]);
            Assert.Equal("Invalidated", invalid.Status); Assert.False(invalid.Valid); Assert.NotNull(invalid.InvalidatedAtUtc);
            Assert.Equal(ids[1], invalid.InvalidatedByFactId); Assert.Equal(revisionId, invalid.InvalidationClarificationRevisionId);
            Assert.Equal("Draft", (await fresh.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == h.Entry.Id)).Status);
            Assert.Equal(revision + 3, await fresh.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
        }
        var start = h.ReconciliationRequests.Count;
        await ReconcileHttpAsync(h, ids[2], "Accepted");
        var returned = AssertFreshFrame(h, start, ids[2], out _);
        Assert.Equal(ids[1], Assert.Single(returned)); Assert.DoesNotContain(ids[0], returned);
        using var read = await h.Client.GetAsync(h.Facts);
        var state = await JsonAsync(read);
        Assert.Equal("Reconciled", state.GetProperty("lifecycleState").GetString());
        Assert.Equal("Accepted", state.GetProperty("source").GetProperty("status").GetString());
        Assert.Empty(state.GetProperty("pendingFacts").EnumerateArray());
        var statuses = state.GetProperty("facts").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetGuid(), x => x.GetProperty("status").GetString());
        Assert.Equal("Invalidated", statuses[ids[0]]); Assert.Equal("Accepted", statuses[ids[1]]); Assert.Equal("Accepted", statuses[ids[2]]);
        await using var final = new ProjectTimelineDbContext(options);
        Assert.Equal(revision + 4, await final.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
        Assert.Equal(h.Entry.Content, (await final.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == h.Entry.Id)).Content);
        Assert.Equal(3, await final.TimelineFactJobs.CountAsync(x => x.EntryId == h.Entry.Id && x.Kind == "Embedding"));
        Assert.Empty(await final.TimelineFactInvalidations.ToListAsync()); // Clarification revision is the actual cause, not a legacy proposal invalidation.
    }

    /// <summary>Separates generation from acceptance on the wire and locks accepted source evidence against later edits.</summary>
    [Fact]
    public async Task Explicit_generation_http_contract_displays_pending_then_reconciles_and_locks()
    {
        await using var h = await TimelineFactHttpHost.CreateAsync(provider: new PendingGenerationProvider());
        var path = $"/api/entries/{h.Entry.Id}";
        using var generated = await h.PostAsync(path + "/fact-generation", "{}");
        var state = await JsonAsync(generated);
        Assert.Equal("Pending", state.GetProperty("lifecycleState").GetString());
        Assert.Empty(state.GetProperty("facts").EnumerateArray());
        Assert.False(Assert.Single(state.GetProperty("proposals").EnumerateArray()).GetProperty("ready").GetBoolean());
        var sourceSnapshot = state.GetProperty("source");
        Assert.Equal(h.Entry.Id, sourceSnapshot.GetProperty("entryId").GetGuid());
        Assert.Equal(h.Entry.Title, sourceSnapshot.GetProperty("title").GetString());
        Assert.Equal(h.Entry.Content, sourceSnapshot.GetProperty("content").GetString());
        Assert.Equal(TimelineFactEvidence.Fingerprint(h.Entry), sourceSnapshot.GetProperty("fingerprint").GetString());
        Assert.Equal(sourceSnapshot.GetProperty("fingerprint").GetString(), state.GetProperty("proposals")[0].GetProperty("sourceFingerprint").GetString());
        Assert.False(state.GetProperty("refreshRequired").GetBoolean());
        var rawId = state.GetProperty("generationId").GetGuid();
        using var rawAccept = await h.PostAsync($"{path}/fact-proposals/{rawId}/accept");
        Assert.Equal(HttpStatusCode.Conflict, rawAccept.StatusCode);
        using var planned = await h.PostAsync(path + "/fact-proposals", "{}");
        Assert.Equal(HttpStatusCode.Conflict, planned.StatusCode);
        var draft = await h.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == h.Entry.Id);
        var revision = await h.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
        Assert.Equal("Draft", draft.Status);
        var endpoint = $"{path}/fact-reconciliation/{draft.Id}";
        using var accepted = await h.PostAsync(endpoint);
        var result = await JsonAsync(accepted);
        Assert.Equal(draft.Id, result.GetProperty("factId").GetGuid());
        Assert.Equal("Accepted", result.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("reason").ValueKind);
        Assert.Empty(result.GetProperty("relatedIds").EnumerateArray());
        Assert.Equal("BoundedLexicalSearchNotExhaustive", result.GetProperty("coverage").GetProperty("searchStatus").GetString());
        var options = (DbContextOptions<ProjectTimelineDbContext>)h.Db.GetService<IDbContextOptions>();
        await using (var fresh = new ProjectTimelineDbContext(options))
        {
            var persisted = await fresh.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id);
            Assert.Equal(result.GetProperty("status").GetString(), persisted.Status);
            Assert.Null(persisted.ConflictReason);
            Assert.NotEqual(draft.Version, persisted.Version);
            Assert.Empty(await fresh.Set<TimelineFactRelation>().Where(x => x.FactId == draft.Id).ToListAsync());
            Assert.Equal(revision + 1, await fresh.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
            Assert.Equal("Accepted", (await fresh.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == h.Entry.Id)).Status);
            var embedding = await fresh.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.EntryId == h.Entry.Id && x.Kind == "Embedding");
            Assert.Equal(draft.Id, embedding.FactId); Assert.Equal($"embedding:{draft.Id:N}", embedding.WorkKey);
            Assert.Equal(draft.SourceFingerprint, embedding.SourceFingerprint); Assert.Equal("Pending", embedding.State);
            Assert.Equal("text-embedding-3-small", embedding.Model); Assert.Equal(0, embedding.Attempts);
            Assert.Null(embedding.LeaseOwner); Assert.Null(embedding.LeaseExpiresAtUtc);
            Assert.Null(embedding.NextAttemptAtUtc); Assert.Null(embedding.LastErrorCode);
        }
        Assert.Equal(1, h.ReconciliationClientConstructions);
        Assert.Equal(2, h.ReconciliationCalls);
        var beforeRepeat = await ReconciliationStoreSnapshotAsync(h);
        using var repeated = await h.PostAsync(endpoint);
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
        Assert.Equal(1, h.ReconciliationClientConstructions);
        Assert.Equal(2, h.ReconciliationCalls);
        Assert.True(beforeRepeat == await ReconciliationStoreSnapshotAsync(h));
        h.Db.ChangeTracker.Clear(); // The request used a separate context and advanced the revision.
        var other = new TimelineEntry { TimelineId = h.Timeline.Id, AuthorId = h.Actor.Id, EntryNumber = 3, Title = "Other", Content = "Other" };
        h.Db.Add(other); await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var beforeCross = await ReconciliationStoreSnapshotAsync(h);
        using var cross = await h.PostAsync($"/api/entries/{other.Id}/fact-reconciliation/{draft.Id}");
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
        Assert.Equal(1, h.ReconciliationClientConstructions);
        Assert.Equal(2, h.ReconciliationCalls);
        Assert.True(beforeCross == await ReconciliationStoreSnapshotAsync(h));
        using var locked = await h.PostAsync(path + "/fact-generation", "{}");
        Assert.Equal(HttpStatusCode.Conflict, locked.StatusCode);
        using var read = await h.Client.GetAsync(path + "/facts");
        state = await JsonAsync(read);
        Assert.Equal("Reconciled", state.GetProperty("lifecycleState").GetString());
        Assert.False(state.GetProperty("canEdit").GetBoolean());
        Assert.Equal(sourceSnapshot.GetProperty("fingerprint").GetString(), state.GetProperty("source").GetProperty("fingerprint").GetString());
        Assert.False(state.GetProperty("refreshRequired").GetBoolean());
    }

    /// <summary>Authorized reads use persisted conflict reasons and related facts without recalling the provider.</summary>
    [Fact]
    public async Task Conflict_visibility_persisted_reason_links_and_reader_access_without_provider_recall()
    {
        await using var h = await TimelineFactHttpHost.CreateAsync(provider: new PendingGenerationProvider());
        var previous = new TimelineEntry { TimelineId = h.Timeline.Id, AuthorId = h.Actor.Id, EntryNumber = 1,
            Title = "Previous", Content = "Alice owns delivery." };
        h.Db.Add(previous);
        await h.Db.SaveChangesAsync();
        var scope = new TimelineFactScope(h.Project.Id, h.Timeline.Id, previous.Id);
        var revision = await h.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
        var service = new TimelineFactService(h.Db);
        var proposal = await service.PrepareAsync(scope, h.Actor.Id, false, revision,
            new([new("Alice owns delivery.", "alice", "Person", "Alice owns delivery.")], [], []));
        await service.AcceptAsync(scope, proposal.Id, h.Actor.Id, false);
        var prior = await h.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == previous.Id);
        h.Db.ChangeTracker.Clear();
        using var generated = await h.PostAsync($"/api/entries/{h.Entry.Id}/fact-generation", "{}");
        var state = await JsonAsync(generated);
        Assert.Equal("Pending", state.GetProperty("lifecycleState").GetString());
        var draft = await h.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == h.Entry.Id);
        revision = await h.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
        h.ReconciliationState = "Conflict";
        h.ReconciliationRelatedId = prior.Id;
        var path = $"/api/entries/{h.Entry.Id}/fact-reconciliation/{draft.Id}";
        using var response = await h.PostAsync(path);
        var result = await JsonAsync(response);
        Assert.Equal(draft.Id, result.GetProperty("factId").GetGuid());
        Assert.Equal("Conflict", result.GetProperty("status").GetString());
        Assert.Equal("Claims conflict.", result.GetProperty("reason").GetString());
        Assert.Equal(prior.Id, Assert.Single(result.GetProperty("relatedIds").EnumerateArray()).GetGuid());
        var options = (DbContextOptions<ProjectTimelineDbContext>)h.Db.GetService<IDbContextOptions>();
        await using (var fresh = new ProjectTimelineDbContext(options))
        {
            var persisted = await fresh.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id);
            Assert.Equal(result.GetProperty("status").GetString(), persisted.Status);
            Assert.Equal(result.GetProperty("reason").GetString(), persisted.ConflictReason);
            Assert.NotEqual(draft.Version, persisted.Version);
            Assert.Equal(prior.Id, (await fresh.Set<TimelineFactRelation>().AsNoTracking().SingleAsync(x => x.FactId == draft.Id)).RelatedFactId);
            Assert.Equal(revision + 1, await fresh.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
            Assert.Equal("Draft", (await fresh.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == h.Entry.Id)).Status);
            Assert.False(await fresh.TimelineFactJobs.AnyAsync(x => x.EntryId == h.Entry.Id && x.Kind == "Embedding"));
        }
        Assert.Equal(1, h.ReconciliationClientConstructions);
        Assert.Equal(2, h.ReconciliationCalls);
        var beforeRepeat = await ReconciliationStoreSnapshotAsync(h);
        using var repeated = await h.PostAsync(path);
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
        Assert.Equal(1, h.ReconciliationClientConstructions);
        Assert.Equal(2, h.ReconciliationCalls);
        Assert.True(beforeRepeat == await ReconciliationStoreSnapshotAsync(h));
        h.Db.ChangeTracker.Clear();
        var other = new TimelineEntry { TimelineId = h.Timeline.Id, AuthorId = h.Actor.Id, EntryNumber = 3, Title = "Other", Content = "Other" };
        h.Db.Add(other); await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var beforeCross = await ReconciliationStoreSnapshotAsync(h);
        using var cross = await h.PostAsync($"/api/entries/{other.Id}/fact-reconciliation/{draft.Id}");
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
        Assert.Equal(1, h.ReconciliationClientConstructions);
        Assert.Equal(2, h.ReconciliationCalls);
        Assert.True(beforeCross == await ReconciliationStoreSnapshotAsync(h));
        using var read = await h.Client.GetAsync(h.Facts);
        var current = await JsonAsync(read);
        Assert.Equal("Pending", current.GetProperty("lifecycleState").GetString());
        var conflict = Assert.Single(current.GetProperty("pendingFacts").EnumerateArray());
        Assert.Equal("Conflict", conflict.GetProperty("status").GetString());
        Assert.Equal("Claims conflict.", conflict.GetProperty("conflictReason").GetString());
        var related = Assert.Single(conflict.GetProperty("relatedFacts").EnumerateArray());
        Assert.Equal(prior.Id, related.GetProperty("id").GetGuid());
        Assert.Equal(prior.Claim, related.GetProperty("claim").GetString());
        Assert.False(conflict.GetProperty("relatedFactsIncomplete").GetBoolean());
        var reader = new User { Email = "visibility-reader@example.test", DisplayName = "Reader", PasswordHash = "test" };
        var outsider = new User { Email = "visibility-outsider@example.test", DisplayName = "Outsider", PasswordHash = "test" };
        h.Db.AddRange(reader, outsider);
        h.Db.ProjectParticipants.Add(new() { ProjectId = h.Project.Id, UserId = reader.Id, ProjectRoleName = "Reader" });
        await h.Db.SaveChangesAsync();
        h.Client.DefaultRequestHeaders.Remove("X-Test-Actor");
        h.Client.DefaultRequestHeaders.Add("X-Test-Actor", reader.Id.ToString());
        using var readerResponse = await h.Client.GetAsync(h.Facts);
        var readerConflict = Assert.Single((await JsonAsync(readerResponse)).GetProperty("pendingFacts").EnumerateArray());
        Assert.Equal(prior.Id, Assert.Single(readerConflict.GetProperty("relatedFacts").EnumerateArray()).GetProperty("id").GetGuid());
        h.Client.DefaultRequestHeaders.Remove("X-Test-Actor");
        h.Client.DefaultRequestHeaders.Add("X-Test-Actor", outsider.Id.ToString());
        using var denied = await h.Client.GetAsync(h.Facts);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var deniedBody = await denied.Content.ReadAsStringAsync();
        Assert.DoesNotContain(prior.Id.ToString(), deniedBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(prior.Claim, deniedBody, StringComparison.Ordinal);
        Assert.Equal(1, h.ReconciliationClientConstructions);
        Assert.Equal(2, h.ReconciliationCalls);
    }

    /// <summary>Ambiguous, draft or refresh-required states cannot expose conflict details as current evidence.</summary>
    [Fact]
    public async Task Conflict_visibility_empty_ambiguity_draft_and_refresh_suppress_details()
    {
        var root = new Microsoft.EntityFrameworkCore.Storage.InMemoryDatabaseRoot();
        var database = Guid.NewGuid().ToString();
        var options = new DbContextOptionsBuilder<ProjectTimelineDbContext>().UseInMemoryDatabase(database, root).Options;
        await using var h = await TimelineFactHttpHost.CreateAsync(options, new PendingGenerationProvider());
        using var generated = await h.PostAsync($"/api/entries/{h.Entry.Id}/fact-generation", "{}");
        var state = await JsonAsync(generated);
        var draft = Assert.Single(state.GetProperty("pendingFacts").EnumerateArray());
        Assert.Equal("Draft", draft.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("conflictReason").ValueKind);
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("relatedFacts").ValueKind);
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("relatedFactsIncomplete").ValueKind);
        var id = draft.GetProperty("id").GetGuid();
        h.ReconciliationState = "Conflict";
        using var reconciled = await h.PostAsync($"/api/entries/{h.Entry.Id}/fact-reconciliation/{id}");
        await JsonAsync(reconciled);
        using var read = await h.Client.GetAsync(h.Facts);
        state = await JsonAsync(read);
        var conflict = Assert.Single(state.GetProperty("pendingFacts").EnumerateArray());
        Assert.Equal("Claims conflict.", conflict.GetProperty("conflictReason").GetString());
        Assert.Empty(conflict.GetProperty("relatedFacts").EnumerateArray());
        Assert.False(conflict.GetProperty("relatedFactsIncomplete").GetBoolean());
        await using (var raw = new DbContext(new DbContextOptionsBuilder().UseInMemoryDatabase(database, root).UseModel(h.Db.Model).Options))
        {
            var source = await raw.Set<TimelineEntry>().SingleAsync(x => x.Id == h.Entry.Id);
            source.Title += " changed";
            await raw.SaveChangesAsync();
        }
        using var stale = await h.Client.GetAsync(h.Facts);
        state = await JsonAsync(stale);
        Assert.True(state.GetProperty("refreshRequired").GetBoolean());
        conflict = Assert.Single(state.GetProperty("pendingFacts").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, conflict.GetProperty("conflictReason").ValueKind);
        Assert.Equal(JsonValueKind.Null, conflict.GetProperty("relatedFacts").ValueKind);
        Assert.Equal(JsonValueKind.Null, conflict.GetProperty("relatedFactsIncomplete").ValueKind);
        Assert.Equal(1, h.ReconciliationClientConstructions);
        Assert.Equal(2, h.ReconciliationCalls);
    }

    /// <summary>Recognized serialization failures return a safe conflict while leaving the full persisted snapshot unchanged.</summary>
    [Theory]
    [InlineData("raw")]
    [InlineData("update")]
    [InlineData("observed")]
    public async Task Reconciliation_serialization_http_returns_sanitized_conflict_without_writes(string shape)
    {
        var probe = new TimelineFactPersistedReconciliationTests.SerializationSaveProbe();
        var options = new DbContextOptionsBuilder<ProjectTimelineDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(probe).Options;
        await using var h = await TimelineFactHttpHost.CreateAsync(options, new PendingGenerationProvider());
        using var generated = await h.PostAsync($"/api/entries/{h.Entry.Id}/fact-generation", "{}");
        await JsonAsync(generated);
        var draft = await h.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == h.Entry.Id);
        var before = await ReconciliationStoreSnapshotAsync(h);
        probe.FactId = draft.Id; probe.BeforeVersion = draft.Version;
        probe.Failure = TimelineFactPersistedReconciliationTests.SerializationFailure(shape);
        probe.JudgeCompleted = () => h.ReconciliationClientConstructions == 1 && h.ReconciliationCalls == 2;
        probe.Armed = true;
        using var response = await h.PostAsync($"/api/entries/{h.Entry.Id}/fact-reconciliation/{draft.Id}");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(TimelineFactPersistedReconciliationTests.SerializationSentinel, body);
        Assert.DoesNotContain(h.Logs, x => x.Contains(TimelineFactPersistedReconciliationTests.SerializationSentinel, StringComparison.Ordinal));
        Assert.Equal(1, h.ReconciliationClientConstructions); Assert.Equal(2, h.ReconciliationCalls); Assert.Equal(1, probe.Attempts);
        Assert.True(before == await ReconciliationStoreSnapshotAsync(h));
    }

    /// <summary>Provider failure returns a safe error without altering any stored reconciliation state.</summary>
    [Fact]
    public async Task Reconciliation_http_provider_failure_is_sanitized_and_preserves_all_state()
    {
        await using var h = await TimelineFactHttpHost.CreateAsync(provider: new PendingGenerationProvider());
        using var generated = await h.PostAsync($"/api/entries/{h.Entry.Id}/fact-generation", "{}");
        await JsonAsync(generated);
        var draft = await h.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == h.Entry.Id);
        var before = await StoreSnapshotAsync(h);
        h.FailReconciliation = true;
        using var response = await h.PostAsync($"/api/entries/{h.Entry.Id}/fact-reconciliation/{draft.Id}");
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("HTTP_SECRET_SENTINEL", text);
        Assert.DoesNotContain(h.Logs, x => x.Contains("HTTP_SECRET_SENTINEL", StringComparison.Ordinal));
        Assert.Equal(before, await StoreSnapshotAsync(h));
        Assert.Equal(1, h.ReconciliationClientConstructions);
        Assert.Equal(1, h.ReconciliationCalls);
    }

    /// <summary>Unauthorized or inactive identities are rejected before the agent factory is touched.</summary>
    [Theory]
    [InlineData("anonymous", HttpStatusCode.Unauthorized)]
    [InlineData("outsider", HttpStatusCode.Forbidden)]
    [InlineData("inactive", HttpStatusCode.Forbidden)]
    public async Task Access_denied_before_agent_construction(string identity, HttpStatusCode expected)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        h.Client.DefaultRequestHeaders.Remove("X-Test-Actor");
        if (identity == "inactive")
        {
            h.Actor.IsActive = false;
            await h.Db.SaveChangesAsync();
            h.Client.DefaultRequestHeaders.Add("X-Test-Actor", h.Actor.Id.ToString());
        }
        if (identity == "outsider")
        {
            var outsider = new User { Email = "outsider@example.test", DisplayName = "Other", PasswordHash = "test" };
            h.Db.Add(outsider); await h.Db.SaveChangesAsync();
            h.Client.DefaultRequestHeaders.Add("X-Test-Actor", outsider.Id.ToString());
        }
        using var plan = await h.PostAsync(h.Plan, "{}");
        using var read = await h.Client.GetAsync(h.Facts);
        using var accept = await h.PostAsync(h.Accept(Guid.NewGuid()));
        using var backfill = await h.PostAsync(h.Backfill, "{\"afterEntryNumber\":0,\"throughEntryNumber\":2}");
        foreach (var response in new[] { plan, read, accept, backfill }) Assert.Equal(expected, response.StatusCode);
        Assert.Equal(0, h.AgentConstructions);
    }

    /// <summary>HTTP enforces JSON shape and size independently of how the request body is transferred.</summary>
    [Theory]
    [InlineData(false, "malformed", HttpStatusCode.BadRequest)]
    [InlineData(true, "malformed", HttpStatusCode.BadRequest)]
    [InlineData(false, "null", HttpStatusCode.BadRequest)]
    [InlineData(true, "null", HttpStatusCode.BadRequest)]
    [InlineData(false, "oversized", HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(true, "oversized", HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(false, "forged", HttpStatusCode.BadRequest)]
    [InlineData(true, "forged", HttpStatusCode.BadRequest)]
    public async Task Json_and_body_bounds_execute_over_http(bool chunked, string kind, HttpStatusCode expected)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        var body = kind switch
        {
            "malformed" => "{", "null" => "null",
            "oversized" => "{\"answers\":[],\"previousProposalId\":null}" + new string(' ', 65536),
            _ => "{\"ready\":true,\"additions\":[{\"claim\":\"forged\"}]}"
        };
        using var response = await h.PostAsync(h.Plan, body, chunked);
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(0, h.AgentConstructions);
        Assert.Empty(await h.Db.TimelineFactProposals.ToListAsync());
    }

    /// <summary>Valid JSON at exactly the 64 KiB ceiling is admitted through both body transport paths.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Exact_64KiB_valid_json_is_allowed(bool chunked)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(h.Db, h.Entry, h.Actor.Id, h.Project.Id);
        using var response = await h.PostAsync(h.Plan, "{}" + new string(' ', 65534), chunked);
        await JsonAsync(response);
        Assert.Equal(1, h.AgentConstructions);
    }

    /// <summary>Acceptance is bodyless and does not allow request content to supply readiness or additions.</summary>
    [Theory]
    [InlineData(false, "{}")]
    [InlineData(true, "{}")]
    [InlineData(false, " ")]
    [InlineData(true, " ")]
    [InlineData(true, "{\"ready\":true,\"additions\":[]}")]
    public async Task Acceptance_rejects_every_supplied_body(bool chunked, string body)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(h.Db, h.Entry, h.Actor.Id, h.Project.Id);
        h.Agent.Result = new() { Additions = [new("Alice owns delivery.", "alice", "Person", "Alice owns delivery.")] };
        using var plan = await h.PostAsync(h.Plan, "{}");
        var id = (await JsonAsync(plan)).GetProperty("proposalId").GetGuid();
        using var response = await h.PostAsync(h.Accept(id), body, chunked);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await h.Db.TimelineFacts.ToListAsync());
    }

    /// <summary>Activation is a bodyless, source-preserving write; replay and reads do not duplicate it.</summary>
    [Fact]
    public async Task Activation_is_bodyless_idempotent_source_preserving_and_get_is_safe()
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(h.Db, h.Entry, h.Actor.Id, h.Project.Id);
        var source = h.Entry.Content;
        h.Agent.Result = new() { Additions = [new(source, "alice", "Person", source)] };
        using var plan = await h.PostAsync(h.Plan, "{}", true);
        var proposal = await JsonAsync(plan);
        Assert.True(proposal.GetProperty("ready").GetBoolean());
        var id = proposal.GetProperty("proposalId").GetGuid();
        for (var i = 0; i < 2; i++)
        {
            using var accepted = await h.PostAsync(h.Accept(id));
            Assert.Equal("Accepted", (await JsonAsync(accepted)).GetProperty("state").GetString());
        }
        var fact = Assert.Single(await h.Db.TimelineFacts.ToListAsync());
        fact.Embedding = new Pgvector.Vector(Enumerable.Repeat(1f, 1536).ToArray());
        fact.EmbeddingModel = "text-embedding-3-small";
        fact.EmbeddedAtUtc = DateTime.UtcNow;
        var job = await h.Db.TimelineFactJobs.FirstAsync(x => x.Kind == "Embedding");
        job.LastErrorCode = "HTTP_SECRET_SENTINEL";
        await h.Db.SaveChangesAsync();
        using var read = await h.Client.GetAsync(h.Facts);
        var dto = await JsonAsync(read);
        Assert.Single(dto.GetProperty("facts").EnumerateArray());
        var text = dto.GetRawText();
        Assert.DoesNotContain("\"embedding\":", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"embeddingModel\":", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("HTTP_SECRET_SENTINEL", text);
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(source, (await h.Db.TimelineEntries.AsNoTracking().SingleAsync()).Content);
    }

    /// <summary>Answers are bound to the question index and prior proposal stored for the entry.</summary>
    [Fact]
    public async Task Clarification_binds_previous_id_and_question_index_to_stored_proposal()
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(h.Db, h.Entry, h.Actor.Id, h.Project.Id);
        h.Agent.Result = new() { Questions = [new("Who owns release?", null)] };
        using var initial = await h.PostAsync(h.Plan, "{}");
        var first = (await JsonAsync(initial)).GetProperty("proposalId").GetGuid();
        using var incomplete = await h.PostAsync(h.Accept(first));
        Assert.Equal(HttpStatusCode.Conflict, incomplete.StatusCode);
        h.Agent.Result = new() { Additions = [new("Carol owns release.", "carol", "Person", "Carol owns release.", "Clarification")] };
        using var invalidIndex = await h.PostAsync(h.Plan, $"{{\"previousProposalId\":\"{first}\",\"answers\":[{{\"questionIndex\":9,\"answer\":\"Carol owns release.\"}}]}}");
        Assert.Equal(HttpStatusCode.Conflict, invalidIndex.StatusCode);
        using var next = await h.PostAsync(h.Plan, $"{{\"previousProposalId\":\"{first}\",\"answers\":[{{\"questionIndex\":0,\"answer\":\"Carol owns release.\"}}]}}", true);
        var dto = await JsonAsync(next);
        Assert.True(dto.GetProperty("ready").GetBoolean());
        Assert.Equal("Carol owns release.", dto.GetProperty("questions")[0].GetProperty("answer").GetString());
        using var accept = await h.PostAsync(h.Accept(dto.GetProperty("proposalId").GetGuid()));
        await JsonAsync(accept);
        Assert.Equal("Clarification", Assert.Single(await h.Db.TimelineFacts.ToListAsync()).SourceKind);
    }

    /// <summary>Only a current proposal belonging to the requested entry can activate facts.</summary>
    [Fact]
    public async Task Stale_missing_and_cross_entry_ids_do_not_activate_facts()
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        h.Agent.Result = new() { Additions = [new(h.Entry.Content, "alice", "Person", h.Entry.Content)] };
        var other = new TimelineEntry { TimelineId = h.Timeline.Id, AuthorId = h.Actor.Id, EntryNumber = 3, Title = "Other", Content = "Other" };
        h.Db.Add(other); await h.Db.SaveChangesAsync();
        await PendingGenerationProvider.GenerateAsync(h.Db, h.Entry, h.Actor.Id, h.Project.Id);
        using var firstResponse = await h.PostAsync(h.Plan, "{}");
        using var secondResponse = await h.PostAsync(h.Plan, "{}");
        var first = (await JsonAsync(firstResponse)).GetProperty("proposalId").GetGuid();
        var second = (await JsonAsync(secondResponse)).GetProperty("proposalId").GetGuid();
        using var cross = await h.PostAsync($"/api/entries/{other.Id}/fact-proposals/{first}/accept");
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
        using var accepted = await h.PostAsync(h.Accept(second));
        await JsonAsync(accepted);
        using var stale = await h.PostAsync(h.Accept(first));
        using var missing = await h.PostAsync(h.Accept(Guid.NewGuid()));
        using var missingEntry = await h.PostAsync($"/api/entries/{Guid.NewGuid()}/fact-proposals", "{}");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missingEntry.StatusCode);
        Assert.Single(await h.Db.TimelineFacts.ToListAsync());
    }

    /// <summary>Neither lazy construction nor execution failures expose private error details in the HTTP response.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Provider_factory_and_execution_errors_return_safe_502_without_secret_traces(bool factory)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(h.Db, h.Entry, h.Actor.Id, h.Project.Id);
        h.FailFactory = factory;
        h.Agent.Script = () => throw new InvalidOperationException("HTTP_SECRET_SENTINEL provider response");
        using var response = await h.PostAsync(h.Plan, "{}");
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Fact provider unavailable", body);
        Assert.DoesNotContain("HTTP_SECRET_SENTINEL", body);
        Assert.DoesNotContain(h.Logs, x => x.Contains("HTTP_SECRET_SENTINEL", StringComparison.Ordinal));
        Assert.Equal("Generated", (await h.Db.TimelineFactProposals.SingleAsync()).Status);
    }

    /// <summary>Invalid backfill ranges or page sizes fail validation without provider construction.</summary>
    [Theory]
    [InlineData(-1, 2, 50)]
    [InlineData(3, 2, 50)]
    [InlineData(0, 2, 0)]
    [InlineData(0, 2, 101)]
    public async Task Backfill_rejects_invalid_bounds_without_provider(int after, int through, int size)
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        using var response = await h.PostAsync(h.Backfill, $"{{\"afterEntryNumber\":{after},\"throughEntryNumber\":{through},\"pageSize\":{size}}}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await h.Db.TimelineFactJobs.ToListAsync());
        Assert.Equal(0, h.AgentConstructions);
    }

    /// <summary>Backfill queues only the bounded range, supports resumption and never duplicates or executes queued work.</summary>
    [Fact]
    public async Task Backfill_is_bounded_resumable_idempotent_enqueue_only()
    {
        await using var h = await TimelineFactHttpHost.CreateAsync();
        h.FailFactory = true;
        h.Db.Add(new TimelineEntry { TimelineId = h.Timeline.Id, AuthorId = h.Actor.Id, EntryNumber = 3, Title = "Later", Content = "Later" });
        await h.Db.SaveChangesAsync();
        for (var i = 0; i < 2; i++)
        {
            using var response = await h.PostAsync(h.Backfill, "{\"afterEntryNumber\":0,\"throughEntryNumber\":2,\"pageSize\":1}", true);
            var dto = await JsonAsync(response);
            Assert.Equal(2, dto.GetProperty("lastEntryNumber").GetInt32());
            Assert.Equal(i == 0 ? 1 : 0, dto.GetProperty("enqueued").GetInt32());
        }
        Assert.Equal(h.Entry.Id, Assert.Single(await h.Db.TimelineFactJobs.ToListAsync()).EntryId);
        Assert.Equal(0, h.AgentConstructions);
    }
}
