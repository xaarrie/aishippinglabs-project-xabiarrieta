using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace ProjectTimeline.DataAccessLogic;

/// <summary>Records feedback about one proposed extraction candidate.</summary>
/// <param name="CandidateIndex">The position in the candidate batch.</param>
/// <param name="Claim">The proposed assertion.</param>
/// <param name="EntityKey">The key identifying the proposed entity.</param>
/// <param name="EntityType">The proposed entity classification.</param>
/// <param name="SourceQuote">The reported quote, which is diagnostic rather than literal provenance.</param>
/// <param name="Supported">Whether verification marked the candidate as supported.</param>
/// <param name="SupportScore">The reported support score from zero to one.</param>
/// <param name="Issues">The issue categories found during verification.</param>
/// <param name="EvidenceIds">The referenced source span identifiers.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TimelineExtractionFinding(
    int CandidateIndex, string Claim, string EntityKey, string EntityType,
    string SourceQuote, bool Supported, double SupportScore, IReadOnlyList<string> Issues, IReadOnlyList<string> EvidenceIds);

/// <summary>Records a question raised by verification and the spans that prompted it.</summary>
/// <param name="Key">The key within the feedback envelope.</param>
/// <param name="Text">The question shown to a project writer.</param>
/// <param name="Reason">The category of the ambiguity or missing information.</param>
/// <param name="EvidenceIds">The source span identifiers associated with the question.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TimelineExtractionFeedbackQuestion(
    string Key, string Text, string Reason, IReadOnlyList<string> EvidenceIds);

/// <summary>Captures verification output for a particular extraction input.</summary>
/// <param name="Version">The feedback format version.</param>
/// <param name="GenerationId">The extraction job that produced the feedback.</param>
/// <param name="EntryId">The source entry.</param>
/// <param name="SourceFingerprint">The fingerprint of the entry alone.</param>
/// <param name="EffectiveInputFingerprint">The fingerprint including any frozen answers.</param>
/// <param name="Disposition">The verification outcome derived from the findings and questions.</param>
/// <param name="Findings">The candidate findings in this batch.</param>
/// <param name="Questions">The questions raised during verification.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TimelineExtractionFeedback(
    int Version, Guid GenerationId, Guid EntryId, string SourceFingerprint,
    string EffectiveInputFingerprint, string Disposition, IReadOnlyList<TimelineExtractionFinding> Findings,
    IReadOnlyList<TimelineExtractionFeedbackQuestion> Questions);

