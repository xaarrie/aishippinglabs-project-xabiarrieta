using System.Reflection;
using ProjectTimeline.JudgeTestRunner;
using ProjectTimeline.JudgeTestRunner.Additional;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.Judges.Comparison;
using ProjectTimeline.Judges.Reconciliation;
using ProjectTimeline.Judges.IsolatedReconciliation;
using ProjectTimeline.Judges.GuidedPair;
using System.Text.Json;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Offline checks for managed-suite preflight before paid work or publication.</summary>
public sealed class AdditionalJudgeManagedTests
{
    [Theory]
    [InlineData("reconciliation", false)]
    [InlineData("isolated-reconciliation", false)]
    [InlineData("regeneration", false)]
    [InlineData("guided-pair", false)]
    [InlineData("reconciliation", true)]
    public async Task CapturesAndJudgesOnceAndResumes(string suite, bool failJudge)
    {
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles[suite]);
        Assert.NotNull(repo);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values)
                File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            var targetCalls = 0;
            var judgeCalls = 0;
            async Task<ComparisonRequest> Target(EvaluationScenario row, CancellationToken ct)
            {
                targetCalls++;
                var type = typeof(AdditionalJudgeComparisonTests).GetNestedType("OfflineHandler", BindingFlags.NonPublic)!;
                var handler = (HttpMessageHandler)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, [suite], null)!;
                var client = new CustomOpenAIClient("fake-offline-credential", new HttpClient(handler));
                var input = row.Input!.Value;
                return suite switch
                {
                    "reconciliation" => AdditionalComparisonInput.Create(row.Question, row.Expected!.Value, await ReconciliationAdapter.CaptureAsync(input.Deserialize<ReconciliationRequest>(JsonSerializerOptions.Web)!, client, ct)),
                    "isolated-reconciliation" => AdditionalComparisonInput.Create(row.Question, row.Expected!.Value, await IsolatedReconciliationAdapter.CaptureAsync(input, client, ct)),
                    "regeneration" => AdditionalComparisonInput.Create(row.Question, row.Expected!.Value, await RegenerationAdapter.CaptureAsync(input.GetProperty("request").Deserialize<RegenerationRequest>(JsonSerializerOptions.Web)!, client, ct), input),
                    _ => AdditionalComparisonInput.Create(row.Question, row.Expected!.Value, await GuidedPairAdapter.CaptureAsync(input.Deserialize<GuidedPairRequest>(JsonSerializerOptions.Web)!, client, ct))
                };
            }
            Task<ComparisonJudgment> Judge(ComparisonRequest request, CancellationToken ct)
            {
                judgeCalls++;
                Assert.True(ComparisonJudge.IsValidAdditional(request));
                if (failJudge) throw new InvalidOperationException("synthetic judge failure");
                return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Reviewed evidence."));
            }
            var output = new StringWriter();
            var error = new StringWriter();
            Assert.Equal(failJudge ? 2 : 0, await AdditionalManagedRunner.RunAsync(root, "test", suite, output, error, Target, Judge));
            Assert.Equal(3, targetCalls);
            Assert.Equal(3, judgeCalls);
            var run = await EvaluationTestRun.OpenAsync(root, "test", suite);
            var entries = (await run.ReadAsync()).Entries;
            Assert.Equal(failJudge ? 3 : 6, entries.Count);
            if (failJudge)
            {
                Assert.All(entries, entry => { Assert.Equal(JudgeType.Human, entry.JudgeType); Assert.Null(entry.Rating); });
                Assert.Equal(2, await AdditionalManagedRunner.RunAsync(root, "test", suite, new StringWriter(), new StringWriter(), Target, Judge));
                Assert.Equal(3, targetCalls);
                Assert.Equal(3, judgeCalls);
                return;
            }
            foreach (var human in entries.Where(e => e.JudgeType == JudgeType.Human))
            {
                Assert.Null(human.Rating);
                var llm = entries.Single(e => e.Number == human.Number && e.JudgeType == JudgeType.LLM);
                Assert.True(JsonElement.DeepEquals(human.Response, llm.Response));
                Assert.NotNull(await run.ReadLogSectionAsync<JsonElement?>(EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, human.Number)));
            }
            Assert.Equal(0, await AdditionalManagedRunner.RunAsync(root, "test", suite, new StringWriter(), new StringWriter(), Target, Judge));
            Assert.Equal(3, targetCalls);
            Assert.Equal(3, judgeCalls);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task FailedAttemptsAreNotRepeated()
    {
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles["reconciliation"]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values)
                File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            var calls = 0;
            Task<ComparisonRequest> Target(EvaluationScenario _, CancellationToken __) { calls++; throw new InvalidOperationException(); }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) => throw new InvalidOperationException();
            Assert.Equal(2, await AdditionalManagedRunner.RunAsync(root, "test", "reconciliation", new StringWriter(), new StringWriter(), Target, Judge));
            Assert.Equal(3, calls);
            Assert.Equal(2, await AdditionalManagedRunner.RunAsync(root, "test", "reconciliation", new StringWriter(), new StringWriter(), Target, Judge));
            Assert.Equal(3, calls);
            var run = await EvaluationTestRun.OpenAsync(root, "test", "reconciliation");
            Assert.Empty((await run.ReadAsync()).Entries);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task AbsentFrozenSuiteDoesNotCallProvidersOrMutateRun()
    {
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles["search"]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var suite in new[] { "search", "extraction", "verification" })
            {
                var file = EvaluationTestRun.CorpusFiles[suite];
                File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            }
            await EvaluationTestRun.OpenAsync(root, "test", "search");
            var runPath = Path.Combine(root, "test");
            var before = Directory.GetFiles(runPath, "*", SearchOption.AllDirectories).ToDictionary(x => x, File.ReadAllBytes);
            var calls = 0;
            Task<ComparisonRequest> Target(EvaluationScenario _, CancellationToken __) { calls++; throw new InvalidOperationException(); }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) { calls++; throw new InvalidOperationException(); }
            await Assert.ThrowsAsync<InvalidDataException>(() => AdditionalManagedRunner.RunAsync(root, "test", "reconciliation", new StringWriter(), new StringWriter(), Target, Judge));
            Assert.Equal(0, calls);
            var after = Directory.GetFiles(runPath, "*", SearchOption.AllDirectories).ToDictionary(x => x, File.ReadAllBytes);
            Assert.Equal(before.Keys.Order(), after.Keys.Order());
            foreach (var item in before) Assert.Equal(item.Value, after[item.Key]);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task MissingCredentialsRejectBeforeCreatingSnapshot()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var type = typeof(JudgeTestRunnerCommand).Assembly.GetType("ProjectTimeline.JudgeTestRunner.Additional.AdditionalSuiteCommand");
            Assert.NotNull(type);
            var method = type!.GetMethod("RunAsync", BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(method);
            var output = new StringWriter();
            var error = new StringWriter();
            Func<string, string?> environment = _ => null;
            var result = (Task<int>)method!.Invoke(null, ["reconciliation", "test", root, output, error, environment, CancellationToken.None])!;
            Assert.Equal(2, await result);
            Assert.Empty(Directory.GetFileSystemEntries(root));
            Assert.Equal("", output.ToString());
            Assert.Contains("Missing", error.ToString());
        }
        finally { Directory.Delete(root, true); }
    }
}
