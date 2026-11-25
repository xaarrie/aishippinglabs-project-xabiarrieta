using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic.Agents;

/// <summary>Checks clarification shape and citation binding, not the semantic neutrality of the questions.</summary>
internal static class TimelineFactClarificationQuestions
{
    /// <summary>Validates proposed questions against the current extraction and returns read-only key/text pairs.</summary>
    internal static IReadOnlyList<TimelineEntryQuestion> Validate(
        List<TimelineFactExtractionQuestion> questions,
        TimelineFactExtraction source,
        IReadOnlyList<TimelineFactSourceSpan> spans)
    {
        if (questions is null
            || questions.Count + (source.Input?.Answers.Count ?? 0) > 20
            || questions.Any(x => x is null
                || !TimelineEntryClarificationEvidence.Text(x.Key, 100)
                || !TimelineEntryClarificationEvidence.Text(x.Text, 2000)
                || !x.Text.EndsWith("?", StringComparison.Ordinal)
                || x.Reason is not ("MissingInformation" or "AmbiguousReference"))
            || questions.Select(x => x.Key).Distinct(StringComparer.Ordinal).Count() != questions.Count)
            throw new TimelineFactProviderException("InvalidResponse", "InvalidQuestions");

        // Resolve every cited span before returning only the user-facing question fields.
        foreach (var question in questions)
            TimelineFactSourceEvidence.Reconstruct(source, spans, question.EvidenceIds);

        return Array.AsReadOnly(questions.Select(x => new TimelineEntryQuestion(x.Key, x.Text)).ToArray());
    }
}
