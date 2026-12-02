using ProjectTimeline.Evaluation;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises managed test runs, immutable captures, and comparison publication.</summary>
public sealed class EvaluationTestRunTests : IDisposable
{
    private readonly List<string> roots = [];

    public void Dispose()
    {
        foreach (var root in roots) if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    /// <summary>Creates an isolated run root with fixture corpora for the supported suites.</summary>
    private string Root()
    {
        var root = Path.Combine(Path.GetTempPath(), "evaluation-test-runs-" + Guid.NewGuid().ToString("N"));
        roots.Add(root);
        Directory.CreateDirectory(root);
        foreach (var name in EvaluationTestRun.CorpusFiles.Values)
            File.WriteAllText(Path.Combine(root, name), "Number,Question\n1,Original\n");
        return root;
    }

    /// <summary>Creates a numbered evaluation response with an optional role and answer override.</summary>
    private static EvaluationEntry Entry(int n, JudgeType role = JudgeType.Human, string answer = "answer") =>
        EvaluationEntry.FromText(DateTimeOffset.UtcNow, n, "Question", "category", "scenario", role, answer,
            rating: role == JudgeType.LLM ? EvaluationRating.Good : null);

    /// <summary>Checks that opening a run freezes its input corpora once and never recopies them.</summary>
    [Fact]
    public async Task FirstOpenFreezesAllCorporaAndReopenNeverCopiesNewSource()
    {
        var root = Root();
        var first = await EvaluationTestRun.OpenAsync(root, "release-1", "search");
        Assert.Equal(Path.Combine(root, "release-1", "search"), first.DirectoryPath);
        Assert.Equal(EvaluationTestRun.CorpusFiles.Count, Directory.GetFiles(Path.Combine(root, "release-1"), "*.csv").Length);
        File.WriteAllText(Path.Combine(root, EvaluationTestRun.CorpusFiles["search"]), "changed");
        var reopened = await EvaluationTestRun.OpenAsync(root, "release-1", "search");
        Assert.Contains("Original", await File.ReadAllTextAsync(reopened.CsvPath));
        Assert.Empty((await reopened.ReadAsync()).Entries);
        Assert.Equal(new[] { "comparison.jsonl", "human.jsonl", "llm.jsonl" },
            Directory.GetFiles(first.DirectoryPath, "*.jsonl").Select(Path.GetFileName).Order().ToArray());
    }

    /// <summary>Rejects invalid run identifiers without changing the run root.</summary>
    [Theory]
    [InlineData("../escape")]
    [InlineData(".")]
    [InlineData("CON")]
    [InlineData("test\n")]
    [InlineData("test/name")]
    [InlineData("test\\name")]
    public async Task InvalidIdentifiersLeaveRootUnchanged(string id)
    {
        var root = Root();
        var before = Directory.GetFileSystemEntries(root).Order().ToArray();
        await Assert.ThrowsAsync<ArgumentException>(() => EvaluationTestRun.OpenAsync(root, id, "search"));
        Assert.Equal(before, Directory.GetFileSystemEntries(root).Order().ToArray());
    }

    /// <summary>Checks incremental publication across independent roles and suites without losing annotations.</summary>
    [Fact]
    public async Task IncrementalRolesAndSuitesStayIndependentAndAnnotationsSurviveRegeneration()
    {
        var root = Root();
        var search = await EvaluationTestRun.OpenAsync(root, "test", "search");
        await search.PublishCaseAsync(Entry(1));
        var store = new EvaluationFileStore(search.ComparisonPath);
        var snapshot = await store.ReadAsync();
        await store.EditAnnotationAsync(new HumanRatingEdit(1, EvaluationRating.Bad, "human note"), snapshot.Version);
        await search.PublishCaseAsync(Entry(1, JudgeType.LLM));
        await search.PublishCaseAsync(Entry(2));
        var human = EvaluationJsonl.DeserializeFile(await File.ReadAllTextAsync(search.HumanPath));
        Assert.Equal(2, human.Count);
        Assert.Equal(EvaluationRating.Bad, human.Single(e => e.Number == 1).Rating);
        Assert.Equal("human note", human.Single(e => e.Number == 1).Explanation);
        File.Delete(search.ComparisonPath); // disposable derived fixture, deliberately simulate lost projection
        Assert.Equal(3, (await store.ReadAsync()).Entries.Count);
        var extraction = await EvaluationTestRun.OpenAsync(root, "test", "extraction");
        await extraction.PublishCaseAsync(Entry(1, answer: "different suite"));
        Assert.Single((await extraction.ReadAsync()).Entries);
        Assert.Equal(3, (await search.ReadAsync()).Entries.Count);
    }

    [Fact]
    public async Task Two_annotations_survive_read_and_reopen_without_losing_prior_rating()
    {
        var root = Root();
        var run = await EvaluationTestRun.OpenAsync(root, "annotations", "search");
        await run.PublishCaseAsync(Entry(1));
        await run.PublishCaseAsync(Entry(2));
        var store = new EvaluationFileStore(run.ComparisonPath);
        var first = await store.EditAnnotationAsync(new HumanRatingEdit(1, EvaluationRating.Bad, "first"), (await store.ReadAsync()).Version);
        var second = await store.EditAnnotationAsync(new HumanRatingEdit(2, EvaluationRating.Good, "second"), first.Version);
        var reopened = await EvaluationTestRun.OpenAsync(root, "annotations", "search");
        var snapshot = await reopened.ReadAsync();
        Assert.Equal(second.Version, snapshot.Version);
        Assert.Equal(EvaluationRating.Bad, snapshot.Entries.Single(entry => entry.Number == 1).Rating);
        Assert.Equal("first", snapshot.Entries.Single(entry => entry.Number == 1).Explanation);
        Assert.Equal(EvaluationRating.Good, snapshot.Entries.Single(entry => entry.Number == 2).Rating);
        Assert.Equal("second", snapshot.Entries.Single(entry => entry.Number == 2).Explanation);
    }

    /// <summary>Checks that a rerun retains completed responses and their annotations.</summary>
    [Fact]
    public async Task RerunCannotReplaceCompletedResponsesOrEraseAnnotations()
    {
        var run = await EvaluationTestRun.OpenAsync(Root(), "test", "search");
        var entry = Entry(1);
        await run.PublishCaseAsync(entry);
        var rated = await new EvaluationFileStore(run.ComparisonPath).EditAnnotationAsync(
            new HumanRatingEdit(1, EvaluationRating.Good, "keep"), (await run.ReadAsync()).Version);
        await run.PublishCaseAsync(entry);
        Assert.Equal(rated.Version, (await run.ReadAsync()).Version);
        var before = await File.ReadAllBytesAsync(run.HumanPath);
        await Assert.ThrowsAsync<EvaluationConcurrencyException>(() => run.PublishCaseAsync(Entry(1, answer: "different")));
        Assert.Equal(before, await File.ReadAllBytesAsync(run.HumanPath));
        Assert.Equal(rated.Version, (await run.ReadAsync()).Version);
    }

    /// <summary>Checks that concurrent roles both publish and that a stale edit cannot change their comparison.</summary>
    [Fact]
    public async Task ConcurrentRolesPreserveBothAndStaleWebEditsHaveNoEffects()
    {
        var root = Root();
        var run = await EvaluationTestRun.OpenAsync(root, "test", "search");
        await run.PublishCaseAsync(Entry(1));
        var stale = await run.ReadAsync();
        var other = await EvaluationTestRun.OpenAsync(root, "test", "search");
        await Task.WhenAll(run.PublishCaseAsync(Entry(2)), other.PublishCaseAsync(Entry(1, JudgeType.LLM)));
        var before = await File.ReadAllBytesAsync(run.HumanPath);
        await Assert.ThrowsAsync<EvaluationConcurrencyException>(() => new EvaluationFileStore(run.ComparisonPath)
            .EditAnnotationAsync(new HumanRatingEdit(1, EvaluationRating.Bad, "stale"), stale.Version));
        Assert.Equal(before, await File.ReadAllBytesAsync(run.HumanPath));
        Assert.Equal(3, (await run.ReadAsync()).Entries.Count);
    }

    /// <summary>Checks that a blocked publication reports the native failure and can recover once the reader closes.</summary>
    [Fact]
    public async Task PublicationReportsNativeFailureAndRecoversAfterOwnedReaderCloses()
    {
        var root = Root();
        var run = await EvaluationTestRun.OpenAsync(root, "held-reader", "extraction");
        var before = await File.ReadAllBytesAsync(run.HumanPath);
        using (var reader = new FileStream(run.HumanPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var failure = await Record.ExceptionAsync(() => run.PublishCaseWithEvidenceAsync(Entry(1), new { Attempt = "held-reader" }));
            if (OperatingSystem.IsWindows())
            {
                Assert.NotNull(failure);
                Assert.True(failure is IOException or UnauthorizedAccessException);
                Assert.Equal("AtomicReplace", failure.Data["Operation"]);
                Assert.Equal("human.jsonl", failure.Data["TargetFile"]);
                Assert.Equal(failure.HResult & 0xffff, failure.Data["NativeCode"]);
                Assert.Equal(before, await File.ReadAllBytesAsync(run.HumanPath));
            }
            else Assert.Null(failure); // Unix permits replacing a name held by an open reader.
        }
        var reopened = await EvaluationTestRun.OpenAsync(root, "held-reader", "extraction");
        Assert.Single((await reopened.ReadAsync()).Entries);
        var evidence = await reopened.ReadLogSectionAsync<System.Text.Json.JsonElement>(EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, 1));
        Assert.Equal("held-reader", evidence.GetProperty("Attempt").GetString());
    }

    /// <summary>Verifies that saved provenance stays bound to the original response.</summary>
    [Fact]
    public async Task CaseProvenanceIsCommittedWithResponseAndCannotBeReassigned()
    {
        var run = await EvaluationTestRun.OpenAsync(Root(), "test", "extraction");
        var entry = Entry(1);
        await run.PublishCaseWithEvidenceAsync(entry, new { Attempt = "first", Digest = "original" });
        var key = EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, 1);
        var evidence = await run.ReadLogSectionAsync<System.Text.Json.JsonElement>(key);
        Assert.Equal("first", evidence.GetProperty("Attempt").GetString());
        var snapshot = await run.ReadAsync();
        await run.PublishCaseWithEvidenceAsync(entry, new { Attempt = "second", Digest = "other" });
        Assert.Equal(snapshot.Version, (await run.ReadAsync()).Version);
        Assert.Equal("first", (await run.ReadLogSectionAsync<System.Text.Json.JsonElement>(key)).GetProperty("Attempt").GetString());
        await Assert.ThrowsAsync<ArgumentException>(() => run.WriteLogSectionAsync(key, new { Attempt = "overwrite" }));
        Assert.Equal("first", (await run.ReadLogSectionAsync<System.Text.Json.JsonElement>(key)).GetProperty("Attempt").GetString());
    }

