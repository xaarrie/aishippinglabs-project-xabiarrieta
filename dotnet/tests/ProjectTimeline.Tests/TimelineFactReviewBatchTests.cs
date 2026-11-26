using System.Net;
using System.Text;
using System.Text.Json;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests bounded review batch planning, native conflict assembly, and lossless evidence projections.</summary>
public sealed class TimelineFactReviewBatchTests
{
    /// <summary>Forces multiple batches and checks shared budget, bounded literal source, and exactly one assignment per durable candidate.</summary>
    [Fact]
    public async Task Long_current_source_is_literal_bounded_and_every_durable_candidate_runs_once()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var candidates = Enumerable.Range(0, 60).Select(i => new TimelineFactCandidate("claim" + i,
            "same-key", "Requirement", "BEGIN" + i + new string((char)('a' + i), 300) + "END" + i)).ToArray();
        f.Entry.Content = "Alice owns delivery.\n" + string.Join("\n" + new string('z', 1500) + "\n", candidates.Select(x => x.SourceQuote));
        await f.Db.SaveChangesAsync();
        f.Entry.Content += new string('z', 180000); // Unselected source remains outside each bounded batch.
        await f.Db.SaveChangesAsync();
        var ids = await GenerateAsync(f, candidates);
        var assigned = new List<Guid>();
        var toolsSeen = new List<AITool>();
        var calls = 0;
        AgentExecutionBudget? shared = null;
        var fake = new FactReviewFakeAgent();
        fake.Script = () =>
        {
            calls++;
            var budget = Assert.IsType<AgentExecutionBudget>(AgentExecutionBudget.Current);
            shared ??= budget;
            Assert.Same(shared, budget);
            Assert.Equal(32, budget.Options.MaxProviderCalls);
            Assert.Equal(TimeSpan.FromMinutes(5), budget.Options.Timeout);
            Assert.Equal(4096, budget.Options.MaxOutputTokens);
            Assert.Equal(1050000, budget.Options.InputBudget!.ContextWindowTokens);
            Assert.Equal(922000, budget.Options.InputBudget.MaximumInputTokens);
            var envelope = JsonDocument.Parse(fake.Message!).RootElement;
            Assert.False(envelope.GetProperty("original_entry").TryGetProperty("Content", out _));
            Assert.False(envelope.GetProperty("current_source").GetProperty("complete").GetBoolean());
            var batch = envelope.GetProperty("pending_extraction_candidates").EnumerateArray().ToArray();
            assigned.AddRange(batch.Select(x => x.GetProperty("Id").GetGuid()));
            fake.Result = new() { Additions = batch.Select(x => x.GetProperty("Candidate").Deserialize<TimelineFactCandidate>()!).ToList() };
            var expansion = fake.Tools.Single(x => x.Name == "expand_current_source");
            Assert.DoesNotContain(expansion, toolsSeen);
            toolsSeen.Add(expansion);
            Assert.True(fake.Message!.Length < f.Entry.Content.Length, $"Prompt={fake.Message.Length}; source={f.Entry.Content.Length}");
            return Task.CompletedTask;
        };
        var plan = await Planner(f, fake).PlanAsync();
        Assert.True(calls > 1);
        Assert.Equal(calls, fake.InitCalls); // Local repacking never initializes or runs the injected fake.
        Assert.Equal(ids.Order(), assigned.Order());
        Assert.Equal(assigned.Count, assigned.Distinct().Count());
        Assert.Equal(candidates.OrderBy(x => x.Claim), plan.Draft.Additions.OrderBy(x => x.Claim));
        Assert.Empty(plan.Draft.Invalidations);
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    /// <summary>Checks that native selection retains the original assessment and maps its cause to the canonicalized replacement.</summary>
    [Fact]
    public async Task Native_conflict_assembly_keeps_original_proof_when_selected_quote_is_canonicalized()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var targets = await ConflictReviewHttp.SeedAsync(f);
        using var handler = new ConflictReviewHttp(targets);
        using var http = new HttpClient(handler);
        var plan = await new TimelineFactReviewPlanner(f.Db, f.Scope, f.Actor.Id, false,
            new TimelineFactOptimizationAgent(handler.Agent(http))).PlanAsync();
        Assert.True(handler.InitialCalls > 1);
        Assert.Equal(1, handler.AdjudicationCalls);
        var chosen = Assert.Single(plan.Draft.Additions, x => x.EntityKey == "legacy");
        Assert.Equal(150, chosen.SourceQuote.Length); // Original assessments use only the short literal token.
        Assert.Contains(chosen.Claim, handler.KeptClaims);
        Assert.Equal(chosen.Claim, plan.Draft.Additions[Assert.Single(plan.Draft.Invalidations).InvalidatingAdditionIndex!.Value].Claim);
        Assert.True(Assert.Single(targets).Valid);
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    /// <summary>Checks that a stored candidate cannot validate an invented quote returned for the same claim.</summary>
    [Fact]
    public async Task Unsupported_original_quote_is_not_repaired_by_canonical_candidate()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var fake = new FactReviewFakeAgent { Result = new() { Additions = [new("Alice owns delivery.", "alice", "Person", "invented quote")] } };
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => Planner(f, fake).PlanAsync());
    }

    /// <summary>Checks that an indivisible oversized candidate fails before the injected agent sees a request.</summary>
    [Fact]
    public async Task Oversized_atomic_candidate_fails_before_injected_agent_behavior()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var quote = new string('q', 180000);
        f.Entry.Content += quote;
        await f.Db.SaveChangesAsync();
        await GenerateAsync(f, [new("atomic", "x", "Requirement", quote)]);
        var fake = new FactReviewFakeAgent();
        await Assert.ThrowsAnyAsync<Exception>(() => Planner(f, fake).PlanAsync());
        Assert.Null(fake.Message);
    }

    /// <summary>Checks that an oversized source without durable candidates fails rather than returning an empty plan.</summary>
    [Fact]
    public async Task Oversized_legacy_source_fails_explicitly_before_agent_not_as_no_changes()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        f.Entry.Content = new string('x', 180000);
        await f.Db.SaveChangesAsync();
        var fake = new FactReviewFakeAgent();
        await Assert.ThrowsAnyAsync<Exception>(() => Planner(f, fake).PlanAsync());
        Assert.Null(fake.Message);
    }

    /// <summary>Injects source, generation, revision, permission, or read-budget failure during batching and verifies no partial plan is stored.</summary>
    [Theory]
    [InlineData("source")]
    [InlineData("generation")]
    [InlineData("revision")]
    [InlineData("permission")]
    [InlineData("stickyRead")]
    public async Task Later_batch_failure_or_mutation_never_publishes_a_partial_plan(string failure)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var candidates = Enumerable.Range(0, 60).Select(i => new TimelineFactCandidate("claim" + i,
            "same-key", "Requirement", "BEGIN" + i + new string((char)('a' + i), 300) + "END" + i)).ToArray();
        f.Entry.Content = "Alice owns delivery.\n" + string.Join("\n" + new string('z', 1500) + "\n", candidates.Select(x => x.SourceQuote));
        await f.Db.SaveChangesAsync();
        await GenerateAsync(f, candidates);
        var fake = new FactReviewFakeAgent();
        var calls = 0;
        fake.Script = async () =>
        {
            calls++;
            var assigned = JsonDocument.Parse(fake.Message!).RootElement.GetProperty("pending_extraction_candidates");
            fake.Result = new() { Additions = assigned.EnumerateArray().Select(x => x.GetProperty("Candidate").Deserialize<TimelineFactCandidate>()!).ToList() };
            if (calls != 1) return;
            if (failure == "stickyRead")
            {
                var read = Assert.IsAssignableFrom<AIFunction>(fake.Tools.Single(x => x.Name == "fetch_facts"));
                for (var i = 0; i < 59; i++) await read.InvokeAsync(new() { ["ids"] = Array.Empty<Guid>() });
                var marker = JsonSerializer.SerializeToElement(await read.InvokeAsync(new() { ["ids"] = Array.Empty<Guid>() }));
                Assert.Equal("BudgetExceeded", marker.GetProperty("Status").GetString());
                Assert.Single(marker.EnumerateObject());
                return; // Ignoring the evidence-free control cannot permit another batch.
            }
            await using var raw = f.Unguarded();
            if (failure == "source") (await raw.Set<TimelineEntry>().SingleAsync()).Content += " changed";
            if (failure == "generation") (await raw.Set<TimelineFactJob>().SingleAsync()).ExtractionResultHash = "changed";
            if (failure == "revision") (await raw.Set<Timeline>().SingleAsync()).FactRevision++;
            if (failure == "permission") (await raw.Set<User>().SingleAsync()).IsActive = false;
            await raw.SaveChangesAsync();
        };
        var error = await Record.ExceptionAsync(() => Planner(f, fake).PlanAsync());
        Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException or InvalidOperationException or TimelineFactBudgetExceededException);
        if (failure == "stickyRead") Assert.Equal(1, calls);
        else Assert.True(calls > 1);
        Assert.Empty(await f.Db.TimelineFacts.ToListAsync());
        Assert.All(await f.Db.TimelineFactProposals.ToListAsync(), x => Assert.Equal("Generated", x.Status));
    }

    /// <summary>Checks that two small candidates with the same entity key can share one request.</summary>
    [Fact]
    public async Task Several_small_components_pack_together_despite_identical_entity_keys()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var candidates = Enumerable.Range(0, 2).Select(i => new TimelineFactCandidate("claim" + i,
            "same-key", "Requirement", "token" + i)).ToArray();
        f.Entry.Content = "Alice owns delivery.\n" + string.Join(new string('z', 1300), candidates.Select(x => x.SourceQuote));
        await f.Db.SaveChangesAsync();
        await GenerateAsync(f, candidates);
        var calls = 0;
        var fake = new FactReviewFakeAgent { Script = () => { calls++; return Task.CompletedTask; } };
        await Planner(f, fake).PlanAsync();
        Assert.Equal(1, calls); // Packing is capacity-driven, not one entity/component per call.
        Assert.Equal(2, JsonDocument.Parse(fake.Message!).RootElement.GetProperty("pending_extraction_candidates").GetArrayLength());
    }

    /// <summary>Distinguishes actual passage, claim, and historical target overlap from sharing only a source or entity key.</summary>
    [Theory]
    [InlineData("entityOnly", 2)]
    [InlineData("sharedPassage", 1)]
    [InlineData("relatedClaim", 1)]
    [InlineData("overlappingTarget", 1)]
    public async Task Affinities_use_literal_passages_claims_and_historical_targets_not_entity_or_whole_source(string kind, int count)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        f.Entry.Content = "alpha bravo charlie delta";
        await f.Db.SaveChangesAsync();
        await f.AcceptAsync(f.Entry.Content, "historical"); await f.NewSourceAsync();
        f.Entry.Content = "literal-one" + new string('x', 2000) + "literal-two";
        await f.Db.SaveChangesAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var one = new TimelineFactCandidate(kind == "overlappingTarget" ? "alpha bravo modern" : "red river flows",
            "same", "Requirement", "literal-one");
        var two = new TimelineFactCandidate(kind switch { "relatedClaim" => "red river stops", "overlappingTarget" => "charlie delta revised", _ => "blue ocean rises" },
            kind == "entityOnly" ? "same" : "different", "Requirement", kind == "sharedPassage" ? "literal-one" : "literal-two");
        var assembly = typeof(TimelineFactReviewPlanner).Assembly;
        var counter = Activator.CreateInstance(assembly.GetType("ProjectTimeline.BusinessLogic.TimelineFactReviewRequestCounter")!, nonPublic: true);
        var type = assembly.GetType("ProjectTimeline.BusinessLogic.TimelineFactReviewBatchPlanner")!;
        var planner = Activator.CreateInstance(type, [snapshot, f.Search.Freeze(snapshot), new TimelineFactReviewEvidence(f.Search, f.Db), counter]);
        var components = (System.Collections.IEnumerable)type.GetMethod("Components", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(planner, [new TimelineFactReviewCandidate[] { new(Guid.NewGuid(), one), new(Guid.NewGuid(), two) }])!;
        Assert.Equal(count, components.Cast<object>().Count());
    }

    /// <summary>Reconstructs submitted and stored questions from the request and verifies that answer references avoid repeating text.</summary>
    [Fact]
    public async Task Outgoing_question_catalogue_round_trips_submissions_without_repeating_answer_bodies()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        // Include whitespace, a line break, and non-ASCII characters to check exact round-tripping.
        const string answer = "  Carol owns release.\nNot Dave. 雪 😀  ";
        var questions = new TimelineFactQuestion[] { new("Who owns release?", null), new("Which milestone?", "May.") };
        var previous = await new TimelineFactService(f.Db).PrepareAsync(f.Scope, f.Actor.Id, false,
            f.Timeline.FactRevision, new([], [], questions));
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search, previous.Id, [new(0, answer)]);
        var catalogueType = typeof(TimelineFactReviewPlanner).Assembly.GetType("ProjectTimeline.BusinessLogic.TimelineFactReviewCurrentSource")!;
        var originalPassages = (IReadOnlyList<TimelineFactReviewPassage>)catalogueType.GetMethod("Catalogue",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.Invoke(null, [snapshot])!;
        var fake = new FactReviewFakeAgent();
        fake.Script = () =>
        {
            var envelope = JsonDocument.Parse(fake.Message!).RootElement;
            var actual = ReadClarifications(envelope);
            Assert.Equal(new[] { questions[0] with { Answer = answer }, questions[1] }, actual);
            AssertPreviousQuestionReferences(envelope, questions.Length);
            var submission = Assert.Single(envelope.GetProperty("user_answers").EnumerateArray());
            Assert.Equal(0, submission.GetProperty("QuestionIndex").GetInt32());
            Assert.Equal(answer, submission.GetProperty("Answer").GetString());
            Assert.Equal(1, CountString(envelope, answer));
            foreach (var passage in envelope.GetProperty("current_source").GetProperty("passages").EnumerateArray()
                .Where(x => x.GetProperty("Field").GetString() == "Answer"))
            {
                Assert.False(passage.TryGetProperty("Text", out _));
                var literal = actual[passage.GetProperty("ClarificationIndex").GetInt32()].Answer!;
                var restored = passage.Deserialize<TimelineFactReviewPassage>()! with { Text = literal.Substring(
                    passage.GetProperty("Start").GetInt32(), passage.GetProperty("Length").GetInt32()) };
                Assert.Equal(originalPassages.Single(x => x.Id == restored.Id), restored);
            }
            AssertCapacity();
            return Task.CompletedTask;
        };
        var plan = await Planner(f, fake).PlanAsync(previous.Id, [new(0, answer)]);
        Assert.Equal(answer, plan.Draft.Questions[0].Answer);
        Assert.Equal("Pending", previous.Status);
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    /// <summary>Measures the JSON byte and input-cost difference between CRLF and LF for the prior limit text.</summary>
    [Fact]
    public async Task Serialized_review_prompt_crlf_accounts_for_exact_six_byte_delta()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var tools = new ProjectTimeline.BusinessLogic.Agents.Tools.TimelineFactReviewTools(f.Search, db: f.Db);
        var request = TimelineFactOptimizationAgent.Prepare(new { }, tools);
        const string current = "At most 20 queries per batch; 60 shared reads (60 remaining). Seeds and failed uncached query/fetch/expand attempts count; cache hits spend no reads.";
        const string previousLf = "Search in batches of up to 20 queries.\nThe shared budget is 60 counted backend-read attempts total, with 60 remaining at model start.\nThis is not a count of SDK tool invocations. The planner's seed-context read is already counted.\nEach uncached query and each fetch_facts/fetch_fact_contexts/expand_current_source attempt consumes one read, including failed backend attempts.";
        var previousCrlf = previousLf.Replace("\n", "\r\n", StringComparison.Ordinal);
        Assert.Contains(current, request.Instructions, StringComparison.Ordinal);
        Assert.Contains("## Effective server limits for this execution\n", request.Instructions, StringComparison.Ordinal);
        Assert.Equal(6, JsonSerializer.SerializeToUtf8Bytes(previousCrlf).Length - JsonSerializer.SerializeToUtf8Bytes(previousLf).Length);
        var counter = new AgentRequestTokenCounter();
        ChatMessage[] messages = [new(ChatRole.User, request.Payload)];
        var options = request.Options.ChatOptions.Clone();
        options.Tools = request.Tools;
        options.Instructions = request.Instructions.Replace(current, previousCrlf, StringComparison.Ordinal);
        var withCrlf = counter.CountTokens(messages, options, default);
        options.Instructions = request.Instructions.Replace(current, previousLf, StringComparison.Ordinal);
        var withLf = counter.CountTokens(messages, options, default);
        // Only the three CR characters differ; JSON escapes each to two bytes and the
        // request policy charges six units per byte. Tools/schema/messages are identical.
        Assert.Equal(36, withCrlf - withLf);
    }

    /// <summary>Reconstructs complete seeded contexts from shared passages, including historical answers, within the Luna input budget.</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public async Task Shared_seed_passages_round_trip_each_complete_fact_context_within_Luna_capacity(int factCount, bool historicalAnswer)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var service = new TimelineFactService(f.Db);
        var historicalCandidates = new TimelineFactCandidate[] { new("Alice owns delivery.", "alice", "Person", "Alice owns delivery."),
            new("Bob owns testing.", "bob", "Person", "Bob owns testing.") };
        var historical = await service.PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new(historicalCandidates.Take(factCount).ToArray(), [], historicalAnswer ? [new("Which release?", "May release. 雪 😀")] : []));
        await service.AcceptAsync(f.Scope, historical.Id, f.Actor.Id, false);
        await f.NewSourceAsync();
        f.Entry.Content = "Carol owns delivery instead of Alice.\nDave owns testing instead of Bob.";
        await f.Db.SaveChangesAsync();
        var replacements = new TimelineFactCandidate[] {
            new("Carol owns delivery instead of Alice.", "carol", "Person", "Carol owns delivery instead of Alice."),
            new("Dave owns testing instead of Bob.", "dave", "Person", "Dave owns testing instead of Bob.") };
        var facts = await f.Db.TimelineFacts.OrderBy(x => x.Claim).ToArrayAsync();
        var baseline = new ProjectTimeline.BusinessLogic.Agents.Tools.TimelineFactReviewTools(f.Search, db: f.Db);
        var expected = await (Task<IReadOnlyList<ProjectTimeline.BusinessLogic.Agents.Tools.TimelineFactSourceContext>>)
            baseline.GetType().GetMethod("PrepareSeedContextsAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(baseline, [await f.Search.SearchAsync("owns delivery testing", 50)])!;
        var inputs = new List<long>();
        for (var conversation = 0; conversation < 2; conversation++)
        {
            var fake = new FactReviewFakeAgent { Result = new() { Additions = replacements.Take(factCount).ToList(),
                Invalidations = facts.Select((x, i) => new TimelineFactRetraction(x.Id, "Explicit correction", i)).ToList(),
                InvalidationAssessments = facts.Select((x, i) => TimelineFactContextReconciliationTests.Assessment(
                    x, replacements[i], "ExplicitSupersession", i)).ToList() } };
            fake.Script = () =>
            {
                var envelope = JsonDocument.Parse(fake.Message!).RootElement;
                var contexts = envelope.GetProperty("seed_contexts").EnumerateArray().ToArray();
                Assert.Equal(factCount, contexts.Length);
                var catalogue = SeedPassages(envelope);
                Assert.Equal(catalogue.Length, catalogue.Select(x => x.Id).Distinct().Count());
                Assert.All(catalogue, x => Assert.NotNull(x.Text));
                Assert.Equal(historicalAnswer, catalogue.Any(x => x.Field == "Answer" && x.AnswerReference!.Contains(historical.Id.ToString("N"))));
                var literals = expected.SelectMany(x => x.Passages!).GroupBy(x => x.Id)
                    .ToDictionary(x => x.Key, x => x.First(p => p.Text is not null));
                Assert.Equal(literals.Values.OrderBy(x => x.Id), catalogue.OrderBy(x => x.Id));
                foreach (var context in contexts)
                {
                    var factId = envelope.GetProperty("seed_facts")[context.GetProperty("FactIndex").GetInt32()].GetProperty("Id").GetGuid();
                    var original = expected.Single(x => x.Fact.Id == factId);
                    var seed = envelope.GetProperty("seed_facts")[context.GetProperty("FactIndex").GetInt32()];
                    foreach (var property in JsonSerializer.SerializeToElement(original.Fact).EnumerateObject())
                    {
                        if (property.Value.ValueKind == JsonValueKind.Null && property.Name != "CreationReviewId")
                            Assert.False(seed.TryGetProperty(property.Name, out _));
                        else Assert.Equal(property.Value.GetRawText(), seed.GetProperty(property.Name).GetRawText());
                    }
                    Assert.Equal(original.ContextId, context.GetProperty("ContextId").GetString());
                    Assert.Equal("Complete", context.GetProperty("Scope").GetString());
                    Assert.Equal(original.Delivery, context.GetProperty("Delivery").GetString());
                    Assert.Equal(original.TotalPassages, context.GetProperty("TotalPassages").GetInt32());
                    Assert.False(context.TryGetProperty("NextPassageStart", out _));
                    var resolved = context.GetProperty("PassageIndices").EnumerateArray().Select(x => catalogue[x.GetInt32()]).ToArray();
                    Assert.Equal(original.Passages!.Select(x => literals[x.Id]), resolved);
                }
                // Assembly must validate both invalidations against THIS conversation's Complete server-owned delivery view.
                inputs.Add(AssertCapacity());
                return Task.CompletedTask;
            };
            var plan = await Planner(f, fake).PlanAsync();
            Assert.Equal(factCount, plan.Draft.Invalidations.Count);
            Assert.All(plan.Draft.Invalidations, x => Assert.Equal(replacements[Array.FindIndex(facts, f => f.Id == x.FactId)].Claim,
                plan.Draft.Additions[x.InvalidatingAdditionIndex!.Value].Claim));
        }
        if (inputs.Count > 0)
        {
            Assert.Equal(2, inputs.Count); // Both independent conversations received and validated their own complete scope.
            // The prior raw prompt used CRLF. Each of its three removed CR characters is
            // two escaped JSON bytes; the counter charges six units per byte (36 total).
            const string before = "Search in batches of up to 20 queries.\r\nThe shared budget is 60 counted backend-read attempts total, with 59 remaining at model start.\r\nThis is not a count of SDK tool invocations. The planner's seed-context read is already counted.\r\nEach uncached query and each fetch_facts/fetch_fact_contexts/expand_current_source attempt consumes one read, including failed backend attempts.";
            const string after = "At most 20 queries per batch; 60 shared reads (59 remaining). Seeds and failed uncached query/fetch/expand attempts count; cache hits spend no reads.";
            var delta = 6 * (JsonSerializer.SerializeToUtf8Bytes(after).Length - JsonSerializer.SerializeToUtf8Bytes(before).Length);
            // LF removes escaped CRs at 37 instruction and 4 limits-prompt boundaries.
            if (factCount == 2 && historicalAnswer)
                Assert.True(inputs.Max() > 128000 - 4096 - 2048 - 12288); // Now fits Luna without dropping complete historical answers.
            else Assert.Equal((historicalAnswer ? 106656 : 106650) + delta - (37 + 4) * 2 * 6, inputs.Max());
        }
        Assert.All(facts, x => Assert.True(x.Valid));
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    /// <summary>Reconstructs clarification rows by resolving shared text and submitted-answer references and retaining optional lineage.</summary>
    internal static TimelineFactQuestion[] ReadClarifications(JsonElement envelope)
    {
        var submitted = envelope.GetProperty("user_answers");
        var catalogue = envelope.GetProperty("clarification_evidence");
        if (catalogue.ValueKind == JsonValueKind.Array)
        {
            Assert.Empty(catalogue.EnumerateArray());
            return [];
        }
        var columns = catalogue.GetProperty("columns").EnumerateArray().Select(x => x.GetString()).ToArray();
        var lineage = columns.Length == 4;
        Assert.Equal(lineage ? new[] { "Question", "Answer", "ExtractionGenerationId", "ExtractionAnswerId" }
            : new[] { "Question", "Answer" }, columns);
        var questions = catalogue.GetProperty("rows").EnumerateArray().Select(row =>
        {
            Assert.Equal(columns.Length, row.GetArrayLength());
            var answer = row[1];
            if (answer.ValueKind == JsonValueKind.Number) answer = catalogue.GetProperty("answer_texts")[answer.GetInt32()];
            if (answer.ValueKind == JsonValueKind.Object)
            {
                var submission = submitted[answer.GetProperty("SubmittedAnswerIndex").GetInt32()];
                answer = submission.GetProperty("Answer");
            }
            return new TimelineFactQuestion(row[0].GetString()!, answer.ValueKind == JsonValueKind.Null ? null : answer.GetString(),
                !lineage || row[2].ValueKind == JsonValueKind.Null ? null : row[2].GetGuid(),
                !lineage || row[3].ValueKind == JsonValueKind.Null ? null : row[3].GetGuid());
        }).ToArray();
        foreach (var submission in submitted.EnumerateArray())
            Assert.Equal(submission.GetProperty("Answer").GetString(), questions[submission.GetProperty("QuestionIndex").GetInt32()].Answer);
        return questions;
    }

    /// <summary>Checks that the prior proposal points to the shared question catalogue in its original order.</summary>
    internal static void AssertPreviousQuestionReferences(JsonElement envelope, int count)
    {
        var references = envelope.GetProperty("previous_proposal").GetProperty("questions");
        Assert.Equal("clarification_evidence", references.GetProperty("catalogue").GetString());
        Assert.Equal(Enumerable.Range(0, count), references.GetProperty("indices").EnumerateArray().Select(x => x.GetInt32()));
    }

    /// <summary>Collects the typed passage records carried by the seed contexts.</summary>
    internal static TimelineFactReviewPassage[] SeedPassages(JsonElement envelope) => envelope.GetProperty("seed_contexts")
        .EnumerateArray().SelectMany(x => x.GetProperty("Passages").EnumerateArray())
        .Select(x => x.Deserialize<TimelineFactReviewPassage>()!).ToArray();

    /// <summary>Reads the actual input measurement and verifies that it fits with the continuation allowance.</summary>
    internal static long AssertCapacity()
    {
        var budget = AgentExecutionBudget.Current!;
        var counter = budget.Options.InputBudget!.Counter;
        var measured = (long)counter.GetType().GetProperty("LastInputCost",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(counter)!;
        Assert.True(measured + 12288 <= 922000, $"Measured input {measured}");
        return measured;
    }

    /// <summary>Recursively counts exact string values in the JSON tree, excluding property names.</summary>
    internal static int CountString(JsonElement node, string text) => node.ValueKind switch {
        JsonValueKind.Object => node.EnumerateObject().Sum(x => CountString(x.Value, text)),
        JsonValueKind.Array => node.EnumerateArray().Sum(x => CountString(x, text)),
        JsonValueKind.String => node.GetString() == text ? 1 : 0,
        _ => 0
    };

    /// <summary>Creates a review planner scoped to the fixture's actor and source with a scripted agent.</summary>
    internal static TimelineFactReviewPlanner Planner(TimelineFactReviewFixture f, FactReviewFakeAgent fake)
        => new(f.Db, f.Scope, f.Actor.Id, false, new TimelineFactOptimizationAgent(fake));

    /// <summary>Seeds durable extraction candidates in stable order and updates the result hash to match the stored rows.</summary>
    internal static async Task<Guid[]> GenerateAsync(TimelineFactReviewFixture f, TimelineFactCandidate[] candidates)
    {
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        await using var raw = f.Unguarded();
        var job = await raw.Set<TimelineFactJob>().SingleAsync(x => x.EntryId == f.Entry.Id && x.Kind == "Extraction");
        var row = await raw.Set<TimelineFactAddition>().SingleAsync(x => x.ProposalId == job.Id);
        for (var i = 0; i < candidates.Length; i++)
        {
            var c = candidates[i];
            var target = i == 0 ? row : new TimelineFactAddition { ProposalId = row.ProposalId };
            target.Claim = c.Claim; target.EntityKey = c.EntityKey; target.EntityType = c.EntityType;
            target.SourceKind = c.SourceKind; target.SourceQuote = c.SourceQuote;
            if (i != 0) raw.Add(target);
        }
        await raw.SaveChangesAsync();
        var rows = await raw.Set<TimelineFactAddition>().Where(x => x.ProposalId == job.Id).OrderBy(x => x.Id).ToListAsync();
        // Stable synthetic source order without replacing any durable identity.
        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].Claim = candidates[i].Claim; rows[i].EntityKey = candidates[i].EntityKey;
            rows[i].EntityType = candidates[i].EntityType; rows[i].SourceQuote = candidates[i].SourceQuote;
            rows[i].SourceKind = candidates[i].SourceKind;
        }
        job.ExtractionResultHash = TimelineFactEvidence.ResultHash(rows.Select(TimelineFactEvidence.CandidateEvidence));
        await raw.SaveChangesAsync();
        return rows.Select(x => x.Id).ToArray();
    }
}

