using ProjectTimeline.Evaluation;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class EvaluationRunJournalTests
{
    [Fact]
    public async Task Logical_metadata_snapshot_is_detached_and_read_only()
    {
        var root = Path.Combine(Path.GetTempPath(), "independent-run-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var name in EvaluationTestRun.CorpusFiles.Values)
                await File.WriteAllTextAsync(Path.Combine(root, name), "Number,Question,Category,Type\n1,First,category,scenario\n");
            var run = await EvaluationTestRun.OpenAsync(root, "test", "search");
            await run.WriteLogSectionAsync("search-scope", new { Scope = "original" });
            var before = Directory.GetFiles(run.DirectoryPath).ToDictionary(path => path, File.ReadAllBytes);
            var snapshot = await run.ReadLogSnapshotAsync();
            Assert.Equal("original", snapshot["search-scope"]!["Scope"]!.GetValue<string>());
            snapshot["search-scope"]!["Scope"] = "changed";
            Assert.Equal("original", (await run.ReadLogSnapshotAsync())["search-scope"]!["Scope"]!.GetValue<string>());
            foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Corrupt_journal_and_cancelled_write_do_not_mutate_results()
    {
        var root = Path.Combine(Path.GetTempPath(), "independent-run-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var name in EvaluationTestRun.CorpusFiles.Values)
                await File.WriteAllTextAsync(Path.Combine(root, name), "Number,Question,Category,Type\n1,First,category,scenario\n");
            var run = await EvaluationTestRun.OpenAsync(root, "test", "search");
            await run.WriteLogSectionAsync("scope", new { Name = "original" });
            var record = Assert.Single(Directory.GetFiles(Path.Combine(run.DirectoryPath, ".run-state"), "*.json", SearchOption.AllDirectories));
            var corrupt = await File.ReadAllTextAsync(record);
            await File.WriteAllTextAsync(record, corrupt.Replace("original", "modified"));
            var before = Directory.GetFiles(run.DirectoryPath, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
            await Assert.ThrowsAsync<InvalidDataException>(() => run.WriteLogSectionAsync("other", 1));
            foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WriteLogSectionAsync("other", 1, cancelled.Token));
            foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unknown_journal_file_or_sequence_gap_rejects_mutation(bool gap)
    {
        var root = Path.Combine(Path.GetTempPath(), "independent-run-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var name in EvaluationTestRun.CorpusFiles.Values)
                await File.WriteAllTextAsync(Path.Combine(root, name), "Number,Question,Category,Type\n1,First,category,scenario\n");
            var run = await EvaluationTestRun.OpenAsync(root, "test", "search");
            await run.WriteLogSectionAsync("scope", "first");
            await run.WriteLogSectionAsync("scope", "second");
            var records = Directory.GetFiles(Path.Combine(run.DirectoryPath, ".run-state"), "*.json", SearchOption.AllDirectories).Order().ToArray();
            if (gap) File.Move(records[0], Path.Combine(Path.GetDirectoryName(records[0])!, "00000000000000000003.json"));
            else await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(records[0])!, "unexpected"), "foreign");
            var before = Directory.GetFiles(run.DirectoryPath, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
            await Assert.ThrowsAsync<InvalidDataException>(() => run.WriteLogSectionAsync("another", 1));
            Assert.Equal(before.Keys.Order(), Directory.GetFiles(run.DirectoryPath, "*", SearchOption.AllDirectories).Order());
            foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Cancelled_owned_temporary_does_not_prevent_scenario_cleanup()
    {
        var root = Path.Combine(Path.GetTempPath(), "independent-run-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var name in EvaluationTestRun.CorpusFiles.Values)
                await File.WriteAllTextAsync(Path.Combine(root, name), "Number,Question,Category,Type\n1,First,category,scenario\n");
            var run = await EvaluationTestRun.OpenAsync(root, "test", "search");
            var child = await run.OpenScenarioAsync(1, ["target-1"]);
            await child.WriteLogSectionAsync("target-1", new { Status = "Started" });
            using var cancel = new CancellationTokenSource();
            var created = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var watcher = new FileSystemWatcher(Path.Combine(child.DirectoryPath, ".run-state", "1"), "*.tmp");
            watcher.Created += (_, _) => { cancel.Cancel(); created.TrySetResult(); };
            watcher.EnableRaisingEvents = true;
            var write = child.WriteLogSectionAsync("target-1", new { Status = new string('x', 32 * 1024 * 1024) }, cancel.Token);
            await created.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);
            Assert.Equal("Started", (await child.ReadLogSectionAsync<System.Text.Json.JsonElement>("target-1")).GetProperty("Status").GetString());
            await run.ConsolidateScenarioAsync(1);
            Assert.False(File.Exists(child.LogPath));
            Assert.Equal("Started", (await run.ReadLogSectionAsync<System.Text.Json.JsonElement>("target-1")).GetProperty("Status").GetString());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Unknown_journal_temporary_blocks_cleanup_without_mutation()
    {
        var root = Path.Combine(Path.GetTempPath(), "independent-run-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var name in EvaluationTestRun.CorpusFiles.Values)
                await File.WriteAllTextAsync(Path.Combine(root, name), "Number,Question,Category,Type\n1,First,category,scenario\n");
            var run = await EvaluationTestRun.OpenAsync(root, "test", "search");
            var child = await run.OpenScenarioAsync(1, ["target-1"]);
            await child.WriteLogSectionAsync("target-1", new { Status = "Started" });
            var foreign = Path.Combine(child.DirectoryPath, ".run-state", "1", "unknown.tmp");
            await File.WriteAllTextAsync(foreign, "foreign");
            var before = Directory.GetFiles(run.DirectoryPath, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
            await Assert.ThrowsAsync<InvalidDataException>(() => run.ConsolidateScenarioAsync(1));
            Assert.Equal(before.Keys.Order(), Directory.GetFiles(run.DirectoryPath, "*", SearchOption.AllDirectories).Order());
            foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Duplicate_global_ordinal_is_rejected_without_mutation()
    {
        var root = Path.Combine(Path.GetTempPath(), "independent-run-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var name in EvaluationTestRun.CorpusFiles.Values)
                await File.WriteAllTextAsync(Path.Combine(root, name), "Number,Question,Category,Type\n1,First,category,scenario\n");
            var run = await EvaluationTestRun.OpenAsync(root, "test", "search");
            await run.WriteLogSectionAsync("scope", "original");
            var journal = Path.Combine(run.DirectoryPath, ".run-state");
            var record = Assert.Single(Directory.GetFiles(journal, "*.json", SearchOption.AllDirectories));
            var otherOwner = Path.Combine(journal, "1");
            Directory.CreateDirectory(otherOwner);
            File.Copy(record, Path.Combine(otherOwner, Path.GetFileName(record)));
            var before = Directory.GetFiles(run.DirectoryPath, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
            await Assert.ThrowsAsync<InvalidDataException>(() => run.WriteLogSectionAsync("another", 1));
            Assert.Equal(before.Keys.Order(), Directory.GetFiles(run.DirectoryPath, "*", SearchOption.AllDirectories).Order());
            foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pending_publication_recovers_before_or_after_role_bytes_are_visible(bool roleAlreadyPublished)
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "independent-run-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var name in EvaluationTestRun.CorpusFiles.Values)
                await File.WriteAllTextAsync(Path.Combine(root, name), "Number,Question,Category,Type\n1,First,category,scenario\n");
            var run = await EvaluationTestRun.OpenAsync(root, "test", "search");
            var entry = EvaluationEntry.FromText(DateTimeOffset.UtcNow, 1, "First", "category", "scenario", JudgeType.Human, "answer");
            using (var held = new FileStream(run.HumanPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                Assert.NotNull(await Record.ExceptionAsync(() => run.PublishCaseWithEvidenceAsync(entry, new { Proof = "saved" })));
            var before = Directory.GetFiles(run.DirectoryPath, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
            var pending = (await run.ReadLogSnapshotAsync())["Pending"]!;
            Assert.Equal(before.Keys.Order(), Directory.GetFiles(run.DirectoryPath, "*", SearchOption.AllDirectories).Order());
            foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
            if (roleAlreadyPublished) await File.WriteAllTextAsync(run.HumanPath, pending["Content"]!.GetValue<string>());
            var reopened = await EvaluationTestRun.OpenAsync(root, "test", "search");
            Assert.Single((await reopened.ReadAsync()).Entries);
            Assert.Equal("saved", (await reopened.ReadLogSectionAsync<System.Text.Json.JsonElement>(EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, 1))).GetProperty("Proof").GetString());
            Assert.Null((await reopened.ReadLogSnapshotAsync())["Pending"]);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task New_run_manifest_stays_unchanged_across_scenario_consolidation()
    {
        var root = Path.Combine(Path.GetTempPath(), "independent-run-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var name in EvaluationTestRun.CorpusFiles.Values)
                await File.WriteAllTextAsync(Path.Combine(root, name), "Number,Question,Category,Type\n1,First,category,scenario\n2,Second,category,scenario\n");
            var run = await EvaluationTestRun.OpenAsync(root, "test", "search");
            var original = await File.ReadAllBytesAsync(run.LogPath);
            using var manifest = new FileStream(run.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var first = await run.OpenScenarioAsync(1, ["target-1"]);
            var second = await run.OpenScenarioAsync(2, ["target-2"]);
            await first.WriteLogSectionAsync("target-1", new { Status = "Completed" });
            await first.PublishCaseAsync(EvaluationEntry.FromText(DateTimeOffset.UtcNow, 1, "First", "category", "scenario", JudgeType.Human, "answer"));
            await second.WriteLogSectionAsync("target-2", new { Status = "Completed" });
            await second.PublishCaseAsync(EvaluationEntry.FromText(DateTimeOffset.UtcNow, 2, "Second", "category", "scenario", JudgeType.Human, "answer"));
            await run.ConsolidateScenarioAsync(1);
            var records = Directory.GetFiles(Path.Combine(run.DirectoryPath, ".run-state"), "*.json", SearchOption.AllDirectories)
                .ToDictionary(path => path, File.ReadAllBytes);
            Assert.NotEmpty(records);
            Assert.NotEmpty(Directory.GetFiles(Path.Combine(run.DirectoryPath, ".run-state", "1"), "*.json"));
            var other = await EvaluationTestRun.OpenAsync(root, "test", "search");
            await other.ConsolidateScenarioAsync(2);
            foreach (var record in records) Assert.Equal(record.Value, await File.ReadAllBytesAsync(record.Key));
            Assert.Equal(original, await File.ReadAllBytesAsync(run.LogPath));
            var reopened = await EvaluationTestRun.OpenAsync(root, "test", "search");
            Assert.Equal(2, (await reopened.ReadAsync()).Entries.Count);
            Assert.Equal("Completed", (await reopened.ReadLogSectionAsync<System.Text.Json.JsonElement>("target-1")).GetProperty("Status").GetString());
            Assert.False(File.Exists(first.LogPath));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