    /// <summary>Checks that role seals protect source bytes, even when only the text encoding changes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Role_seals_cover_original_bytes_including_encoding(bool utf16)
    {
        var run = await EvaluationTestRun.OpenAsync(Root(), "test", "search");
        await run.PublishCaseAsync(Entry(1));
        var content = await File.ReadAllTextAsync(run.HumanPath);
        var encoding = utf16 ? (System.Text.Encoding)new System.Text.UnicodeEncoding(false, true) : new System.Text.UTF8Encoding(true);
        await File.WriteAllBytesAsync(run.HumanPath, encoding.GetPreamble().Concat(encoding.GetBytes(content)).ToArray());
        var comparison = await File.ReadAllBytesAsync(run.ComparisonPath);
        Assert.NotNull(await Record.ExceptionAsync(() => run.ReadAsync()));
        Assert.Equal(comparison, await File.ReadAllBytesAsync(run.ComparisonPath));
    }

    /// <summary>Checks that managed data can regenerate a comparison whose bytes are not valid UTF-8.</summary>
    [Fact]
    public async Task ComparisonRecoversFromInvalidUtf8()
    {
        var run = await EvaluationTestRun.OpenAsync(Root(), "test", "search");
        var expected = await run.PublishCaseAsync(Entry(1));
        await File.WriteAllBytesAsync(run.ComparisonPath, [0xff]);
        Assert.Equal(expected.Version, (await run.ReadAsync()).Version);
    }