/// <summary>Scripts competing batch results and optional adjudication over native HTTP without a live provider.</summary>
internal sealed class ConflictReviewHttp(IReadOnlyList<TimelineFact> targets) : HttpMessageHandler
{
    /// <summary>Number of initial batch requests observed.</summary>
    internal int InitialCalls { get; private set; }

    /// <summary>Number of adjudication requests observed, including failures.</summary>
    internal int AdjudicationCalls { get; private set; }

    /// <summary>Shared execution budget captured from the current operation's first request.</summary>
    internal AgentExecutionBudget? Budget { get; private set; }

    /// <summary>Target IDs whose conflict components receive unresolved decisions.</summary>
    internal HashSet<Guid> UnresolvedTargets { get; } = [];

    /// <summary>Claims selected by successful scripted decisions.</summary>
    internal List<string> KeptClaims { get; } = [];

    /// <summary>Detached copies of adjudication inputs.</summary>
    internal List<JsonElement> Adjudications { get; } = [];

    /// <summary>Optional hook invoked before generating the adjudication reply.</summary>
    internal Func<Task>? DuringAdjudication { get; set; }

    /// <summary>Optional script selector for provider, deadline, or JSON failure.</summary>
    internal string? Fault { get; set; }

    /// <summary>Uses short correction reasons and treats the designated middle input as neutral.</summary>
    internal bool Compact { get; init; }

