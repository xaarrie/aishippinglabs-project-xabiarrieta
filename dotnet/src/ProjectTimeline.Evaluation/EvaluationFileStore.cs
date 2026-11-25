using System.Security.Cryptography;
using System.Text;

namespace ProjectTimeline.Evaluation;

/// <summary>Evaluation entries paired with the version of the content they were read from or written as.</summary>
/// <param name="Version">The content version used to detect conflicting edits.</param>
/// <param name="Entries">The entries represented by the snapshot.</param>
public sealed record EvaluationSnapshot(string Version, IReadOnlyList<EvaluationEntry> Entries);

/// <summary>Reports a conflict with existing evaluation data, such as a stale file version.</summary>
/// <param name="message">The description of the conflict.</param>
public sealed class EvaluationConcurrencyException(string message) : IOException(message);

/// <summary>An annotation update for a single case in a role selected by the concrete edit type.</summary>
/// <param name="Number">The case number to edit.</param>
/// <param name="Explanation">The new explanation.</param>
public abstract record EvaluationAnnotationEdit(int Number, string Explanation);

/// <summary>Changes a human entry's rating and explanation.</summary>
/// <param name="Number">The case number of the human entry.</param>
/// <param name="Rating">The new rating, or null to clear it.</param>
/// <param name="Explanation">The new explanation.</param>
public sealed record HumanRatingEdit(int Number, EvaluationRating? Rating, string Explanation)
    : EvaluationAnnotationEdit(Number, Explanation);

/// <summary>Changes an LLM entry's correction and explanation without replacing its original rating.</summary>
/// <param name="Number">The case number of the LLM entry.</param>
/// <param name="Correction">The new correction, or null to clear it.</param>
/// <param name="Explanation">The new explanation.</param>
public sealed record LlmCorrectionEdit(int Number, EvaluationRating? Correction, string Explanation)
    : EvaluationAnnotationEdit(Number, Explanation);

/// <summary>
/// Version-checked edits of one JSONL file. All cooperating processes must use the same canonical
/// path and retain its sidecar lock file. No unconditional write operation is exposed.
/// </summary>
public sealed class EvaluationFileStore
{
    /// <summary>UTF-8 without a BOM, rejecting invalid data instead of substituting replacement characters.</summary>
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly string path;

    /// <summary>Stores the full path used for both file operations and lock selection.</summary>
    public EvaluationFileStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        this.path = Path.GetFullPath(path);
    }

    /// <summary>Reads the version and entries under the standalone or managed-run lock.</summary>
    public async Task<EvaluationSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        // Managed files use the suite lock and may need recovery before a read.
        if (EvaluationTestRun.ForFile(path) is { } run)
            return await run.ReadFileAsync(path, cancellationToken);

        await using var held = await AcquireLockAsync(cancellationToken);
        return Snapshot(await ReadContentAsync(cancellationToken));
    }

    /// <summary>Replaces one judge's entries in a standalone file if its version matches.</summary>
    public Task<EvaluationSnapshot> ReplaceJudgeEntriesAsync(
        JudgeType judgeType,
        IEnumerable<EvaluationEntry> entries,
        string expectedVersion,
        CancellationToken cancellationToken = default)
    {
        if (EvaluationTestRun.ForFile(path) != null)
            throw new InvalidOperationException("Managed test runs publish completed cases incrementally; batch replacement is not supported.");
        if (!Enum.IsDefined(judgeType))
            throw new ArgumentException("Unknown judge type.", nameof(judgeType));


        var batch = EvaluationEntry.MaterializeUnique(entries);
        if (batch.Any(entry => entry.JudgeType != judgeType))
            throw new ArgumentException("Every replacement entry must belong to the selected judge.", nameof(entries));

        // Reset even when the caller passed previously rated Human entries.
        if (judgeType == JudgeType.Human)
            batch = batch.Select(entry => entry.WithAnnotations(null, null, entry.Explanation)).ToArray();

        return UpdateAsync(
            expectedVersion,
            current => current.Where(entry => entry.JudgeType != judgeType).Concat(batch).ToArray(),
            cancellationToken);
    }

    /// <summary>Applies a role-specific annotation to the selected case at the expected version.</summary>
    public Task<EvaluationSnapshot> EditAnnotationAsync(
        EvaluationAnnotationEdit edit,
        string expectedVersion,
        CancellationToken cancellationToken = default)
    {
        // Managed comparisons are projections; the run handles edits to the underlying role source.
        if (EvaluationTestRun.ForFile(path) is { } run)
            return run.EditAnnotationAsync(path, edit, expectedVersion, cancellationToken);

        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(edit.Explanation);
        if (edit.Number <= 0)
            throw new ArgumentException("Number must be positive.", nameof(edit));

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
            if (index < 0)
                throw new KeyNotFoundException($"No entry ({edit.Number}, {judge}).");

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

    /// <summary>Checks the supplied rating or correction before returning the edit's target judge.</summary>
    private static JudgeType ValidateEdit(EvaluationRating? rating, JudgeType judge)
    {
        EvaluationEntry.ValidateRating(rating, nameof(rating));
        return judge;
    }

    /// <summary>Checks the version, prepares replacement bytes, and publishes the replacement under the sidecar lock.</summary>
    private async Task<EvaluationSnapshot> UpdateAsync(
        string expectedVersion,
        Func<IReadOnlyList<EvaluationEntry>, EvaluationEntry[]> update,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedVersion);
        await using var held = await AcquireLockAsync(cancellationToken);
        var original = await ReadContentAsync(cancellationToken);
        CheckVersion(expectedVersion, original.Version);

        // Validate the resulting snapshot before touching the target file.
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
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    /// <summary>Acquires the persistent lock for this store's path.</summary>
    private Task<FileStream> AcquireLockAsync(CancellationToken cancellationToken) =>
        AcquirePathLockAsync(path, cancellationToken);

    /// <summary>Opens the path's sidecar exclusively, retrying recognized contention errors until canceled.</summary>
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

    /// <summary>Reads raw bytes for versioning, distinguishing a missing file from an empty one.</summary>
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

    /// <summary>Decodes strict UTF-8 and parses entries while retaining the raw byte version.</summary>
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

    /// <summary>Rejects a stale version using an ordinal comparison.</summary>
    private static void CheckVersion(string expected, string actual)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new EvaluationConcurrencyException("Evaluation file changed. Reload before saving.");
    }

    /// <summary>The raw file bytes and whether the file was present at read time.</summary>
    /// <param name="Exists">Whether the file exists in this snapshot.</param>
    /// <param name="Bytes">The exact bytes read, or an empty array for a missing file.</param>
    private sealed record Content(bool Exists, byte[] Bytes)
    {
        /// <summary>Gets the SHA-256 of the file bytes or the missing-file marker.</summary>
        public string Version { get; } = Exists ? Convert.ToHexString(SHA256.HashData(Bytes)) : "missing";
    }
}