    /// <summary>Requires a managed run to stay protected even when its log is missing.</summary>
    [Fact]
    public async Task MissingLogDoesNotEnableLegacyBatchReplacement()
    {
        var run = await EvaluationTestRun.OpenAsync(Root(), "test", "search");
        await run.PublishCaseAsync(Entry(1));
        var store = new EvaluationFileStore(run.HumanPath);
        var version = (await store.ReadAsync()).Version;
        var before = await File.ReadAllBytesAsync(run.HumanPath);
        File.Delete(run.LogPath);
        Assert.NotNull(await Record.ExceptionAsync(() => store.ReplaceJudgeEntriesAsync(JudgeType.Human, [], version)));
        Assert.Equal(before, await File.ReadAllBytesAsync(run.HumanPath));
    }

    /// <summary>Checks that a corrupted role source cannot alter its peer or replace the last good comparison.</summary>
    [Theory]
    [InlineData("{")]
    [InlineData("")]
    public async Task CorruptPeerSourceDoesNotChangeOtherRoleOrLastGoodComparison(string corrupt)
    {
        var run = await EvaluationTestRun.OpenAsync(Root(), "test", "search");
        await run.PublishCaseAsync(Entry(1, JudgeType.LLM));
        var comparison = await File.ReadAllBytesAsync(run.ComparisonPath);
        var human = await File.ReadAllBytesAsync(run.HumanPath);
        await File.WriteAllTextAsync(run.LlmPath, corrupt);
        Assert.NotNull(await Record.ExceptionAsync(() => run.PublishCaseAsync(Entry(1))));
        Assert.Equal(human, await File.ReadAllBytesAsync(run.HumanPath));
        Assert.Equal(comparison, await File.ReadAllBytesAsync(run.ComparisonPath));
    }

