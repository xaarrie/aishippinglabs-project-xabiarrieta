using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;

namespace ProjectTimeline.BusinessLogic.Agents;

/// <summary>Separate fact and context allowlists and omission metadata; no evidence text survives here.</summary>
internal sealed class TimelineFactCitationCatalog
{
    /// <summary>The accepted fact IDs available for citation.</summary>
    internal FrozenSet<Guid> Facts { get; }

    /// <summary>The separate entry-context evidence IDs available for citation.</summary>
    internal FrozenSet<Guid> Contexts { get; }

    /// <summary>The distinct entry IDs whose contexts were omitted, in deterministic order.</summary>
    internal ImmutableArray<Guid> OmittedEntryIds { get; }

    /// <summary>Whether any evidence was truncated.</summary>
    internal bool Truncated { get; }

    /// <summary>Extracts IDs and truncation metadata from the emitted tool projections.</summary>
    private TimelineFactCitationCatalog(JsonElement matches, JsonElement sources)
    {
        Facts = matches.GetProperty("Results").EnumerateArray()
            .SelectMany(x => x.GetProperty(nameof(Facts)).EnumerateArray())
            .Select(x => x.GetProperty("Id").GetGuid())
            .ToFrozenSet();
        Contexts = sources.GetProperty(nameof(Contexts)).EnumerateArray()
            .Select(x => x.GetProperty("EvidenceId").GetGuid())
            .ToFrozenSet();
        OmittedEntryIds = sources.GetProperty(nameof(OmittedEntryIds)).EnumerateArray()
            .Select(x => x.GetGuid())
            .Distinct()
            .Order()
            .ToImmutableArray();
        Truncated = matches.GetProperty(nameof(Truncated)).GetBoolean() || sources.GetProperty(nameof(Truncated)).GetBoolean();
    }

    /// <summary>Builds the allowlists from projected search and source replies.</summary>
    internal static TimelineFactCitationCatalog FromProjection(JsonElement matches, JsonElement sources) => new(matches, sources);

    /// <summary>Freezes the supplied IDs and orders the distinct omissions.</summary>
    private TimelineFactCitationCatalog(IEnumerable<Guid> facts, IEnumerable<Guid> contexts, IEnumerable<Guid> omitted, bool truncated)
    {
        Facts = facts.ToFrozenSet();
        Contexts = contexts.ToFrozenSet();
        OmittedEntryIds = omitted.Distinct().Order().ToImmutableArray();
        Truncated = truncated;
    }

    /// <summary>Builds the allowlists directly from server-owned emitted IDs.</summary>
    internal static TimelineFactCitationCatalog FromEmitted(IEnumerable<Guid> facts, IEnumerable<Guid> contexts,
        IEnumerable<Guid> omitted, bool truncated) => new(facts, contexts, omitted, truncated);

    /// <summary>Checks array shape, observes both lists, and then rejects malformed or unknown IDs.</summary>
    internal void Validate(JsonElement root, TimelineFactCitationCapture? capture)
    {
        // Both arrays must be unambiguous before an observation can claim even an empty set.
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException();

        var fields = root.EnumerateObject().ToArray();
        if (new[] { "citedFactIds", "citedContextEvidenceIds" }.Any(name =>
            fields.Count(x => x.Name == name) != 1 || root.GetProperty(name).ValueKind != JsonValueKind.Array))
            throw new JsonException();

        var facts = Read(root.GetProperty("citedFactIds"), Facts);
        var contexts = Read(root.GetProperty("citedContextEvidenceIds"), Contexts);
        capture?.Observe(new(facts, contexts)); // Replace, never increment: SDK admission can run more than once.
        if (facts.InvalidGuidCount + contexts.InvalidGuidCount > 0 || facts.UnknownDistinctCount + contexts.UnknownDistinctCount > 0)
            throw new JsonException();
    }

