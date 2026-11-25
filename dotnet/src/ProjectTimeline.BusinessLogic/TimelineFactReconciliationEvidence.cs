using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Adapts review questions to the data layer's extraction reference validator.</summary>
internal static class TimelineFactReconciliationEvidence
{
    /// <summary>Checks supplied question and answer references against the source's durable extraction evidence.</summary>
    internal static Task ValidateAsync(ProjectTimelineDbContext db, TimelineEntry source,
        IEnumerable<TimelineFactQuestion> questions, CancellationToken ct) =>
        db.ValidateExtractionReviewReferencesAsync(source, questions.Select(x => new TimelineExtractionReviewReference(
            x.ExtractionGenerationId, x.ExtractionAnswerId, x.Question, x.Answer)), ct);
}