    /// <summary>Requires frozen CSV verification before a suite is opened for the first time.</summary>
    [Fact]
    public async Task FrozenCsvIsVerifiedBeforeItsSuitesFirstOpen()
    {
        var root = Root();
        await EvaluationTestRun.OpenAsync(root, "test", "search");
        await File.WriteAllTextAsync(Path.Combine(root, "test", EvaluationTestRun.CorpusFiles["extraction"]), "changed");
        await Assert.ThrowsAsync<InvalidDataException>(() => EvaluationTestRun.OpenAsync(root, "test", "extraction"));
    }

    /// <summary>Checks that Windows path aliases do not bypass managed storage restrictions.</summary>
    [Fact]
    public async Task WindowsAliasesCannotBypassManagedStorage()
    {
        if (!OperatingSystem.IsWindows()) return;
        var run = await EvaluationTestRun.OpenAsync(Root(), "test", "search");
        await run.PublishCaseAsync(Entry(1));
        var store = new EvaluationFileStore(Path.Combine(run.DirectoryPath.ToUpperInvariant(), "HUMAN.JSONL"));
        var before = await File.ReadAllBytesAsync(run.HumanPath);
        var version = (await run.ReadAsync()).Version;
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReplaceJudgeEntriesAsync(JudgeType.Human, [], version));
        Assert.Equal(before, await File.ReadAllBytesAsync(run.HumanPath));
    }

    /// <summary>Checks that role-file edits refresh the comparison and older batch commands cannot overwrite managed work.</summary>
    [Fact]
    public async Task RoleFileWebEditsAlsoRefreshComparisonAndLegacyBatchCannotEraseManagedWork()
    {
        var run = await EvaluationTestRun.OpenAsync(Root(), "test", "search");
        await run.PublishCaseAsync(Entry(1));
        var role = new EvaluationFileStore(run.HumanPath);
        await role.EditAnnotationAsync(new HumanRatingEdit(1, EvaluationRating.Bad, "role edit"), (await role.ReadAsync()).Version);
        Assert.Equal("role edit", Assert.Single((await run.ReadAsync()).Entries).Explanation);
        var comparison = new EvaluationFileStore(run.ComparisonPath);
        var before = (await comparison.ReadAsync()).Version;
        await Assert.ThrowsAsync<InvalidOperationException>(() => comparison.ReplaceJudgeEntriesAsync(JudgeType.Human, [], before));
        Assert.Equal(before, (await comparison.ReadAsync()).Version);
    }
}
