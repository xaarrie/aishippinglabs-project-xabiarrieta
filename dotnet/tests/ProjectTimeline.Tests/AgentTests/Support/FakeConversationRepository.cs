using System.Text.Json;

namespace ProjectTimeline.Tests.AgentTests.Support;

/// <summary>Represents an immutable synthetic entry in a timeline's ordered history.</summary>
/// <param name="Id">Unique entry identity.</param>
/// <param name="TimelineId">Timeline that owns the entry.</param>
/// <param name="Sequence">Chronological position within that timeline.</param>
/// <param name="Title">Human-readable entry title.</param>
/// <param name="Content">Source text returned by entry reads.</param>
internal sealed record PersistedConversationEntry(
    Guid Id, Guid TimelineId, int Sequence, string Title, string Content);

/// <summary>Defines membership used to calculate a closed history boundary.</summary>
/// <param name="TimelineId">Timeline the snapshot belongs to.</param>
/// <param name="EntryIds">Entries included in the snapshot.</param>
internal sealed record ConversationSnapshot(Guid TimelineId, IReadOnlyList<Guid> EntryIds);

/// <summary>Records an attempted read independently from the fake's persisted data.</summary>
/// <param name="Function">Fixture operation requested by the caller.</param>
/// <param name="TimelineId">Timeline selected by the adapter.</param>
/// <param name="CurrentEntryId">Entry anchoring the adapter's window.</param>
/// <param name="EntryId">Requested entry for a fetch, or null for an ID list.</param>
internal sealed record ContextRead(string Function, Guid TimelineId, Guid CurrentEntryId, Guid? EntryId = null);

/// <summary>
/// Synthetic persisted context, not an ORM replacement. Entries are immutable, and there is no save API.
/// Anchor selection belongs to each adapter so two reviews cannot change each other's window.
/// </summary>
internal sealed class FakeConversationRepository
{
    /// <summary>Gets a read-only copy of the seeded entries.</summary>
    public IReadOnlyList<PersistedConversationEntry> Entries { get; }

    /// <summary>Gets the copied snapshots, including read-only copies of their member IDs.</summary>
    public IReadOnlyList<ConversationSnapshot> Snapshots { get; }

    /// <summary>Gets the persisted-state baseline used for mutation assertions.</summary>
    public string OriginalState { get; }

    /// <summary>Gets the log of attempted operations, including reads that fail.</summary>
    public List<ContextRead> Reads { get; } = [];

    /// <summary>Gets or sets the optional failure raised for any ID-list request.</summary>
    public Exception? IdListFailure { get; set; }

    /// <summary>Gets failures to inject after a requested entry is found in the allowed window.</summary>
    public Dictionary<Guid, Exception> EntryFailures { get; } = [];

    /// <summary>Copies caller-owned seeds and rejects ambiguous entry identities or ordering.</summary>
    public FakeConversationRepository(
        IEnumerable<PersistedConversationEntry> entries, IEnumerable<ConversationSnapshot>? snapshots = null)
    {
        Entries = Array.AsReadOnly(entries.ToArray());
        Snapshots = Array.AsReadOnly((snapshots ?? []).Select(snapshot => new ConversationSnapshot(
            snapshot.TimelineId, Array.AsReadOnly(snapshot.EntryIds.ToArray()))).ToArray());
        if (Entries.Select(entry => entry.Id).Distinct().Count() != Entries.Count
            || Entries.Select(entry => (entry.TimelineId, entry.Sequence)).Distinct().Count() != Entries.Count)
            throw new ArgumentException("Persisted identities and per-timeline sequences must be unique.");
        OriginalState = CaptureState();
    }

    /// <summary>Serializes persisted seeds only, excluding fault controls and the read log.</summary>
    public string CaptureState() => JsonSerializer.Serialize(new { Entries, Snapshots });

    /// <summary>Creates a window adapter with an independent timeline and anchor, validated on read.</summary>
    public ConversationWindow SelectAnchor(Guid timelineId, Guid currentEntryId)
        => new(this, timelineId, currentEntryId);

    /// <summary>Logs an ID-list read and returns a new list ordered by entry sequence.</summary>
    internal List<Guid> ReadIds(Guid timelineId, Guid currentEntryId)
    {
        Reads.Add(new("get_entry_ids", timelineId, currentEntryId));
        if (IdListFailure is not null)
            throw IdListFailure;
        return Window(timelineId, currentEntryId).Select(entry => entry.Id).ToList();
    }

    /// <summary>Logs an entry read and checks visibility before consulting the per-entry failure control.</summary>
    internal string ReadEntry(Guid timelineId, Guid currentEntryId, Guid entryId)
    {
        Reads.Add(new("fetch_entry", timelineId, currentEntryId, entryId));
        var entry = Window(timelineId, currentEntryId).SingleOrDefault(entry => entry.Id == entryId)
            ?? throw new InvalidOperationException("Entry was not found in the current review context.");
        if (EntryFailures.TryGetValue(entryId, out var failure))
            throw failure;
        return entry.Content;
    }

    /// <summary>Resolves readable entries after the latest valid prior snapshot and through the anchor.</summary>
    private IEnumerable<PersistedConversationEntry> Window(Guid timelineId, Guid currentEntryId)
    {
        var current = Entries.SingleOrDefault(entry => entry.TimelineId == timelineId && entry.Id == currentEntryId)
            ?? throw new InvalidOperationException("Current entry was not found in the selected timeline.");
        // Ignore entire malformed/current/future snapshots when selecting fixture context.
        var boundary = Snapshots.Where(snapshot => snapshot.TimelineId == timelineId && snapshot.EntryIds.Count > 0)
            .Where(snapshot => snapshot.EntryIds.All(id => Entries.Any(entry => entry.Id == id && entry.TimelineId == timelineId)))
            .Select(snapshot => snapshot.EntryIds.Max(id => Entries.Single(entry => entry.Id == id).Sequence))
            .Where(maximum => maximum < current.Sequence)
            .Select(maximum => (int?)maximum)
            .Max();
        return Entries.Where(entry => entry.TimelineId == timelineId && entry.Sequence <= current.Sequence
                && (!boundary.HasValue || entry.Sequence > boundary.Value))
            .OrderBy(entry => entry.Sequence);
    }
}

/// <summary>Read-only fixture window; not an agent tool or a production retrieval contract.</summary>
/// <param name="repository">Read source that owns the seed and failure controls.</param>
/// <param name="timelineId">Timeline selected for this adapter.</param>
/// <param name="currentEntryId">Inclusive upper bound for this adapter's reads.</param>
internal sealed class ConversationWindow(
    FakeConversationRepository repository, Guid timelineId, Guid currentEntryId)
{
    /// <summary>Lists the visible entries in chronological order.</summary>
    public Task<List<Guid>> get_entry_ids() => Task.FromResult(repository.ReadIds(timelineId, currentEntryId));

    /// <summary>Loads an entry's source text only if the entry is visible through this adapter.</summary>
    public Task<string> fetch_entry(Guid entryId)
        => Task.FromResult(repository.ReadEntry(timelineId, currentEntryId, entryId));
}
