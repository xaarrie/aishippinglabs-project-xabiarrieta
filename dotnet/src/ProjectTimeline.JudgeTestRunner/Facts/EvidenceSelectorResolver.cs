using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.Evaluation;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.FactsEvaluator;

/// <summary>Evidence resolved from literal selectors against production source windows.</summary>
/// <param name="EvidenceIds">Selected evidence identifiers in source-window order.</param>
/// <param name="Spans">Production windows selected by the literals.</param>
/// <param name="PrimarySpanId">Identifier selected by the production primary-span rule.</param>
/// <param name="Quote">Quote reconstructed from the selected windows.</param>
public sealed record ResolvedFactEvidence(
    IReadOnlyList<string> EvidenceIds,
    IReadOnlyList<TimelineFactSourceSpan> Spans,
    string PrimarySpanId,
    string Quote);

/// <summary>Maps author-facing literal evidence selectors to production evidence.</summary>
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
                    text = source.Title;
                    field = "Title";
                    break;
                case FactScenarioEvidenceField.Content when selector.ClarificationKey is null:
                    text = source.Content;
                    field = "Content";
                    break;
                case FactScenarioEvidenceField.Answer when !string.IsNullOrWhiteSpace(selector.ClarificationKey):
                    // Resolve the authored clarification key to exactly one bound answer.
                    var answers = source.Input?.Answers.Where(answer => string.Equals(answer.QuestionKey,
                        selector.ClarificationKey, StringComparison.Ordinal)).ToArray() ?? [];
                    if (answers.Length != 1) throw Invalid();
                    text = answers[0].Answer;
                    field = "Answer";
                    answerId = answers[0].Id;
                    break;
                default:
                    throw Invalid();
            }

            var start = text.IndexOf(selector.Quote, StringComparison.Ordinal);
            // Advance one UTF-16 unit, not quote.Length: overlapping occurrences are ambiguous too.
            if (start < 0 || text.IndexOf(selector.Quote, start + 1, StringComparison.Ordinal) >= 0) throw Invalid();
            var end = start + selector.Quote.Length;
            if (!Boundary(text, start) || !Boundary(text, end)) throw Invalid();

            // Keep every production window that intersects the literal, not just its first window.
            foreach (var span in spans.Where(span => span.Source == field && span.AnswerId == answerId
                && span.Start < end && span.Start + span.Length > start))
                ids.Add(span.Id);

            if (ids.Count > 81) throw Invalid();
        }

        // Select in production order so the reconstruction and primary-span rules see that order.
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
        catch (TimelineFactConflictException)
        {
            throw Invalid();
        }
    }

    /// <summary>Checks that the offset does not split a UTF-16 surrogate pair.</summary>
    private static bool Boundary(string text, int index) => index == 0 || index == text.Length
        || !char.IsHighSurrogate(text[index - 1]) || !char.IsLowSurrogate(text[index]);

    /// <summary>Creates the shared error for invalid evidence selectors.</summary>
    private static FormatException Invalid() => new("Evidence selectors must identify unique literal source evidence within production bounds.");
}
