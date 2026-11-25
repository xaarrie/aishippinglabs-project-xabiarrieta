namespace ProjectTimeline.BusinessLogic;

/// <summary>Server configuration only. Bounds may be lowered, never raised by model arguments.</summary>
public sealed class TimelineFactResearchOptions
{
    /// <summary>Maximum model calls allowed in a research operation.</summary>
    public int MaxModelCalls { get; }

    /// <summary>Maximum tool calls allowed in a research operation.</summary>
    public int MaxToolCalls { get; }

    /// <summary>Cap on attempted standalone searches, including failed argument binding.</summary>
    public int? MaxSearchQueries => Math.Min(4, MaxToolCalls);

    /// <summary>Maximum distinct facts allowed in tool evidence.</summary>
    public int MaxDistinctFacts { get; }

    /// <summary>Maximum hits returned by one search.</summary>
    public int MaxHitsPerSearch { get; }

    /// <summary>Legacy response bound for the number of source contexts; not a separate cap.</summary>
    public int MaxSourceContexts => MaxDistinctFacts;

    /// <summary>Legacy response bound for one source context, derived from the overall evidence cap.</summary>
    public int MaxCharsPerContext => MaxTotalSerializedToolEvidenceChars;

    /// <summary>Legacy response bound for all source contexts, derived from the overall evidence cap.</summary>
    public int MaxTotalSourceContextChars => MaxTotalSerializedToolEvidenceChars;

    /// <summary>Maximum characters of serialized tool evidence.</summary>
    public int MaxTotalSerializedToolEvidenceChars { get; }

    /// <summary>Maximum output tokens requested for the model response.</summary>
    public int MaxOutputTokens { get; }

    /// <summary>Time budget for the research operation.</summary>
    public TimeSpan Deadline { get; }

    /// <summary>Creates server-owned budgets and rejects limits outside the supported ranges.</summary>
    public TimelineFactResearchOptions(int maxModelCalls = 20, int maxToolCalls = 20,
        int maxDistinctFacts = 40, int maxHitsPerSearch = 10,
        int maxTotalSerializedToolEvidenceChars = 32000, int maxOutputTokens = 1500, TimeSpan? deadline = null)
    {
        MaxModelCalls = Bound(maxModelCalls, 20, nameof(maxModelCalls));
        MaxToolCalls = Bound(maxToolCalls, 20, nameof(maxToolCalls));
        MaxDistinctFacts = Bound(maxDistinctFacts, 40, nameof(maxDistinctFacts));
        MaxHitsPerSearch = Bound(maxHitsPerSearch, 10, nameof(maxHitsPerSearch));
        MaxTotalSerializedToolEvidenceChars = Bound(maxTotalSerializedToolEvidenceChars, 32000, nameof(maxTotalSerializedToolEvidenceChars));
        MaxOutputTokens = Bound(maxOutputTokens, 1500, nameof(maxOutputTokens));
        Deadline = deadline ?? TimeSpan.FromSeconds(60);
        if (Deadline <= TimeSpan.Zero || Deadline > TimeSpan.FromSeconds(60)) throw new ArgumentOutOfRangeException(nameof(deadline));
    }

    /// <summary>Requires a positive limit at or below its hard ceiling.</summary>
    private static int Bound(int value, int maximum, string name) => value is > 0 && value <= maximum
        ? value : throw new ArgumentOutOfRangeException(name);
}

/// <summary>A research failure carrying a code. Callers must not include input, scope IDs, or database or provider messages in that code.</summary>
public sealed class TimelineFactResearchException : InvalidOperationException
{
    /// <summary>Failure code supplied by the research boundary.</summary>
    public string Code { get; }

    /// <summary>Creates a research failure with no inner exception.</summary>
    public TimelineFactResearchException(string code) : this(code, null) { }

    /// <summary>Creates a coded research failure and retains the supplied inner exception, if any.</summary>
    public TimelineFactResearchException(string code, Exception? innerException) : base(code, innerException) => Code = code;
}

/// <summary>Boundary at which a fact operation reported a failure.</summary>
public enum TimelineFactExecutionStage
{
    /// <summary>Initial coverage capture.</summary>
    Coverage,
    /// <summary>Operation setup.</summary>
    Initialization,
    /// <summary>Model invocation.</summary>
    Model,
    /// <summary>Parsing the operation result.</summary>
    ResultParsing,
    /// <summary>Rechecking access or captured evidence.</summary>
    Revalidation,
    /// <summary>Constructing the answer.</summary>
    Synthesis,
    /// <summary>Session handling.</summary>
    Session,
    /// <summary>Fact or context retrieval.</summary>
    Retrieval
}

/// <summary>Validation failures that can prevent a synthesized answer from being delivered.</summary>
public enum TimelineFactSynthesisFailureReason
{
    /// <summary>No synthesis result was returned.</summary>
    MissingResult,
    /// <summary>The result lacked usable answer text.</summary>
    MissingContent,
    /// <summary>The answer exceeded its text limit.</summary>
    ContentTooLong,
    /// <summary>The fact citation collection was missing.</summary>
    MissingFactCitations,
    /// <summary>The context citation collection was missing.</summary>
    MissingContextCitations,
    /// <summary>The fact citation count exceeded its limit.</summary>
    TooManyFactCitations,
    /// <summary>The context citation count exceeded its limit.</summary>
    TooManyContextCitations,
    /// <summary>The answer did not cite any evidence.</summary>
    MissingCitations,
    /// <summary>More than one citation referred to the same fact.</summary>
    DuplicateFactCitations,
    /// <summary>More than one citation referred to the same source context.</summary>
    DuplicateContextCitations,
    /// <summary>A fact citation did not resolve to available evidence.</summary>
    UnknownFactCitation,
    /// <summary>A context citation did not resolve to available evidence.</summary>
    UnknownContextCitation
}

/// <summary>Process-local attribution only; never puts arbitrary exception payloads into serializable Data.</summary>
public static class TimelineFactFailureContext
{
    /// <summary>Stage associated with an exception instance without modifying its payload.</summary>
    /// <param name="Stage">Boundary that first recorded the exception.</param>
    private sealed record Attribution(TimelineFactExecutionStage Stage);

    /// <summary>Tracks exception attribution without keeping exception instances alive.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Exception, Attribution> Stages = new();

    /// <summary>Records the first known stage and returns the same exception instance.</summary>
    public static T Record<T>(T error, TimelineFactExecutionStage stage) where T : Exception
    {
        Stages.GetValue(error, _ => new(stage)); // Preserve an earlier, more specific boundary.
        return error;
    }

    /// <summary>Returns the attributed stage if this exception instance was recorded.</summary>
    public static TimelineFactExecutionStage? Stage(Exception error) => Stages.TryGetValue(error, out var value) ? value.Stage : null;
}