    /// <summary>Separates exact GUID strings from malformed values before summarizing membership.</summary>
    private static TimelineFactCitationSet Read(JsonElement array, FrozenSet<Guid> allowed)
    {
        var valid = new List<Guid>();
        var invalid = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && Guid.TryParseExact(item.GetString(), "D", out var id)) valid.Add(id);
            else invalid++;
        }
        return Summarize(valid, invalid, allowed);
    }

    /// <summary>Counts all citations, clipping only the retained ID lists.</summary>
    internal static TimelineFactCitationSet Summarize(IEnumerable<Guid> ids, int invalid, FrozenSet<Guid> allowed)
    {
        var values = ids.ToArray();
        var distinct = values.Distinct().Order().ToArray();
        var unknown = distinct.Where(x => !allowed.Contains(x)).ToArray();
        return new(Clip(distinct), values.Length, distinct.Length, invalid, Clip(unknown), unknown.Length,
            distinct.Length > DiagnosticIdLimit || unknown.Length > DiagnosticIdLimit);
    }

    /// <summary>The maximum stored IDs per diagnostic list, independent of citation admission.</summary>
    internal const int DiagnosticIdLimit = 128;

    /// <summary>Keeps an ordered, bounded prefix of the supplied IDs.</summary>
    internal static ImmutableArray<Guid> Clip(IEnumerable<Guid> ids) => ids.Order().Take(DiagnosticIdLimit).ToImmutableArray();
}

/// <summary>Bounded diagnostics for one kind of citation, with unclipped counts.</summary>
/// <param name="CitedIds">The bounded distinct IDs present in the reply.</param>
/// <param name="CitedOccurrenceCount">The number of parsed GUID occurrences, including duplicates.</param>
/// <param name="CitedDistinctCount">The total number of distinct parsed GUIDs.</param>
/// <param name="InvalidGuidCount">The number of elements not parsed as exact GUID strings.</param>
/// <param name="UnknownIds">The bounded distinct IDs outside the allowlist.</param>
/// <param name="UnknownDistinctCount">The total number of distinct unknown IDs.</param>
/// <param name="DiagnosticClipped">Whether either diagnostic ID list was clipped.</param>
public sealed record TimelineFactCitationSet(
    ImmutableArray<Guid> CitedIds,
    int CitedOccurrenceCount,
    int CitedDistinctCount,
    int InvalidGuidCount,
    ImmutableArray<Guid> UnknownIds,
    int UnknownDistinctCount,
    bool DiagnosticClipped);

/// <summary>The model's observed citations, whether or not they pass admission.</summary>
/// <param name="Facts">Diagnostics for claimed fact citations.</param>
/// <param name="Contexts">Diagnostics for claimed source-context citations.</param>
public sealed record TimelineFactCitationObservation(TimelineFactCitationSet Facts, TimelineFactCitationSet Contexts);

/// <summary>Diagnostic projection of IDs available before final ledger revalidation.</summary>
/// <param name="AvailableFactIds">The bounded list of fact IDs available to cite.</param>
/// <param name="AvailableFactCount">The full available fact count.</param>
/// <param name="ContextEvidenceIds">The bounded list of source-context evidence IDs.</param>
/// <param name="ContextEvidenceCount">The full available context count.</param>
/// <param name="OmittedEntryIds">The bounded list of entries whose contexts were omitted.</param>
/// <param name="OmittedEntryCount">The full omitted-entry count.</param>
/// <param name="EvidenceTruncated">Whether emitted evidence was truncated.</param>
/// <param name="DiagnosticClipped">Whether any diagnostic ID list was clipped.</param>
public sealed record TimelineFactCitationAvailability(
    ImmutableArray<Guid> AvailableFactIds,
    int AvailableFactCount,
    ImmutableArray<Guid> ContextEvidenceIds,
    int ContextEvidenceCount,
    ImmutableArray<Guid> OmittedEntryIds,
    int OmittedEntryCount,
    bool EvidenceTruncated,
    bool DiagnosticClipped);

/// <summary>Diagnostic projection of the final revalidated ledger.</summary>
/// <param name="FactIds">The bounded list of revalidated fact IDs.</param>
/// <param name="FactCount">The full revalidated fact count.</param>
/// <param name="ContextEvidenceIds">The bounded list of revalidated context IDs.</param>
/// <param name="ContextEvidenceCount">The full revalidated context count.</param>
/// <param name="EvidenceTruncated">Whether the ledger reports incomplete evidence.</param>
/// <param name="DiagnosticClipped">Whether an ID list was clipped only for diagnostics.</param>
public sealed record TimelineFactCitationLedger(
    ImmutableArray<Guid> FactIds,
    int FactCount,
    ImmutableArray<Guid> ContextEvidenceIds,
    int ContextEvidenceCount,
    bool EvidenceTruncated,
    bool DiagnosticClipped);