    /// <summary>Returns an unanswered question instead of proposed operations on the initial batch path.</summary>
    internal bool QuestionsOnly { get; set; }

    /// <summary>Clears the captured budget so the next operation can establish its own budget identity.</summary>
    internal void NextOperation() => Budget = null;

    /// <summary>Creates a native review agent on the test transport.</summary>
    internal ICustomAgent Agent(HttpClient http) => new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("offline-fake", http));

    /// <summary>Builds four alternatives with distinct quote prefixes for a target key.</summary>
    internal static TimelineFactCandidate[] Choices(string key) => Enumerable.Range(0, 4)
        .Select(i => new TimelineFactCandidate(key + i, key, "Requirement", key + i + "|" + new string((char)('a' + i), 150 - key.Length - 2))).ToArray();

    /// <summary>Persists accepted targets and a later source with durable alternatives sized for the selected batching scenario.</summary>
    internal static async Task<TimelineFact[]> SeedAsync(TimelineFactReviewFixture f, bool mixed = false, bool compact = false, bool oversizedAtomic = false)
    {
        var keys = compact ? new[] { "aa" } : mixed ? new[] { "legacy", "stable" } : new[] { "legacy" };
        f.Entry.Title = ""; f.Entry.Content = string.Join(' ', keys);
        await f.Db.SaveChangesAsync();
        var service = new TimelineFactService(f.Db);
        var prior = await service.PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new(keys.Select(key => new TimelineFactCandidate(key, key, "Requirement", key)).ToArray(), [], []));
        await service.AcceptAsync(f.Scope, prior.Id, f.Actor.Id, false);
        var facts = await f.Db.TimelineFacts.ToArrayAsync();
        await f.NewSourceAsync();
        // Larger model capacity needs more independent candidates to retain real multi-batch conflicts.
        IEnumerable<TimelineFactCandidate> LargeChoices(string key) => Enumerable.Range(0, mixed ? 90 : 190).Select(i =>
        {
            var prefix = key + i + "|";
            return new TimelineFactCandidate(key + i + (mixed && key == "legacy" && i == 0 ? " stable " : "")
                + (mixed ? new string('x', 1000) : ""), key, "Requirement", prefix + new string((char)('a' + i % 26), 150 - prefix.Length));
        });
        var choices = compact ? keys.SelectMany(Choices).Take(3).ToArray() : keys.SelectMany(LargeChoices).ToArray();
        if (compact)
        {
            choices[0] = choices[0] with { SourceQuote = choices[0].SourceQuote[..50] };
            choices[1] = choices[1] with { SourceQuote = choices[0].SourceQuote.Split('|')[0] };
            choices[2] = choices[2] with { SourceQuote = choices[2].SourceQuote[..50] };
        }
        f.Entry.Title = compact ? "" : "unaffected Alice owns delivery.";
        f.Entry.Content = compact
            ? choices[0].SourceQuote + " unaffected Alice owns delivery." + new string('z', 1454) + choices[2].SourceQuote
            : new string('z', 256) + string.Join(new string('z', 1386), choices.Select(x => x.SourceQuote));
        await f.Db.SaveChangesAsync();
        if (oversizedAtomic)
            choices = Enumerable.Range(0, 190).Select(i => new TimelineFactCandidate("legacy stable " + i + new string('x', 1000),
                i % 2 == 0 ? "legacy" : "stable", "Requirement", "unaffected")).ToArray();
        await TimelineFactReviewBatchTests.GenerateAsync(f, choices);
        return facts;
    }

    /// <summary>Asserts the shared request limits, then returns the scripted batch result or adjudication envelope.</summary>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement;
        var envelope = JsonDocument.Parse(body.GetProperty("messages").EnumerateArray()
            .Last(x => x.GetProperty("role").GetString() == "user").GetProperty("content").GetString()!).RootElement;
        var budget = Assert.IsType<AgentExecutionBudget>(AgentExecutionBudget.Current);
        Budget ??= budget;
        Assert.Same(Budget, budget);
        Assert.Equal(32, budget.Options.MaxProviderCalls);
        Assert.Equal(4096, budget.Options.MaxOutputTokens);
        Assert.Equal(TimeSpan.FromMinutes(5), budget.Options.Timeout);
        Assert.Equal(1050000, budget.Options.InputBudget!.ContextWindowTokens);
        Assert.Equal(922000, budget.Options.InputBudget.MaximumInputTokens);
        Assert.Equal(2048, budget.Options.InputBudget.SafetyMarginTokens);
        Assert.Equal(4096, body.GetProperty("max_completion_tokens").GetInt32());
        string text;
        if (envelope.TryGetProperty("expected_selection", out var expected))
        {
            AdjudicationCalls++; Adjudications.Add(envelope.Clone());
            Assert.False(body.TryGetProperty("tools", out _));
            var evidence = envelope.GetProperty("evidence");
            Assert.All(evidence.GetProperty("seed_contexts").EnumerateArray(), x => Assert.Equal("Complete", x.GetProperty("Scope").GetString()));
            if (DuringAdjudication is not null) await DuringAdjudication();
            if (Fault == "provider") throw new HttpRequestException("synthetic provider failure");
            if (Fault == "deadline") ((CancellationTokenSource)typeof(AgentExecutionBudget).GetField("deadline",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(budget)!).Cancel();
            var unresolved = evidence.GetProperty("allowed_target_ids").EnumerateArray().Any(x => UnresolvedTargets.Contains(x.GetGuid()));
            var keep = expected[0].GetProperty("AlternativeIds").EnumerateArray().Last().GetString();
            if (!unresolved) KeptClaims.Add(evidence.GetProperty("alternatives").EnumerateArray()
                .Single(x => x.GetProperty("Id").GetString() == keep).GetProperty("Addition").GetProperty("Claim").GetString()!);
            var applied = evidence.GetProperty("intents").EnumerateArray().Where(x => x.GetProperty("AlternativeId").GetString() == keep)
                .Select(x => x.GetProperty("Id").GetString()).ToHashSet();
            text = JsonSerializer.Serialize(new { components = expected.EnumerateArray().Select(c => new {
                id = c.GetProperty("Id").GetString(), outcome = unresolved ? "Unresolved" : "Resolved",
                alternatives = c.GetProperty("AlternativeIds").EnumerateArray().Select(id => new { id = id.GetString(), decision = unresolved ? "Defer" : id.GetString() == keep ? "Keep" : "Reject" }),
                intents = c.GetProperty("IntentIds").EnumerateArray().Select(id => new { id = id.GetString(), decision = unresolved ? "Defer" : applied.Contains(id.GetString()) ? "Apply" : "Reject" }) }) });
            if (Fault == "json") text = "not JSON";
        }
        else
        {
            InitialCalls++;
            var result = new TimelineFactReviewResult();
            if (envelope.GetProperty("batch_id").GetInt32() == 0)
                result.Additions.Add(new("Independent", "free", "Requirement", "unaffected"));
            foreach (var group in envelope.GetProperty("pending_extraction_candidates").EnumerateArray()
                .Select(x => x.GetProperty("Candidate").Deserialize<TimelineFactCandidate>()!).GroupBy(x => x.EntityKey))
            {
                var canonical = group.First();
                if (Compact && canonical.Claim.EndsWith('1')) continue; // Considered neutral input, not a disputed operation.
                var modeled = canonical with { SourceQuote = canonical.SourceQuote.Split('|')[0] };
                var target = targets.Single(x => x.EntityKey == modeled.EntityKey);
                var index = result.Additions.Count;
                result.Additions.Add(modeled);
                result.Invalidations.Add(new(target.Id, Compact ? "r" : "Explicit synthetic correction " + modeled.Claim, index));
                result.InvalidationAssessments.Add(TimelineFactContextReconciliationTests.Assessment(target, modeled, "ExplicitSupersession", index));
            }
            if (QuestionsOnly)
            {
                // A genuine first-round question, never a fabricated human answer. The next round proposes competing intent.
                var question = envelope.GetProperty("batch_id").GetInt32() == 0
                    ? new TimelineFactQuestion("Unresolved replacement: " + JsonSerializer.Serialize(new {
                        BatchId = 0, LocalIndex = 1, Addition = result.Additions[1] }) + ". Which alternative should apply?", null) : null;
                result = new() { Questions = question is null ? [] : [question] };
            }
            text = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        var response = JsonSerializer.Serialize(new { id = "offline", model = "gpt-4o-mini", created = 0,
            choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = text } } },
            usage = new { prompt_tokens = 7, completion_tokens = 3, total_tokens = 10 } });
        return new(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
    }
}
