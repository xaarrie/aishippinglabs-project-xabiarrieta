using System.Security.Cryptography;
using System.Text;

namespace ProjectTimeline.Evaluation;

public sealed record EvaluationSnapshot(string Version, IReadOnlyList<EvaluationEntry> Entries);
public sealed class EvaluationConcurrencyException(string message) : IOException(message);
public abstract record EvaluationAnnotationEdit(int Number, string Explanation);
public sealed record HumanRatingEdit(int Number, EvaluationRating? Rating, string Explanation)
    : EvaluationAnnotationEdit(Number, Explanation);
public sealed record LlmCorrectionEdit(int Number, EvaluationRating? Correction, string Explanation)
    : EvaluationAnnotationEdit(Number, Explanation);

/// <summary>
/// Version-checked edits of one JSONL file. All cooperating processes must use the same canonical
/// path and retain its sidecar lock file. No unconditional write operation is exposed.
/// </summary>
public sealed class EvaluationFileStore
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly string path;

    public EvaluationFileStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        this.path = Path.GetFullPath(path);
    }

    public async Task<EvaluationSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (EvaluationTestRun.ForFile(path) is { } run)
            return await run.ReadFileAsync(path, cancellationToken);
        await using var held = await AcquireLockAsync(cancellationToken);
        return Snapshot(await ReadContentAsync(cancellationToken));
    }

    public Task<EvaluationSnapshot> ReplaceJudgeEntriesAsync(JudgeType judgeType,
        IEnumerable<EvaluationEntry> entries, string expectedVersion, CancellationToken cancellationToken = default)
    {
        if (EvaluationTestRun.ForFile(path) != null)
            throw new InvalidOperationException("Managed test runs publish completed cases incrementally; batch replacement is not supported.");
        if (!Enum.IsDefined(judgeType)) throw new ArgumentException("Unknown judge type.", nameof(judgeType));
        var batch = EvaluationEntry.MaterializeUnique(entries);
        if (batch.Any(entry => entry.JudgeType != judgeType))
            throw new ArgumentException("Every replacement entry must belong to the selected judge.", nameof(entries));
        // Reset even when the caller passed previously rated Human entries.
        if (judgeType == JudgeType.Human)
            batch = batch.Select(entry => entry.WithAnnotations(null, null, entry.Explanation)).ToArray();
        return UpdateAsync(expectedVersion, current => current.Where(entry => entry.JudgeType != judgeType)
            .Concat(batch).ToArray(), cancellationToken);
    }

    public Task<EvaluationSnapshot> EditAnnotationAsync(EvaluationAnnotationEdit edit,
        string expectedVersion, CancellationToken cancellationToken = default)
    {
        if (EvaluationTestRun.ForFile(path) is { } run)
            return run.EditAnnotationAsync(path, edit, expectedVersion, cancellationToken);
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(edit.Explanation);
        if (edit.Number <= 0) throw new ArgumentException("Number must be positive.", nameof(edit));
        var judge = edit switch
        {
            HumanRatingEdit human => ValidateEdit(human.Rating, JudgeType.Human),
            LlmCorrectionEdit llm => ValidateEdit(llm.Correction, JudgeType.LLM),
            _ => throw new ArgumentException("Unknown annotation edit type.", nameof(edit))
        };
        return UpdateAsync(expectedVersion, current =>
        {
            var result = current.ToArray();
            var index = Array.FindIndex(result, entry => entry.Number == edit.Number && entry.JudgeType == judge);
            if (index < 0) throw new KeyNotFoundException($"No entry ({edit.Number}, {judge}).");
            var original = result[index];
            result[index] = edit switch
            {
                HumanRatingEdit human => original.WithAnnotations(human.Rating, null, human.Explanation),
                LlmCorrectionEdit llm => original.WithAnnotations(original.Rating, llm.Correction, llm.Explanation),
                _ => throw new ArgumentException("Unknown annotation edit type.", nameof(edit))
            };
            return result;
        }, cancellationToken);
    }

    private static JudgeType ValidateEdit(EvaluationRating? rating, JudgeType judge)
    {
        EvaluationEntry.ValidateRating(rating, nameof(rating));
        return judge;
    }

    private async Task<EvaluationSnapshot> UpdateAsync(string expectedVersion,
        Func<IReadOnlyList<EvaluationEntry>, EvaluationEntry[]> update, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedVersion);
        await using var held = await AcquireLockAsync(cancellationToken);
        var original = await ReadContentAsync(cancellationToken);
        CheckVersion(expectedVersion, original.Version);
        var entries = update(Snapshot(original).Entries);
        var bytes = StrictUtf8.GetBytes(EvaluationJsonl.SerializeFile(entries));
        var result = Snapshot(new Content(true, bytes));
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            // Catch non-cooperating edits during preparation too, including formatting-only changes.
            CheckVersion(expectedVersion, (await ReadContentAsync(cancellationToken)).Version);
            cancellationToken.ThrowIfCancellationRequested();
            // Same-directory rename uses the OS replacement primitive, without File.Replace's
            // Windows metadata-merge step. An initially absent target is never overwritten.
            File.Move(temporary, path, overwrite: original.Exists);
            return result;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private Task<FileStream> AcquireLockAsync(CancellationToken cancellationToken) =>
        AcquirePathLockAsync(path, cancellationToken);

    internal static async Task<FileStream> AcquirePathLockAsync(string path, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // Never delete the sidecar: unlinking a held lock would allow two lock identities.
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception) when ((exception.HResult & 0xffff) is 11 or 32 or 33)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(25), cancellationToken);
            }
        }
    }

    private async Task<Content> ReadContentAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            return new Content(true, buffer.ToArray());
        }
        catch (FileNotFoundException)
        {
            return new Content(false, []);
        }
    }

    private static EvaluationSnapshot Snapshot(Content content)
    {
        try
        {
            return new EvaluationSnapshot(content.Version, EvaluationJsonl.DeserializeFile(StrictUtf8.GetString(content.Bytes)));
        }
        catch (DecoderFallbackException exception)
        {
            throw new FormatException("Evaluation file must be valid UTF-8.", exception);
        }
    }

    private static void CheckVersion(string expected, string actual)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new EvaluationConcurrencyException("Evaluation file changed. Reload before saving.");
    }

    private sealed record Content(bool Exists, byte[] Bytes)
    {
        public string Version { get; } = Exists ? Convert.ToHexString(SHA256.HashData(Bytes)) : "missing";
    }
}