/// <summary>Serializes and validates bounded feedback separately from frozen input and completion evidence.</summary>
public static class TimelineExtractionFeedbackCodec
{
    /// <summary>The maximum length of the serialized feedback string in UTF-16 code units.</summary>
    public const int MaxJsonLength = 512 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        MaxDepth = 16,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true
    };

    /// <summary>Serializes feedback using the shared format and rejects oversized output.</summary>
    public static string Encode(TimelineExtractionFeedback feedback)
    {
        var json = JsonSerializer.Serialize(feedback, Json);
        if (json.Length > MaxJsonLength)
            throw Invalid();

        return json;
    }

    /// <summary>Reads bounded JSON and requires it to match the canonical serialized form.</summary>
    public static TimelineExtractionFeedback Decode(string json)
    {
        try
        {
            if (json.Length > MaxJsonLength)
                throw Invalid();

            var value = JsonSerializer.Deserialize<TimelineExtractionFeedback>(json, Json) ?? throw Invalid();
            if (Encode(value) != json)
                throw Invalid();

            return value;
        }
        catch (JsonException)
        {
            throw Invalid();
        }
    }

    /// <summary>Checks feedback identity, structure and span references against the frozen source input.</summary>
    public static void Validate(
        TimelineExtractionFeedback feedback, TimelineFactJob job, TimelineEntry source, TimelineEntryExtractionInput input)
    {
        if (feedback.Version != 1 || feedback.GenerationId != job.Id || feedback.EntryId != source.Id
            || job.Kind != "Extraction" || job.EntryId != source.Id || input.JobId != job.Id
            || feedback.SourceFingerprint != job.SourceFingerprint || feedback.SourceFingerprint != TimelineFactEvidence.Fingerprint(source)
            || feedback.EffectiveInputFingerprint != job.EffectiveInputFingerprint
            || feedback.EffectiveInputFingerprint != input.EffectiveFingerprint
            || feedback.Findings is null || feedback.Findings.Count is < 1 or >= 200
            || feedback.Questions is null || feedback.Questions.Count + input.Answers.Count > 20)
            throw Invalid();

        // Rebuild the available spans from the frozen input instead of trusting reported quotes.
        var spans = TimelineExtractionEvidence.Create(source.Title, source.Content, source.Id, input);
        var indices = new HashSet<int>();
        foreach (var finding in feedback.Findings)
        {
            if (finding is null || !indices.Add(finding.CandidateIndex) || finding.CandidateIndex < 0
                || finding.CandidateIndex >= feedback.Findings.Count
                || !TimelineEntryClarificationEvidence.Text(finding.Claim, 4000)
                || !TimelineEntryClarificationEvidence.Text(finding.EntityKey, 300)
                || !TimelineEntryClarificationEvidence.Text(finding.EntityType, 100)
                || !TimelineEntryClarificationEvidence.Text(finding.SourceQuote, 20000)
                || !double.IsFinite(finding.SupportScore) || finding.SupportScore is < 0 or > 1
                || finding.Issues is null || finding.Issues.Count > 5 || finding.Issues.Distinct().Count() != finding.Issues.Count
                || finding.Issues.Any(x => x is not ("Numeric" or "Date" or "Actor" or "Negation" or "Unsupported"))
                || finding.EvidenceIds is null)
                throw Invalid();

            if (finding.Supported || finding.EvidenceIds.Count > 0)
                TimelineExtractionEvidence.Reconstruct(source.Title, source.Content, input, spans, finding.EvidenceIds);
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var question in feedback.Questions)
        {
            if (question is null || !TimelineEntryClarificationEvidence.Text(question.Key, 100) || !keys.Add(question.Key)
                || !TimelineEntryClarificationEvidence.Text(question.Text, 2000) || !question.Text.EndsWith('?')
                || question.Reason is not ("MissingInformation" or "AmbiguousReference"))
                throw Invalid();

            TimelineExtractionEvidence.Reconstruct(source.Title, source.Content, input, spans, question.EvidenceIds);
        }

        // Derive the outcome locally. Approved work uses the completion path, not feedback storage.
        var disposition = feedback.Questions.Count > 0
            ? "NeedsClarification"
            : feedback.Findings.All(x => x.Supported && x.Issues.Count == 0) ? "Approved" : "Rejected";
        if (feedback.Disposition != disposition || disposition == "Approved")
            throw Invalid();

        Encode(feedback);
    }

    /// <summary>Hashes the generation identifier and question key into a durable question key.</summary>
    public static string QuestionKey(Guid generationId, string key) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{generationId:N}:{key}")));

    /// <summary>Creates the shared conflict exception for invalid feedback.</summary>
    private static TimelineFactConflictException Invalid() => new("Invalid extraction feedback.");
}

/// <remarks>Nonapproved extraction feedback is staged and validated against the current lease.</remarks>
public sealed partial class ProjectTimelineDbContext
{
    private readonly Dictionary<Guid, string> stagedExtractionFeedback = [];

    /// <summary>Stages feedback and its question pause or terminal failure without saving.</summary>
    /// <remarks>A trusted worker saves the feedback and corresponding transition together.</remarks>
    public async Task StageExtractionFeedbackForLeaseAsync(
        Guid generationId, string owner, Guid version, TimelineExtractionFeedback feedback, CancellationToken ct = default)
    {
        var job = await TimelineFactJobs.SingleAsync(x => x.Id == generationId, ct);
        if (job.State != "Running" || job.Version != version || job.LeaseOwner != owner || job.ExtractionFeedbackJson is not null)
            throw new TimelineFactConflictException("Feedback requires the current extraction lease.");

        var source = await TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == job.EntryId, ct);
        var snapshot = await ReadExtractionInputAsync(job, source, ct);
        TimelineExtractionFeedbackCodec.Validate(feedback, job, source, snapshot.Input);
        var json = TimelineExtractionFeedbackCodec.Encode(feedback);

        // Use the question staging path so the pause and question rows share the lease checks.
        if (feedback.Disposition == "NeedsClarification")
            await StageEntryQuestionsForLeaseAsync(job.Id, owner, version, feedback.Questions.Select(x =>
                new TimelineEntryQuestion(TimelineExtractionFeedbackCodec.QuestionKey(job.Id, x.Key), x.Text)).ToArray(), ct);
        else
        {
            job.State = "Failed";
            job.LeaseOwner = null;
            job.LeaseExpiresAtUtc = null;
        }

