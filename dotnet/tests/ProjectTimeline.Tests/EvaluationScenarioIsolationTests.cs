using ProjectTimeline.Evaluation;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises isolated scenario persistence and verified cleanup through the public store.</summary>
public sealed class EvaluationScenarioIsolationTests : IDisposable
{
    private readonly List<string> roots = [];

    public void Dispose()
    {
        foreach (var root in roots) if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    private async Task<EvaluationTestRun> CreateAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "scenario-isolation-" + Guid.NewGuid().ToString("N"));
        roots.Add(root);
        Directory.CreateDirectory(root);
        foreach (var name in EvaluationTestRun.CorpusFiles.Values)
            await File.WriteAllTextAsync(Path.Combine(root, name), "Number,Question,Category,Type\n1,First,category,scenario\n2,Second,category,scenario\n");
        return await EvaluationTestRun.OpenAsync(root, "test", "search");
    }

    private async Task<EvaluationTestRun> CreateLegacyAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "scenario-isolation-legacy-" + Guid.NewGuid().ToString("N"));
        roots.Add(root);
        Directory.CreateDirectory(root);
        const string csv = "Number,Question,Category,Type\n1,First,category,scenario\n2,Second,category,scenario\n";
        foreach (var name in EvaluationTestRun.CorpusFiles.Values)
            await File.WriteAllTextAsync(Path.Combine(root, name), csv);
        var test = Path.Combine(root, "test");
        var suite = Path.Combine(test, "search");
        Directory.CreateDirectory(suite);
        var corpora = new Dictionary<string, string>();
        foreach (var name in EvaluationTestRun.CorpusFiles.Values)
        {
            File.Copy(Path.Combine(root, name), Path.Combine(test, name));
            corpora[name] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(test, name))));
        }
        foreach (var name in new[] { "human.jsonl", "llm.jsonl", "comparison.jsonl" })
            await File.WriteAllTextAsync(Path.Combine(suite, name), "");
        var empty = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData([]));
        await File.WriteAllTextAsync(Path.Combine(suite, "run.log.json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            Format = "evaluation-test-v1", TestId = "test", Suite = "search", CreatedUtc = DateTimeOffset.UtcNow,
            Corpora = corpora, HumanSha256 = empty, LlmSha256 = empty
        }));
        return await EvaluationTestRun.OpenAsync(root, "test", "search");
    }

    private static EvaluationEntry Entry(int number) => EvaluationEntry.FromText(
        DateTimeOffset.UtcNow, number, "Question", "category", "scenario", JudgeType.Human, "answer");

    [Fact]
    public async Task Old_scenario_handles_cannot_write_into_a_new_generation()
    {
        var aggregate = await CreateAsync();
        var old = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        await old.WriteLogSectionAsync("target-1", new { Status = "Failed" });
        await aggregate.ConsolidateScenarioAsync(1);
        var current = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        var before = await File.ReadAllBytesAsync(current.LogPath);
        await Assert.ThrowsAsync<InvalidDataException>(() => old.WriteLogSectionAsync("target-1", new { Status = "Started" }));
        Assert.Equal(before, await File.ReadAllBytesAsync(current.LogPath));
    }

    [Fact]
    public async Task Unknown_case_numbers_are_rejected_without_creating_a_workspace()
    {
        var aggregate = await CreateAsync();
        var before = Directory.GetFileSystemEntries(aggregate.DirectoryPath).Order().ToArray();
        await Assert.ThrowsAsync<ArgumentException>(() => aggregate.OpenScenarioAsync(99, ["target-99"]));
        Assert.Equal(before, Directory.GetFileSystemEntries(aggregate.DirectoryPath).Order().ToArray());
    }

    [Fact]
    public async Task Phase_keys_cannot_claim_another_scenario()
    {
        var aggregate = await CreateAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => aggregate.OpenScenarioAsync(1, ["target-2"]));
        Assert.False(Directory.Exists(Path.Combine(aggregate.DirectoryPath, ".scenarios")));
    }

    [Fact]
    public async Task Aggregate_write_failure_preserves_case_data_and_does_not_block_another_case()
    {
        if (!OperatingSystem.IsWindows()) return; // The explicit v1 fixture still replaces its held destination.
        var aggregate = await CreateLegacyAsync();
        var first = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        var second = await aggregate.OpenScenarioAsync(2, ["target-2"]);
        await first.PublishCaseAsync(Entry(1));
        using (var held = new FileStream(aggregate.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var failure = await Record.ExceptionAsync(() => aggregate.ConsolidateScenarioAsync(1));
            Assert.True(failure is IOException or UnauthorizedAccessException);
            Assert.Single((await first.ReadAsync()).Entries);
            await second.PublishCaseAsync(Entry(2));
            Assert.Equal(2, Assert.Single((await second.ReadAsync()).Entries).Number);
        }
        await aggregate.ConsolidateScenarioAsync(1);
        await aggregate.ConsolidateScenarioAsync(2);
        Assert.Equal(2, (await aggregate.ReadAsync()).Entries.Count);
    }

    [Fact]
    public async Task Interrupted_cleanup_resumes_without_losing_results_or_human_annotations()
    {
        if (!OperatingSystem.IsWindows()) return;
        var aggregate = await CreateAsync();
        var scenario = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        await scenario.PublishCaseAsync(Entry(1));
        await scenario.WriteLogSectionAsync("target-1", new { Status = "Completed" });
        using (var held = new FileStream(scenario.LlmPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var failure = await Record.ExceptionAsync(() => aggregate.ConsolidateScenarioAsync(1));
            Assert.True(failure is IOException or UnauthorizedAccessException);
            Assert.Single((await aggregate.ReadAsync()).Entries);
        }
        var store = new EvaluationFileStore(aggregate.ComparisonPath);
        await store.EditAnnotationAsync(new HumanRatingEdit(1, EvaluationRating.Bad, "keep"), (await store.ReadAsync()).Version);
        await aggregate.ConsolidateScenarioAsync(1);
        Assert.False(File.Exists(scenario.LogPath));
        var result = Assert.Single((await aggregate.ReadAsync()).Entries);
        Assert.Equal(EvaluationRating.Bad, result.Rating);
        Assert.Equal("keep", result.Explanation);
    }

    [Theory]
    [InlineData("resume")]
    [InlineData("corrupt")]
    [InlineData("unknown")]
    [InlineData("no-marker")]
    public async Task Checkpointed_cleanup_validates_remaining_owned_files_after_interruption(string mode)
    {
        var aggregate = await CreateAsync();
        var child = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        await child.WriteLogSectionAsync("target-1", new { Status = "Completed" });
        await child.PublishCaseAsync(Entry(1));
        var extra = Path.Combine(child.DirectoryPath, "test-injected-unknown");
        await File.WriteAllTextAsync(extra, "foreign");
        Assert.NotNull(await Record.ExceptionAsync(() => aggregate.ConsolidateScenarioAsync(1)));
        var root = Path.GetDirectoryName(child.DirectoryPath)!;
        Assert.True(File.Exists(Path.Combine(root, "closed")));
        File.Delete(extra);
        var store = new EvaluationFileStore(aggregate.ComparisonPath);
        await store.EditAnnotationAsync(new HumanRatingEdit(1, EvaluationRating.Bad, "keep"), (await store.ReadAsync()).Version);
        File.Delete(child.LogPath);
        var records = Directory.GetFiles(Path.Combine(child.DirectoryPath, ".run-state"), "*.json", SearchOption.AllDirectories).Order().ToArray();
        Assert.True(records.Length >= 2);
        File.Delete(records[0]);
        if (mode == "corrupt") await File.AppendAllTextAsync(records[1], " ");
        if (mode == "unknown") await File.WriteAllTextAsync(extra, "foreign");
        if (mode == "no-marker") File.Delete(Path.Combine(root, "closed"));
        var aggregateRecords = Directory.GetFiles(Path.Combine(aggregate.DirectoryPath, ".run-state"), "*.json", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        var before = Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        if (mode == "resume")
        {
            await aggregate.ConsolidateScenarioAsync(1);
            Assert.False(Directory.Exists(root));
            Assert.False(File.Exists(root + ".owner.json"));
            var entry = Assert.Single((await aggregate.ReadAsync()).Entries);
            Assert.Equal(EvaluationRating.Bad, entry.Rating);
            Assert.Equal("keep", entry.Explanation);
            Assert.Equal("Completed", (await aggregate.ReadLogSectionAsync<System.Text.Json.JsonElement>("target-1")).GetProperty("Status").GetString());
            Assert.Equal(aggregateRecords.Keys.Order(), Directory.GetFiles(Path.Combine(aggregate.DirectoryPath, ".run-state"), "*.json", SearchOption.AllDirectories).Order());
            foreach (var item in aggregateRecords) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
            await aggregate.ConsolidateScenarioAsync(1);
        }
        else
        {
            Assert.NotNull(await Record.ExceptionAsync(() => aggregate.ConsolidateScenarioAsync(1)));
            Assert.Equal(before.Keys.Order(), Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order());
            foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
            foreach (var item in aggregateRecords) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
        }
    }

    [Fact]
    public async Task Corrupt_child_journal_prevents_resumed_cleanup_without_mutation()
    {
        if (!OperatingSystem.IsWindows()) return;
        var aggregate = await CreateAsync();
        var scenario = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        await scenario.WriteLogSectionAsync("target-1", new { Status = "Completed" });
        await scenario.PublishCaseAsync(Entry(1));
        using (var held = new FileStream(scenario.LlmPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.NotNull(await Record.ExceptionAsync(() => aggregate.ConsolidateScenarioAsync(1)));
        var journal = Path.Combine(scenario.DirectoryPath, ".run-state");
        var record = Directory.GetFiles(journal, "*.json", SearchOption.AllDirectories).First();
        await File.AppendAllTextAsync(record, " ");
        var root = Path.GetDirectoryName(scenario.DirectoryPath)!;
        var before = Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => aggregate.ConsolidateScenarioAsync(1));
        Assert.Equal(before.Keys.Order(), Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order());
        foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
    }

    [Fact]
    public async Task Ownership_remaining_after_data_directory_cleanup_is_cleaned_on_resume()
    {
        if (!OperatingSystem.IsWindows()) return;
        var aggregate = await CreateAsync();
        var scenario = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        await scenario.PublishCaseAsync(Entry(1));
        await scenario.WriteLogSectionAsync("target-1", new { Status = "Completed" });
        using (var held = new FileStream(scenario.LlmPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.NotNull(await Record.ExceptionAsync(() => aggregate.ConsolidateScenarioAsync(1)));
        var root = Path.GetDirectoryName(scenario.DirectoryPath)!;
        Assert.True(File.Exists(root + ".owner.json"));
        // Simulate a process stop after deleting the owned data directory, before deleting ownership.
        Directory.Delete(root, true);
        await aggregate.ConsolidateScenarioAsync(1);
        Assert.False(File.Exists(root + ".owner.json"));
        Assert.Single((await aggregate.ReadAsync()).Entries);
        var resumed = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        Assert.Equal("Completed", (await resumed.ReadLogSectionAsync<System.Text.Json.JsonElement>("target-1")).GetProperty("Status").GetString());
    }

    [Fact]
    public async Task Modified_ownership_is_rejected_without_deleting_source_results()
    {
        var aggregate = await CreateAsync();
        var scenario = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        await scenario.PublishCaseAsync(Entry(1));
        var ownerPath = Path.GetDirectoryName(scenario.DirectoryPath)! + ".owner.json";
        var owner = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(ownerPath))!;
        owner["PhaseKeys"] = new System.Text.Json.Nodes.JsonArray("target-2");
        await File.WriteAllTextAsync(ownerPath, owner.ToJsonString());
        var before = await File.ReadAllBytesAsync(scenario.HumanPath);
        await Assert.ThrowsAsync<InvalidDataException>(() => aggregate.ConsolidateScenarioAsync(1));
        Assert.Equal(before, await File.ReadAllBytesAsync(scenario.HumanPath));
        Assert.Empty((await aggregate.ReadAsync()).Entries);
    }

    [Fact]
    public async Task Inspection_sees_unconsolidated_attempts_without_creating_or_cleaning_files()
    {
        var aggregate = await CreateAsync();
        var missing = await aggregate.InspectScenarioAsync(2);
        Assert.Empty(missing.Snapshot.Entries);
        Assert.False(Directory.Exists(Path.Combine(aggregate.DirectoryPath, ".scenarios")));
        var scenario = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        await scenario.WriteLogSectionAsync("target-1", new { Status = "Started" });
        await scenario.PublishCaseAsync(Entry(1));
        var before = Directory.GetFiles(aggregate.DirectoryPath, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        var inspection = await aggregate.InspectScenarioAsync(1);
        Assert.Equal(new[] { "target-1" }, inspection.PhaseKeys);
        Assert.Single(inspection.Snapshot.Entries);
        Assert.Equal("Started", inspection.ReadLogSection<System.Text.Json.JsonElement>("target-1").GetProperty("Status").GetString());
        Assert.Equal(before.Keys.Order(), Directory.GetFiles(aggregate.DirectoryPath, "*", SearchOption.AllDirectories).Order());
        foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
    }

    [Fact]
    public async Task Inspection_projects_pending_publication_without_recovering_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        var aggregate = await CreateAsync();
        var scenario = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        using (var held = new FileStream(scenario.HumanPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.NotNull(await Record.ExceptionAsync(() => scenario.PublishCaseWithEvidenceAsync(Entry(1), new { Proof = "saved" })));
        var before = Directory.GetFiles(aggregate.DirectoryPath, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        var inspection = await aggregate.InspectScenarioAsync(1);
        Assert.Single(inspection.Snapshot.Entries);
        Assert.Equal("saved", inspection.ReadLogSection<System.Text.Json.JsonElement>(EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, 1)).GetProperty("Proof").GetString());
        foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
        Assert.Equal(before.Keys.Order(), Directory.GetFiles(aggregate.DirectoryPath, "*", SearchOption.AllDirectories).Order());
    }

    [Fact]
    public async Task Inspection_rejects_changed_ownership_after_consolidation()
    {
        if (!OperatingSystem.IsWindows()) return;
        var aggregate = await CreateAsync();
        var scenario = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        await scenario.PublishCaseAsync(Entry(1));
        using (var held = new FileStream(scenario.LlmPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.NotNull(await Record.ExceptionAsync(() => aggregate.ConsolidateScenarioAsync(1)));
        var path = Path.GetDirectoryName(scenario.DirectoryPath)! + ".owner.json";
        var owner = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        owner["BaseSections"]!["target-1"] = new string('A', 64);
        await File.WriteAllTextAsync(path, owner.ToJsonString());
        var before = await File.ReadAllBytesAsync(path);
        await Assert.ThrowsAsync<InvalidDataException>(() => aggregate.InspectScenarioAsync(1));
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task Inspection_rejects_an_aggregate_phase_cleared_after_child_creation()
    {
        var aggregate = await CreateAsync();
        await aggregate.WriteLogSectionAsync("target-1", new { Status = "Started" });
        await aggregate.OpenScenarioAsync(1, ["target-1"]);
        await aggregate.WriteLogSectionAsync<object?>("target-1", null);
        var before = Directory.GetFiles(aggregate.DirectoryPath, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        await Assert.ThrowsAsync<EvaluationConcurrencyException>(() => aggregate.InspectScenarioAsync(1));
        foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
    }

    [Fact]
    public async Task Path_guard_is_distinguishable_from_recoverable_storage_failure()
    {
        var aggregate = await CreateAsync();
        var child = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        var target = child.DirectoryPath + "-target";
        Directory.Move(child.DirectoryPath, target);
        if (OperatingSystem.IsWindows())
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                $"/c mklink /J \"{child.DirectoryPath}\" \"{target}\"")
                { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            var stdout = await process.StandardOutput.ReadToEndAsync();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, stdout + stderr);
        }
        else Directory.CreateSymbolicLink(child.DirectoryPath, target);
        try
        {
            var error = await Assert.ThrowsAsync<IOException>(() => aggregate.InspectScenarioAsync(1));
            Assert.True(EvaluationTestRun.IsPathGuardFailure(error));
            Assert.False(EvaluationTestRun.IsPathGuardFailure(new IOException("ordinary storage failure")));
            Assert.True(File.Exists(Path.Combine(target, "run.log.json")));
        }
        finally { Directory.Delete(child.DirectoryPath); }
    }

    [Fact]
    public async Task Reparse_journal_is_rejected_before_publication()
    {
        var aggregate = await CreateAsync();
        await aggregate.WriteLogSectionAsync("scope", "original");
        var journal = Path.Combine(aggregate.DirectoryPath, ".run-state");
        var target = journal + "-owned-target";
        Directory.Move(journal, target);
        if (OperatingSystem.IsWindows())
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                $"/c mklink /J \"{journal}\" \"{target}\"")
                { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            var stdout = await process.StandardOutput.ReadToEndAsync();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, stdout + stderr);
        }
        else Directory.CreateSymbolicLink(journal, target);
        try
        {
            var before = Directory.GetFiles(target, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
            var error = await Assert.ThrowsAsync<IOException>(() => aggregate.WriteLogSectionAsync("other", "changed"));
            Assert.True(EvaluationTestRun.IsPathGuardFailure(error));
            Assert.Equal(before.Keys.Order(), Directory.GetFiles(target, "*", SearchOption.AllDirectories).Order());
            foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
        }
        finally
        {
            Directory.Delete(journal);
            Directory.Move(target, journal);
        }
    }

    [Fact]
    public async Task Isolated_cases_do_not_write_the_aggregate_or_each_other()
    {
        var aggregate = await CreateAsync();
        var before = await File.ReadAllBytesAsync(aggregate.LogPath);
        var first = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        var second = await aggregate.OpenScenarioAsync(2, ["target-2"]);
        await first.WriteLogSectionAsync("target-1", new { Status = "Started" });
        await first.PublishCaseAsync(Entry(1));
        Assert.Empty((await second.ReadAsync()).Entries);
        Assert.Empty((await aggregate.ReadAsync()).Entries);
        Assert.Equal(before, await File.ReadAllBytesAsync(aggregate.LogPath));
        Assert.NotEqual(first.LogPath, second.LogPath);
    }

    [Fact]
    public async Task Consolidation_preserves_results_and_attempt_state_before_cleaning_owned_files()
    {
        var aggregate = await CreateAsync();
        var scenario = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        await scenario.WriteLogSectionAsync("target-1", new { Status = "Failed" });
        await scenario.PublishCaseAsync(Entry(1));
        await aggregate.ConsolidateScenarioAsync(1);
        Assert.Single((await aggregate.ReadAsync()).Entries);
        var phase = await aggregate.ReadLogSectionAsync<System.Text.Json.JsonElement>("target-1");
        Assert.Equal("Failed", phase.GetProperty("Status").GetString());
        Assert.False(File.Exists(scenario.LogPath));
        Assert.False(File.Exists(scenario.HumanPath));
        var resumed = await aggregate.OpenScenarioAsync(1, ["target-1"]);
        Assert.Single((await resumed.ReadAsync()).Entries);
        Assert.Equal("Failed", (await resumed.ReadLogSectionAsync<System.Text.Json.JsonElement>("target-1")).GetProperty("Status").GetString());
    }
}