/// <summary>A point-in-time view of citation diagnostics through research and publication.</summary>
/// <param name="Available">IDs offered to the model, when captured.</param>
/// <param name="Observed">The latest observed citations, when captured.</param>
/// <param name="FinalValidationAttempted">Whether final ledger validation started.</param>
/// <param name="FinalLedger">The validated ledger projection, if captured.</param>
/// <param name="PublicationAttempted">Whether response publication started.</param>
/// <param name="Published">Whether the response was marked ready to return.</param>
public sealed record TimelineFactCitationSnapshot(
    TimelineFactCitationAvailability? Available,
    TimelineFactCitationObservation? Observed,
    bool FinalValidationAttempted,
    TimelineFactCitationLedger? FinalLedger,
    bool PublicationAttempted,
    bool Published);

/// <summary>Supply a fresh holder per invocation. Snapshots contain only IDs, counts and fixed phase flags, never raw content.</summary>
public sealed class TimelineFactCitationCapture
{
    private readonly object gate = new();
    private TimelineFactCitationSnapshot snapshot = new(null, null, false, null, false, false);

    /// <summary>The current immutable diagnostics, captured under the same lock as updates.</summary>
    public TimelineFactCitationSnapshot Snapshot
    {
        get
        {
            lock (gate)
                return snapshot;
        }
    }

    /// <summary>Records the IDs and omissions available before final revalidation.</summary>
    internal void Available(TimelineFactCitationCatalog catalog)
    {
        lock (gate) snapshot = snapshot with { Available = new(
            TimelineFactCitationCatalog.Clip(catalog.Facts), catalog.Facts.Count,
            TimelineFactCitationCatalog.Clip(catalog.Contexts), catalog.Contexts.Count,
            TimelineFactCitationCatalog.Clip(catalog.OmittedEntryIds), catalog.OmittedEntryIds.Length, catalog.Truncated,
            catalog.Facts.Count > TimelineFactCitationCatalog.DiagnosticIdLimit || catalog.Contexts.Count > TimelineFactCitationCatalog.DiagnosticIdLimit
                || catalog.OmittedEntryIds.Length > TimelineFactCitationCatalog.DiagnosticIdLimit) };
    }

    /// <summary>Replaces the earlier observation instead of incrementing counts on repeated admission.</summary>
    internal void Observe(TimelineFactCitationObservation observation)
    {
        lock (gate)
            snapshot = snapshot with { Observed = observation };
    }

    /// <summary>Uses the typed result as a fallback when native admission did not record an observation.</summary>
    internal void ObserveTyped(TimelineFactInformationResult result, TimelineFactCitationCatalog catalog)
    {
        lock (gate)
        {
            if (snapshot.Observed is not null || result?.CitedFactIds is null || result.CitedContextEvidenceIds is null) return;
            snapshot = snapshot with { Observed = new(
                TimelineFactCitationCatalog.Summarize(result.CitedFactIds, 0, catalog.Facts),
                TimelineFactCitationCatalog.Summarize(result.CitedContextEvidenceIds, 0, catalog.Contexts)) };
        }
    }

    /// <summary>Marks the start of final ledger validation without reporting success.</summary>
    internal void AttemptFinalValidation()
    {
        lock (gate)
            snapshot = snapshot with { FinalValidationAttempted = true };
    }

    /// <summary>Captures bounded IDs, counts, and truncation flags from the validated ledger.</summary>
    internal void Validated(TimelineFactResearchEvidence ledger)
    {
        lock (gate) snapshot = snapshot with { FinalLedger = new(
            TimelineFactCitationCatalog.Clip(ledger.Facts.Select(x => x.Id)), ledger.Facts.Length,
            TimelineFactCitationCatalog.Clip(ledger.Contexts.Select(x => x.EvidenceId)), ledger.Contexts.Length, ledger.Truncated,
            ledger.Facts.Length > TimelineFactCitationCatalog.DiagnosticIdLimit || ledger.Contexts.Length > TimelineFactCitationCatalog.DiagnosticIdLimit) };
    }

    /// <summary>Marks the start of response publication.</summary>
    internal void AttemptPublication()
    {
        lock (gate)
            snapshot = snapshot with { PublicationAttempted = true };
    }

    /// <summary>Marks a response as ready to return.</summary>
    internal void Published()
    {
        lock (gate)
            snapshot = snapshot with { Published = true };
    }
}
