using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.Evaluation;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.FactsEvaluator;

public sealed record ResolvedFactEvidence(IReadOnlyList<string> EvidenceIds,
    IReadOnlyList<TimelineFactSourceSpan> Spans, string PrimarySpanId, string Quote);

public static class EvidenceSelectorResolver
{
    /// <summary>Literal selectors expand to actual production windows, never authored evidence IDs.</summary>
    public static ResolvedFactEvidence Resolve(TimelineFactExtraction source,
        IReadOnlyList<FactScenarioEvidenceSelector> selectors)
    {
        source = source.Freeze();
        if (selectors is null || selectors.Count == 0) throw Invalid();
        var spans = TimelineFactSourceEvidence.Create(source);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var selector in selectors)
        {
            if (selector is null || string.IsNullOrWhiteSpace(selector.Quote)) throw Invalid();
            string text;
            string field;
            Guid? answerId = null;
            switch (selector.Field)
            {
                case FactScenarioEvidenceField.Title when selector.ClarificationKey is null:
                    text = source.Title; field = "Title"; break;
                case FactScenarioEvidenceField.Content when selector.ClarificationKey is null:
                    text = source.Content; field = "Content"; break;
                case FactScenarioEvidenceField.Answer when !string.IsNullOrWhiteSpace(selector.ClarificationKey):
                    var answers = source.Input?.Answers.Where(answer => string.Equals(answer.QuestionKey,
                        selector.ClarificationKey, StringComparison.Ordinal)).ToArray() ?? [];
                    if (answers.Length != 1) throw Invalid();
                    text = answers[0].Answer; field = "Answer"; answerId = answers[0].Id; break;
                default: throw Invalid();
            }
            var start = text.IndexOf(selector.Quote, StringComparison.Ordinal);
            // Advance one UTF-16 unit, not quote.Length: overlapping occurrences are ambiguous too.
            if (start < 0 || text.IndexOf(selector.Quote, start + 1, StringComparison.Ordinal) >= 0) throw Invalid();
            var end = start + selector.Quote.Length;
            if (!Boundary(text, start) || !Boundary(text, end)) throw Invalid();
            foreach (var span in spans.Where(span => span.Source == field && span.AnswerId == answerId
                && span.Start < end && span.Start + span.Length > start)) ids.Add(span.Id);
            if (ids.Count > 81) throw Invalid();
        }
        var selected = spans.Where(span => ids.Contains(span.Id)).ToArray();
        var stored = selected.Select(span => new TimelineExtractionSpan(span.Id, span.Source, span.Start,
            span.Length, span.Text, span.SourceKind, span.AnswerId)).ToArray();
        var evidenceIds = selected.Select(span => span.Id).ToArray();
        try
        {
            var quote = TimelineExtractionEvidence.Reconstruct(source.Title, source.Content, source.Input, stored, evidenceIds);
            var primary = TimelineExtractionEvidence.Primary(stored);
            return new(Array.AsReadOnly(evidenceIds), Array.AsReadOnly(selected), primary.Id, quote);
        }
        catch (TimelineFactConflictException) { throw Invalid(); }
    }

    private static bool Boundary(string text, int index) => index == 0 || index == text.Length
        || !char.IsHighSurrogate(text[index - 1]) || !char.IsLowSurrogate(text[index]);
    private static FormatException Invalid() => new("Evidence selectors must identify unique literal source evidence within production bounds.");
}
