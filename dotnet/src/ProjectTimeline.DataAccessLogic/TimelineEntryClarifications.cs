using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ProjectTimeline.DataAccessLogic;

/// <summary>Stores a question from extraction and its optional actual answer.</summary>
/// <remarks>This is distinct from review-owned clarification evidence. Treat its text as untrusted data.</remarks>
public sealed class TimelineEntryClarification : AuditedEntity
{
    /// <summary>Gets or sets the entry the question concerns.</summary>
    public Guid EntryId { get; set; }

    /// <summary>Gets or sets the extraction job that asked the question.</summary>
    public Guid GenerationId { get; set; }

    /// <summary>Gets or sets the source fingerprint captured by that job.</summary>
    public string SourceFingerprint { get; set; } = "";

    /// <summary>Gets or sets the question key, unique within the generation.</summary>
    public string QuestionKey { get; set; } = "";

    /// <summary>Gets or sets the question shown to a project writer.</summary>
    public string Question { get; set; } = "";

    /// <summary>Gets or sets the workflow that produced the question.</summary>
    public string Origin { get; set; } = "Extraction";

    /// <summary>Gets or sets the actual answer, or null while unanswered.</summary>
    public string? Answer { get; set; }

    /// <summary>Gets or sets the answering account, or null while unanswered.</summary>
    public Guid? AnsweredById { get; set; }

    /// <summary>Gets or sets the time of the answer in UTC, or null while unanswered.</summary>
    public DateTime? AnsweredAtUtc { get; set; }

    /// <summary>Gets or sets the row version used to detect concurrent changes.</summary>
    public Guid Version { get; set; } = Guid.NewGuid();
}

/// <summary>Describes a question to stage for a leased extraction job.</summary>
/// <param name="Key">The key used to distinguish the question within the generation.</param>
/// <param name="Text">The question text.</param>
public sealed record TimelineEntryQuestion(string Key, string Text);

/// <summary>Captures an actual answer with its question and source provenance.</summary>
/// <param name="Id">The clarification row identifier.</param>
/// <param name="EntryId">The entry the question concerns.</param>
/// <param name="GenerationId">The extraction job that asked the question.</param>
/// <param name="SourceFingerprint">The source fingerprint captured when the question was created.</param>
/// <param name="QuestionKey">The key of the question within its generation.</param>
/// <param name="Question">The original question text.</param>
/// <param name="Answer">The actual answer text.</param>
/// <param name="AnsweredById">The account that submitted the answer.</param>
/// <param name="AnsweredAtUtc">The UTC time of the answer.</param>
public sealed record TimelineEntryAnswer(
    Guid Id,
    Guid EntryId,
    Guid GenerationId,
    string SourceFingerprint,
    string QuestionKey,
    string Question,
    string Answer,
    Guid AnsweredById,
    DateTime AnsweredAtUtc);

/// <summary>Identifies the frozen entry and clarification evidence bound to an extraction job.</summary>
/// <param name="JobId">The extraction job that owns this input.</param>
/// <param name="SourceFingerprint">The fingerprint before answers are incorporated.</param>
/// <param name="EffectiveFingerprint">The fingerprint of the source and its applicable answers.</param>
/// <param name="Answers">The ordered snapshot of actual answers.</param>
public sealed record TimelineEntryExtractionInput(
    Guid JobId,
    string SourceFingerprint,
    string EffectiveFingerprint,
    IReadOnlyList<TimelineEntryAnswer> Answers);

/// <summary>Validates and fingerprints entry clarification evidence used as extraction input.</summary>
public static class TimelineEntryClarificationEvidence
{
    /// <summary>The maximum number of questions in a batch or answers in an input snapshot.</summary>
    public const int MaxQuestions = 20;

    /// <summary>Tests whether a value has non-whitespace text within the given length limit.</summary>
    public static bool Text(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max;

    /// <summary>Creates a bounded, ordered, read-only answer snapshot for the exact source entry.</summary>
    public static IReadOnlyList<TimelineEntryAnswer> Snapshot(TimelineEntry entry, IEnumerable<TimelineEntryAnswer> answers)
    {
        // Take one item past the limit to detect oversized input without consuming the full sequence.
        var bounded = answers.Take(MaxQuestions + 1).ToArray();
        if (bounded.Any(x => x is null))
            throw new TimelineFactConflictException("Null clarification evidence.");

        var values = bounded.OrderBy(x => x.QuestionKey, StringComparer.Ordinal).ThenBy(x => x.Id).ToArray();
        if (values.Length > MaxQuestions || values.Select(x => x.Id).Distinct().Count() != values.Length
            || values.Select(x => x.QuestionKey).Distinct(StringComparer.Ordinal).Count() != values.Length
            || values.Any(x => x.EntryId != entry.Id || x.GenerationId == Guid.Empty || x.Id == Guid.Empty
                || x.SourceFingerprint != TimelineFactEvidence.Fingerprint(entry) || !Text(x.QuestionKey, 100)
                || !Text(x.Question, 2000) || !Text(x.Answer, 4000) || x.AnsweredById == Guid.Empty
                || x.AnsweredAtUtc.Kind != DateTimeKind.Utc || x.AnsweredAtUtc == default))
            throw new TimelineFactConflictException("Malformed or foreign clarification snapshot.");

        return Array.AsReadOnly(values);
    }

    /// <summary>Binds the source and a validated answer snapshot to a matching extraction job.</summary>
    /// <remarks>The caller freezes and persists this identity once per lease so extraction and verification use the same answers.</remarks>
    public static TimelineEntryExtractionInput BindToJob(
        TimelineFactJob job, TimelineEntry entry, IEnumerable<TimelineEntryAnswer> answers)
    {
        if (job.EntryId != entry.Id || job.Kind != "Extraction" || job.Id == Guid.Empty || job.State == "Superseded"
            || job.SourceFingerprint != TimelineFactEvidence.Fingerprint(entry))
            throw new TimelineFactConflictException("Extraction input does not belong to this job/source.");

        var snapshot = Snapshot(entry, answers);
        return new(job.Id, job.SourceFingerprint, EffectiveFingerprint(entry, snapshot), snapshot);
    }

    /// <summary>Computes the input fingerprint from the entry and its validated answers.</summary>
    public static string EffectiveFingerprint(TimelineEntry entry, IEnumerable<TimelineEntryAnswer> answers)
    {
        var snapshot = Snapshot(entry, answers);
        var source = TimelineFactEvidence.Fingerprint(entry);

        // Keep the existing source fingerprint for jobs that have no answers to bind.
        return snapshot.Count == 0
            ? source
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(new { Source = source, Answers = snapshot }))));
    }
}
