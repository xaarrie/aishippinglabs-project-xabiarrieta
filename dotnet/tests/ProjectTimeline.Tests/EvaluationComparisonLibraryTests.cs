using System.Text.Json;
using ProjectTimeline.Evaluation;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class EvaluationComparisonLibraryTests
{
    private static readonly DateTimeOffset Date = new(2026, 11, 2, 14, 30, 15, TimeSpan.FromHours(2));

    private static EvaluationEntry Entry(int number = 1, JudgeType judge = JudgeType.LLM,
        EvaluationRating? rating = EvaluationRating.Bad, EvaluationRating? correction = null) =>
        EvaluationEntry.FromText(Date, number, "Question?", "search", "happy_path", judge,
            "Answer\n日本語", rating, correction, "original");

    [Fact]
    public void TypedAndTextResponsesRoundTripWithCanonicalUtcDateAndDistinctTypes()
    {
        var typed = EvaluationEntry.FromResponse(Date, 7, "Q", "C", "scenario", JudgeType.Human,
            new { Claims = new[] { new { Type = "fact", Count = 2 } } });
        var json = EvaluationJsonl.Serialize(typed);
        Assert.Contains("\"Date\":\"20261102-12:30:15\"", json);
        var restored = EvaluationJsonl.Deserialize(json);
        Assert.Equal(TimeSpan.Zero, restored.Date.Offset);
        Assert.Equal("scenario", restored.ScenarioType);
        Assert.Equal("fact", restored.Response.GetProperty("Claims")[0].GetProperty("Type").GetString());
        Assert.Null(restored.Rating);
        Assert.Null(restored.Correction);
        Assert.Equal(json, EvaluationJsonl.Serialize(restored));
        var text = EvaluationJsonl.Deserialize(EvaluationJsonl.Serialize(Entry()));
        Assert.Equal("Answer\n日本語", text.Response.GetProperty("Text").GetString());
        Assert.False(text.Response.TryGetProperty("text", out _));
    }

    [Fact]
    public void ResponseIsDetachedFromCallerDocument()
    {
        EvaluationEntry entry;
        using (var document = JsonDocument.Parse("{\"Nested\":[1,true,null]}"))
            entry = new(Date, 1, "Q", "C", "S", null, null, "", JudgeType.Human, document.RootElement);
        Assert.Equal(1, entry.Response.GetProperty("Nested")[0].GetInt32());
        Assert.Contains("Nested", EvaluationJsonl.Serialize(entry));
    }

    [Theory]
    [InlineData("\"Date\":\"20261102-12:30:15\"", "\"Date\":\"20260230-12:30:15\"")]
    [InlineData("\"Date\":\"20261102-12:30:15\"", "\"Date\":\"2026-11-02T12:30:15Z\"")]
    [InlineData("\"Rating\":\"Bad\"", "\"Rating\":\"bad\"")]
    [InlineData("\"Rating\":\"Bad\"", "\"Rating\":1")]
    [InlineData("\"Correction\":null", "\"Correction\":\"Unknown\"")]
    [InlineData("\"JudgeType\":\"LLM\"", "\"JudgeType\":\"Robot\"")]
    [InlineData("\"Number\":1", "\"Number\":0")]
    [InlineData("\"Number\":1", "\"Number\":1.5")]
    [InlineData("\"Number\":1", "\"Number\":2147483648")]
    [InlineData("\"Number\":1", "\"Number\":1,\"Extra\":false")]
    [InlineData("\"Number\":1", "\"Number\":1,\"Number\":2")]
    [InlineData("\"ScenarioType\":\"happy_path\"", "\"Type\":\"happy_path\"")]
    [InlineData("\"Explanation\":\"original\"", "\"Explanation\":null")]
    public void InvalidRootIsRejected(string original, string replacement)
    {
        var json = EvaluationJsonl.Serialize(Entry());
        Assert.Contains(original, json);
        Assert.Throws<FormatException>(() => EvaluationJsonl.Deserialize(json.Replace(original, replacement)));
    }

    [Fact]
    public void MissingFieldsAndInvalidHumanCorrectionAreRejectedAndEmptyRatingsNormalize()
    {
        var json = EvaluationJsonl.Serialize(Entry());
        Assert.Throws<FormatException>(() => EvaluationJsonl.Deserialize(json.Replace("\"Correction\":null,", "")));
        var empty = EvaluationJsonl.Deserialize(json.Replace("\"Rating\":\"Bad\"", "\"Rating\":\"\""));
        Assert.Null(empty.Rating);
        Assert.Throws<ArgumentException>(() => Entry(judge: JudgeType.Human, correction: EvaluationRating.Good));
        Assert.Throws<ArgumentException>(() => new EvaluationEntry(Date, 1, "Q", "C", "S", null,
            null, "", JudgeType.LLM, default));
        Assert.Throws<ArgumentException>(() => Entry(judge: (JudgeType)42));
        Assert.Throws<ArgumentException>(() => Entry(rating: (EvaluationRating)42));
    }

    [Fact]
    public void JsonlAllowsBothRolesButRejectsDuplicateIdentity()
    {
        var entries = new[] { Entry(), Entry(judge: JudgeType.Human) };
        var jsonl = EvaluationJsonl.SerializeFile(entries);
        Assert.Equal(2, EvaluationJsonl.DeserializeFile(jsonl).Count);
        Assert.Throws<ArgumentException>(() => EvaluationJsonl.SerializeFile([Entry(), Entry()]));
        var line = EvaluationJsonl.Serialize(Entry());
        Assert.Throws<FormatException>(() => EvaluationJsonl.DeserializeFile(line + "\n" + line));
    }

    [Fact]
    public async Task RoleReplacementResetsHumanAndPreservesLlmAndEmptyBatchOnlyRemovesSelectedRole()
    {
        var store = NewStore();
        var start = await store.ReadAsync();
        var llm = Entry(correction: EvaluationRating.Good);
        var first = await store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [llm], start.Version);
        var second = await store.ReplaceJudgeEntriesAsync(JudgeType.Human,
            [Entry(judge: JudgeType.Human, rating: EvaluationRating.Good)], first.Version);
        Assert.Equal(2, second.Entries.Count);
        Assert.Null(second.Entries.Single(e => e.JudgeType == JudgeType.Human).Rating);
        Assert.Equal(EvaluationJsonl.Serialize(llm), EvaluationJsonl.Serialize(second.Entries.Single(e => e.JudgeType == JudgeType.LLM)));
        var rated = await store.EditAnnotationAsync(new HumanRatingEdit(1, EvaluationRating.Bad, "reviewed"), second.Version);
        Assert.Equal(EvaluationRating.Bad, rated.Entries.Single(e => e.JudgeType == JudgeType.Human).Rating);
        var reset = await store.ReplaceJudgeEntriesAsync(JudgeType.Human,
            [Entry(judge: JudgeType.Human)], rated.Version);
        Assert.Null(reset.Entries.Single(e => e.JudgeType == JudgeType.Human).Rating);
        Assert.Null(reset.Entries.Single(e => e.JudgeType == JudgeType.Human).Correction);
        var removed = await store.ReplaceJudgeEntriesAsync(JudgeType.Human, [], reset.Version);
        Assert.Equal(JudgeType.LLM, Assert.Single(removed.Entries).JudgeType);
        Assert.Equal(removed.Version, (await store.ReadAsync()).Version);
    }

    [Fact]
    public async Task TypedAnnotationChangesOnlyPermittedFields()
    {
        var store = NewStore();
        var initial = await store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [Entry()], (await store.ReadAsync()).Version);
        var changed = await store.EditAnnotationAsync(new LlmCorrectionEdit(1, EvaluationRating.Good, "disagree"), initial.Version);
        var entry = Assert.Single(changed.Entries);
        Assert.Equal(EvaluationRating.Bad, entry.Rating);
        Assert.Equal(EvaluationRating.Good, entry.Correction);
        Assert.Equal("disagree", entry.Explanation);
        Assert.Equal(Entry().Response.GetRawText(), entry.Response.GetRawText());
        Assert.Equal(Entry().Number, entry.Number);
        Assert.Equal(Entry().Question, entry.Question);
        Assert.Equal(Entry().Date.ToUniversalTime(), entry.Date);
        var cleared = await store.EditAnnotationAsync(new LlmCorrectionEdit(1, null, ""), changed.Version);
        Assert.Null(Assert.Single(cleared.Entries).Correction);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => store.EditAnnotationAsync(new HumanRatingEdit(1, null, ""), cleared.Version));
    }

    [Fact]
    public async Task MixedDuplicateInvalidAndStaleWritesLeaveSourceBytesUnchanged()
    {
        var (store, path) = NewStoreWithPath();
        var snapshot = await store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [Entry()], (await store.ReadAsync()).Version);
        var before = await File.ReadAllBytesAsync(path);
        await Assert.ThrowsAsync<ArgumentException>(() => store.ReplaceJudgeEntriesAsync(JudgeType.Human, [Entry()], snapshot.Version));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [Entry(), Entry()], snapshot.Version));
        await Assert.ThrowsAsync<ArgumentException>(() => store.EditAnnotationAsync(new LlmCorrectionEdit(1, (EvaluationRating)42, ""), snapshot.Version));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [], ""));
        await Assert.ThrowsAsync<EvaluationConcurrencyException>(() => store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [], "stale"));
        await Assert.ThrowsAsync<EvaluationConcurrencyException>(() => store.EditAnnotationAsync(new LlmCorrectionEdit(1, null, ""), "stale"));
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task ExternalEditsAndSimultaneousWritersCannotSilentlyOverwrite()
    {
        var (store, path) = NewStoreWithPath();
        var snapshot = await store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [Entry()], (await store.ReadAsync()).Version);
        await File.AppendAllTextAsync(path, "\n"); // Even a formatting-only external edit changes the version.
        var external = await File.ReadAllBytesAsync(path);
        await Assert.ThrowsAsync<EvaluationConcurrencyException>(() => store.EditAnnotationAsync(new LlmCorrectionEdit(1, null, "stale"), snapshot.Version));
        Assert.Equal(external, await File.ReadAllBytesAsync(path));
        var fresh = await store.ReadAsync();
        var competitor = new EvaluationFileStore(path);
        async Task<bool> TryEdit(EvaluationFileStore writer, string explanation)
        {
            try
            {
                await writer.EditAnnotationAsync(new LlmCorrectionEdit(1, null, explanation), fresh.Version);
                return true;
            }
            catch (EvaluationConcurrencyException) { return false; }
        }
        var results = await Task.WhenAll(TryEdit(store, "one"), TryEdit(competitor, "two"));
        Assert.Single(results, result => result);
        Assert.Single((await store.ReadAsync()).Entries);
    }

    [Fact]
    public async Task CooperativeLockWaitIsCancellableWithoutChangingSource()
    {
        var (store, path) = NewStoreWithPath();
        var snapshot = await store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [Entry()], (await store.ReadAsync()).Version);
        var before = await File.ReadAllBytesAsync(path);
        using var held = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.EditAnnotationAsync(
            new LlmCorrectionEdit(1, null, "cancelled"), snapshot.Version, cancellation.Token));
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public void MetricsUseOnlyPairedOriginalRatingsWithBadPositive()
    {
        EvaluationEntry[] entries = [
            Entry(1, JudgeType.Human, EvaluationRating.Bad), Entry(1, rating: EvaluationRating.Bad),
            Entry(2, JudgeType.Human, EvaluationRating.Good), Entry(2, rating: EvaluationRating.Good),
            Entry(3, JudgeType.Human, EvaluationRating.Good), Entry(3, rating: EvaluationRating.Bad, correction: EvaluationRating.Good),
            Entry(4, JudgeType.Human, EvaluationRating.Bad), Entry(4, rating: EvaluationRating.Good, correction: EvaluationRating.Bad),
            Entry(5, JudgeType.Human, null), Entry(5), Entry(6, JudgeType.Human), Entry(7)
        ];
        var metrics = EvaluationMetrics.Calculate(entries);
        Assert.Equal(4, metrics.PairCount);
        Assert.Equal(1, metrics.TruePositive);
        Assert.Equal(1, metrics.TrueNegative);
        Assert.Equal(1, metrics.FalsePositive);
        Assert.Equal(1, metrics.FalseNegative);
        Assert.Equal(0.5, metrics.Accuracy);
        Assert.Equal(0.5, metrics.Precision);
        Assert.Equal(0.5, metrics.Recall);
    }

    [Fact]
    public void EmptyAndZeroDenominatorMetricsAreNullAndDuplicateInputIsRejected()
    {
        foreach (EvaluationEntry[] entries in new[] { Array.Empty<EvaluationEntry>(), [Entry()], [Entry(judge: JudgeType.Human, rating: null), Entry()] })
        {
            var metrics = EvaluationMetrics.Calculate(entries);
            Assert.Equal(0, metrics.PairCount);
            Assert.Null(metrics.Accuracy);
            Assert.Null(metrics.Precision);
            Assert.Null(metrics.Recall);
        }
        var good = EvaluationMetrics.Calculate([Entry(judge: JudgeType.Human, rating: EvaluationRating.Good), Entry(rating: EvaluationRating.Good)]);
        Assert.Equal(1, good.Accuracy);
        Assert.Null(good.Precision);
        Assert.Null(good.Recall);
        Assert.Throws<ArgumentException>(() => EvaluationMetrics.Calculate([Entry(), Entry()]));
    }

    [Fact]
    public async Task MissingAndEmptyFilesHaveDifferentVersionsAndMalformedFilesAreNeverReplaced()
    {
        var (store, path) = NewStoreWithPath();
        var absent = await store.ReadAsync();
        var empty = await store.ReplaceJudgeEntriesAsync(JudgeType.Human, [], absent.Version);
        Assert.NotEqual(absent.Version, empty.Version);
        Assert.Empty(await File.ReadAllBytesAsync(path));
        await Assert.ThrowsAsync<EvaluationConcurrencyException>(() => store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [Entry()], absent.Version));
        var malformed = System.Text.Encoding.UTF8.GetBytes("{not-json}\n");
        await File.WriteAllBytesAsync(path, malformed);
        await Assert.ThrowsAsync<FormatException>(() => store.ReadAsync());
        var version = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(malformed));
        await Assert.ThrowsAsync<FormatException>(() => store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [Entry()], version));
        Assert.Equal(malformed, await File.ReadAllBytesAsync(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
        await File.WriteAllBytesAsync(path, [0xff]);
        await Assert.ThrowsAsync<FormatException>(() => store.ReadAsync());
    }

    [Fact]
    public async Task PrecancelledWritesDoNotCreateASourceOrTempFile()
    {
        var (store, path) = NewStoreWithPath();
        var snapshot = await store.ReadAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ReplaceJudgeEntriesAsync(
            JudgeType.LLM, [Entry()], snapshot.Version, cancellation.Token));
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    [Fact]
    public void MetricsDoNotSwapTruthAndPredictionAndHandleEachZeroDenominatorIndependently()
    {
        var falseNegative = EvaluationMetrics.Calculate([
            Entry(judge: JudgeType.Human, rating: EvaluationRating.Bad), Entry(rating: EvaluationRating.Good)]);
        Assert.Equal(1, falseNegative.FalseNegative);
        Assert.Equal(0, falseNegative.FalsePositive);
        Assert.Equal(0, falseNegative.Accuracy);
        Assert.Null(falseNegative.Precision);
        Assert.Equal(0, falseNegative.Recall);
        var falsePositive = EvaluationMetrics.Calculate([
            Entry(judge: JudgeType.Human, rating: EvaluationRating.Good), Entry(rating: EvaluationRating.Bad)]);
        Assert.Equal(1, falsePositive.FalsePositive);
        Assert.Equal(0, falsePositive.Precision);
        Assert.Null(falsePositive.Recall);
    }

    [Fact]
    public void DefinedNullResponseAndSecondPrecisionAreSupportedButMalformedJsonIsNot()
    {
        var entry = EvaluationEntry.FromResponse<object?>(Date.AddMilliseconds(123), 1, "Q", "C", "S", JudgeType.LLM, null);
        Assert.Equal(JsonValueKind.Null, entry.Response.ValueKind);
        Assert.Equal(0, entry.Date.Ticks % TimeSpan.TicksPerSecond);
        Assert.Equal(JsonValueKind.Null, EvaluationJsonl.Deserialize(EvaluationJsonl.Serialize(entry)).Response.ValueKind);
        Assert.Throws<FormatException>(() => EvaluationJsonl.Deserialize("[]"));
        Assert.Throws<FormatException>(() => EvaluationJsonl.Deserialize("{broken"));
        Assert.Throws<ArgumentException>(() => Entry(number: -1));
        Assert.Throws<ArgumentException>(() => Entry(correction: (EvaluationRating)99));
    }

    private static EvaluationFileStore NewStore() => NewStoreWithPath().Store;

    private static (EvaluationFileStore Store, string Path) NewStoreWithPath()
    {
        // Keep all generated fixtures inside the expressly allowed new project surface.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "ProjectTimeline.sln"))) root = root.Parent;
        var directory = Path.Combine(root!.FullName, "src", "ProjectTimeline.Evaluation", "bin", "test-data", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "suite.jsonl");
        return (new EvaluationFileStore(path), path);
    }
}
