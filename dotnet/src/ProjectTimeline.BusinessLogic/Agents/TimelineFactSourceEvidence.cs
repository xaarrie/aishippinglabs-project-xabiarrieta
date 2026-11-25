using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic.Agents;

/// <summary>A literal source window with the identity and offsets needed to resolve it again.</summary>
/// <param name="Id">The span ID used by provider citations.</param>
/// <param name="Source">The original source field or answer reference.</param>
/// <param name="Start">The UTF-16 offset within that source.</param>
/// <param name="Length">The window length in UTF-16 code units.</param>
/// <param name="Text">The exact source text within the window.</param>
/// <param name="SourceKind">Entry or clarification provenance.</param>
/// <param name="AnswerId">The actual answer ID for clarification evidence, otherwise absent.</param>
public sealed record TimelineFactSourceSpan(
    string Id,
    string Source,
    int Start,
    int Length,
    string Text,
    string SourceKind = "Entry",
    Guid? AnswerId = null);

/// <summary>Adapts the server's shared literal codec for lossless UTF-16 windows and job/answer-bound identities.</summary>
public static class TimelineFactSourceEvidence
{
    /// <summary>Freezes the extraction input and returns the codec's validated source windows.</summary>
    public static IReadOnlyList<TimelineFactSourceSpan> Create(TimelineFactExtraction source)
    {
        source = source.Freeze();
        TimelineFactStructuredResponse.ValidateSource(source);

        // Use the stored evidence codec so extraction and later provenance checks agree on span identity.
        return Array.AsReadOnly(
            TimelineExtractionEvidence.Create(source.Title, source.Content, source.EntryId, source.Input)
                .Select(FromStored)
                .ToArray());
    }

    /// <summary>Projects an agent-facing span into the shared evidence codec's representation.</summary>
    internal static TimelineExtractionSpan ToStored(TimelineFactSourceSpan span) =>
        new(span.Id, span.Source, span.Start, span.Length, span.Text, span.SourceKind, span.AnswerId);

    /// <summary>Projects a codec span without changing its literal text or reference coordinates.</summary>
    private static TimelineFactSourceSpan FromStored(TimelineExtractionSpan span) =>
        new(span.Id, span.Source, span.Start, span.Length, span.Text, span.SourceKind, span.AnswerId);

    /// <summary>Reconstructs evidence from cited IDs, mapping codec conflicts to an invalid provider response.</summary>
    internal static string Reconstruct(
        TimelineFactExtraction source,
        IReadOnlyList<TimelineFactSourceSpan> spans,
        IReadOnlyList<string> evidenceIds)
    {
        try
        {
            return TimelineExtractionEvidence.Reconstruct(
                source.Title,
                source.Content,
                source.Input,
                spans.Select(ToStored).ToArray(),
                evidenceIds);
        }
        catch (TimelineFactConflictException)
        {
            throw new TimelineFactProviderException("InvalidResponse", "InvalidEvidence");
        }
    }

    /// <summary>Chooses the primary span using the shared codec's provenance rules.</summary>
    internal static TimelineFactSourceSpan Primary(IEnumerable<TimelineFactSourceSpan> spans) =>
        FromStored(TimelineExtractionEvidence.Primary(spans.Select(ToStored)));
}