        job.ExtractionFeedbackJson = json;
        job.LastErrorCode = null;
        job.NextAttemptAtUtc = null;
        stagedExtractionFeedback.Add(job.Id, json);
    }

    /// <summary>Validates feedback immutability, lease provenance and any atomic question writes before saving.</summary>
    private async Task ValidateExtractionFeedbackAsync(CancellationToken ct)
    {
        foreach (var change in ChangeTracker.Entries<TimelineFactJob>()
            .Where(x => x.State is EntityState.Added or EntityState.Modified).ToList())
        {
            var job = change.Entity;
            if (change.State == EntityState.Added && job.ExtractionFeedbackJson is not null
                || job.Kind != "Extraction" && job.ExtractionFeedbackJson is not null)
                throw new TimelineFactConflictException("New or embedding jobs cannot forge feedback.");

            if (change.State != EntityState.Modified)
                continue;

            var original = change.Property(x => x.ExtractionFeedbackJson).OriginalValue;
            if (job.State == "Completed" && job.ExtractionFeedbackJson is not null
                || original is not null && job.State is not ("Failed" or "AwaitingClarification" or "Superseded"))
                throw new TimelineFactConflictException("Nonapproved feedback cannot complete or retry.");
            if (original is not null && job.State != "Superseded"
                && (job.State != change.Property(x => x.State).OriginalValue || change.Properties.Any(p => p.IsModified
                    && p.Metadata.Name is not ("Version" or "UpdatedAtUtc"))))
                throw new TimelineFactConflictException("Feedback generations require an explicit successor.");

            if (!change.Property(x => x.ExtractionFeedbackJson).IsModified)
                continue;

            if (original is not null || job.ExtractionFeedbackJson is null
                || !stagedExtractionFeedback.TryGetValue(job.Id, out var staged) || staged != job.ExtractionFeedbackJson)
                throw new TimelineFactConflictException("Feedback is immutable and server staged.");

            // Check the lease and timeline revision against persisted values before decoding the staged feedback.
            var stored = await TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Id == job.Id, ct);
            var source = await TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == job.EntryId, ct);
            var timeline = await Timelines.FindAsync([source.TimelineId], ct) ?? throw new TimelineFactConflictException("Timeline missing.");
            if (stored.State != "Running" || stored.LeaseOwner is null || stored.LeaseExpiresAtUtc is null || stored.LeaseExpiresAtUtc <= DateTime.UtcNow
                || stored.Version != change.Property(x => x.Version).OriginalValue
                || stored.LeaseOwner != change.Property(x => x.LeaseOwner).OriginalValue
                || stored.ExtractionRevision != Entry(timeline).Property(x => x.FactRevision).OriginalValue
                || job.LeaseOwner is not null || job.LeaseExpiresAtUtc is not null || !TimelineFactEvidence.ExtractionKey(stored)
                || stored.FactId is not null || !await ClarificationWriterAsync(timeline.ProjectId, source.AuthorId, ct)
                || ChangeTracker.Entries<TimelineEntry>().Any(x => x.Entity.Id == source.Id && x.State != EntityState.Unchanged)
                || ChangeTracker.Entries<TimelineFact>().Any(x => x.State != EntityState.Unchanged)
                || ChangeTracker.Entries<TimelineFactProposal>().Any(x => x.State != EntityState.Unchanged)
                || ChangeTracker.Entries<TimelineFactAddition>().Any(x => x.State != EntityState.Unchanged)
                || ChangeTracker.Entries<TimelineFactInvalidation>().Any(x => x.State != EntityState.Unchanged)
                || change.Properties.Any(p => p.IsModified && p.Metadata.Name is not
                    ("State" or "LeaseOwner" or "LeaseExpiresAtUtc" or "ExtractionFeedbackJson" or "LastErrorCode" or "NextAttemptAtUtc" or "UpdatedAtUtc"))
                || await TimelineFacts.AnyAsync(x => x.EntryId == source.Id, ct)
                || await TimelineFactProposals.AnyAsync(x => x.EntryId == source.Id && x.Status != "Superseded", ct)
                || await TimelineFactJobs.AnyAsync(x => x.EntryId == source.Id && x.Kind == "Extraction" && x.Id != job.Id && x.State != "Superseded", ct))
                throw new TimelineFactConflictException("Feedback lease, source, revision or author changed.");

            var snapshot = await ReadExtractionInputAsync(stored, source, ct);
            var feedback = TimelineExtractionFeedbackCodec.Decode(staged);
            TimelineExtractionFeedbackCodec.Validate(feedback, stored, source, snapshot.Input);
            if (job.State != (feedback.Disposition == "NeedsClarification" ? "AwaitingClarification" : "Failed"))
                throw new TimelineFactConflictException("Feedback disposition changed.");

            var questions = ChangeTracker.Entries<TimelineEntryClarification>()
                .Where(x => x.State == EntityState.Added).Select(x => x.Entity).ToArray();
            if (questions.Length != feedback.Questions.Count || feedback.Questions.Any(q => !questions.Any(x => x.GenerationId == job.Id
                && x.QuestionKey == TimelineExtractionFeedbackCodec.QuestionKey(job.Id, q.Key) && x.Question == q.Text)))
                throw new TimelineFactConflictException("Feedback questions must commit atomically.");

            timeline.FactRevision = checked(Entry(timeline).Property(x => x.FactRevision).OriginalValue + 1);
        }
    }
}
