using System.Data.Common;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.SearchFactsEvaluator;

/// <summary>Identifies the read scope and the evidence coverage observed within it.</summary>
/// <param name="ActorId">Actor whose permissions apply.</param>
/// <param name="TimelineId">Timeline being searched.</param>
/// <param name="ProjectId">Project that owns the timeline.</param>
/// <param name="Role">Actor's role as observed in the database.</param>
/// <param name="Coverage">Evidence coverage in this scope.</param>
public sealed record EvaluationScope(
    Guid ActorId,
    Guid TimelineId,
    Guid ProjectId,
    string Role,
    TimelineFactInformationCoverage Coverage);

/// <summary>Safe projection of a single returned message content item.</summary>
/// <param name="Kind">Content discriminator.</param>
/// <param name="Text">Returned text, for text content.</param>
/// <param name="CallId">Identifier linking a tool call to its result.</param>
/// <param name="Name">Tool name, for a call.</param>
/// <param name="Payload">Projected arguments or result data, when available.</param>
/// <param name="Failed">Whether the tool result reports a failure.</param>
public sealed record CapturedContent(
    string Kind,
    string? Text = null,
    string? CallId = null,
    string? Name = null,
    JsonElement? Payload = null,
    bool? Failed = null);

/// <summary>Returned message with its role and projected contents.</summary>
/// <param name="Role">Role that produced the message.</param>
/// <param name="Contents">Projected content items in response order.</param>
public sealed record CapturedMessage(string Role, IReadOnlyList<CapturedContent> Contents);

/// <summary>Executes a scenario and exposes the observations that belong to that attempt.</summary>
public interface IScenarioSession : IAsyncDisposable
{
    /// <summary>Runs the search for a scenario question.</summary>
    Task<TimelineFactInformationResponse> RunAsync(string question, CancellationToken ct);

    /// <summary>Messages returned by the agent and captured so far.</summary>
    IReadOnlyList<CapturedMessage> Messages { get; }

    /// <summary>Observed agent usage, when available.</summary>
    AgentCostSnapshot? Cost { get; }

    /// <summary>Scope checked for this attempt, if observed.</summary>
    EvaluationScope? ObservedScope => null;

    /// <summary>Supplementary safe diagnostic from the agent loop, if available.</summary>
    AgentFailureDiagnostic? AgentFailure => null;

    /// <summary>Citation-processing observations, if available.</summary>
    TimelineFactCitationSnapshot? CitationDiagnostics => null;
}

/// <summary>Reasons a requested scope cannot be used for capture.</summary>
public enum ScopeFailure
{
    /// <summary>The actor is missing or inactive.</summary>
    ActorUnavailable,
    /// <summary>The timeline could not be resolved.</summary>
    ScopeUnavailable,
    /// <summary>The timeline does not belong to the expected project.</summary>
    ProjectMismatch,
    /// <summary>The scope does not contain accepted valid facts required for capture.</summary>
    NoEligibleFacts
}

/// <summary>Reports a rejected scope without including database or provider details.</summary>
/// <param name="failure">Reason the scope was rejected.</param>
public sealed class ScopeSafetyException(ScopeFailure failure) : Exception
{
    /// <summary>Reason the scope could not be used.</summary>
    public ScopeFailure Failure { get; } = failure;
}

/// <summary>Report-safe summary of a terminal scenario failure.</summary>
/// <param name="Type">Coarse failure category.</param>
/// <param name="Code">Stable code within that category.</param>
public sealed record SafeError(string Type, string Code);

/// <summary>Durable outcome of one attempted scenario.</summary>
/// <param name="RunId">Run that attempted the scenario.</param>
/// <param name="ScenarioId">Run-scoped identifier derived from the scenario ordinal.</param>
/// <param name="InputSha256">Fingerprint of the scenario CSV bytes.</param>
/// <param name="Scenario">Original question and fields.</param>
/// <param name="Scope">Scope observed by the session, or the preflight scope if unavailable.</param>
/// <param name="StartedUtc">UTC time before the attempt.</param>
/// <param name="EndedUtc">UTC time after the attempt.</param>
/// <param name="ElapsedMilliseconds">Elapsed attempt time measured by the stopwatch.</param>
/// <param name="Outcome">Returned, failed, or cancelled status.</param>
/// <param name="Response">Answer returned by a successful attempt.</param>
/// <param name="Messages">Messages captured from returned agent responses.</param>
/// <param name="Cost">Observed agent usage, when available.</param>
/// <param name="Error">Safe terminal failure summary, when applicable.</param>
/// <param name="AgentFailure">Projected execution diagnostics, when available.</param>
/// <param name="CitationDiagnostics">Citation-processing observations, when available.</param>
public sealed record ScenarioOutcome(
    Guid RunId,
    string ScenarioId,
    string InputSha256,
    Scenario Scenario,
    EvaluationScope Scope,
    DateTimeOffset StartedUtc,
    DateTimeOffset EndedUtc,
    double ElapsedMilliseconds,
    string Outcome,
    TimelineFactInformationResponse? Response,
    IReadOnlyList<CapturedMessage> Messages,
    AgentCostSnapshot? Cost,
    SafeError? Error,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AgentFailureDiagnostic? AgentFailure = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TimelineFactCitationSnapshot? CitationDiagnostics = null);

/// <summary>Tracks a capture run's provenance, durable progress, and terminal status.</summary>
public sealed class RunManifest
{
    /// <summary>Version of the manifest format.</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Unique identifier shared by the outcomes in this run.</summary>
    public Guid RunId { get; init; } = Guid.NewGuid();

    /// <summary>Path of the source scenario CSV.</summary>
    public required string InputPath { get; init; }

    /// <summary>Fingerprint of the source bytes.</summary>
    public required string InputSha256 { get; init; }

    /// <summary>Scope verified before execution.</summary>
    public required EvaluationScope Scope { get; init; }

    /// <summary>Model identifier recorded for the capture run.</summary>
    public string Model { get; init; } = ProjectTimeline.BusinessLogic.Agents.Framework.AgentModelPolicy.ChatModel;

    /// <summary>Number of scenarios in the input.</summary>
    public required int ScenarioCount { get; init; }

    /// <summary>UTC time when the manifest was created.</summary>
    public DateTimeOffset StartedUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>UTC time when the runner finalized the manifest, if it reached finalization.</summary>
    public DateTimeOffset? EndedUtc { get; set; }

    /// <summary>Completion status, defaulting to interrupted until completion is established.</summary>
    public string Status { get; set; } = "Interrupted";

    /// <summary>Number of outcome rows flushed to disk.</summary>
    public int Persisted { get; set; }

    /// <summary>Persisted rows with a returned response outcome.</summary>
    public int Returned { get; set; }

    /// <summary>Persisted rows with a failed outcome.</summary>
    public int Failed { get; set; }

    /// <summary>Persisted rows with a cancelled outcome.</summary>
    public int Cancelled { get; set; }

    /// <summary>Number of planned scenarios not represented by a persisted row.</summary>
    public int Unstarted => ScenarioCount - Persisted;

    /// <summary>Cost snapshots in persisted row order, including nulls for missing observations.</summary>
    public List<AgentCostSnapshot?> ObservedCostSessions { get; } = [];

    /// <summary>Report text explaining what message capture does and does not retain.</summary>
    public string CapturePolicy { get; init; } = "Returned agent messages only; no streaming, wire payloads, headers, or arbitrary exception details. Mid-agent failures may have no returned messages.";
}

/// <summary>Runs legacy search capture and persists each scenario outcome before moving on.</summary>
public static class EvaluationRunner
{
    /// <summary>JSON options shared by capture reports and console summaries.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Returns the manifest sidecar path for a JSONL output path.</summary>
    public static string ManifestPath(string output) => output + ".manifest.json";

    /// <summary>Requires a new adjacent JSONL path and a new manifest path.</summary>
    public static void ValidateOutput(string input, string output)
    {
        input = Path.GetFullPath(input);
        output = Path.GetFullPath(output);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.GetDirectoryName(input), Path.GetDirectoryName(output), comparison)
            || !output.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || string.Equals(input, output, comparison))
            throw new ArgumentException("Output must be a new adjacent .jsonl file.");
        if (!Directory.Exists(Path.GetDirectoryName(output)))
            throw new IOException("Output directory unavailable.");

        foreach (var path in new[] { output, ManifestPath(output) })
            if (File.Exists(path) || Directory.Exists(path))
                throw new IOException("Output or manifest already exists.");
    }

    /// <summary>Runs capture without a callback for persisted outcomes.</summary>
    public static async Task<RunManifest> RunAsync(
        ScenarioInput input,
        EvaluationScope scope,
        string output,
        Func<IScenarioSession> createSession,
        CancellationToken ct = default) =>
        await RunAsync(input, scope, output, createSession, ct, null);

    /// <summary>Runs one session per attempted scenario and optionally forwards each durable outcome.</summary>
    public static async Task<RunManifest> RunAsync(
        ScenarioInput input,
        EvaluationScope scope,
        string output,
        Func<IScenarioSession> createSession,
        CancellationToken ct,
        Action<ScenarioOutcome>? outcomeSink)
    {
        ValidateOutput(input.Path, output);

        // Reserve BOTH paths before the first model call; CreateNew also protects against races.
        using var results = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var manifestFile = new FileStream(ManifestPath(output), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(results, new UTF8Encoding(false), leaveOpen: true);
        var manifest = new RunManifest
        {
            InputPath = input.Path,
            InputSha256 = input.Sha256,
            Scope = scope,
            ScenarioCount = input.Scenarios.Count
        };

        // Rewrite through the reserved handle; truncate any bytes left from a longer snapshot.
        void SaveManifest()
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
            manifestFile.Position = 0;
            manifestFile.Write(bytes);
            manifestFile.SetLength(bytes.Length);
            manifestFile.Flush(true);
        }

        SaveManifest();
        var interrupted = false;
        try
        {
            foreach (var scenario in input.Scenarios)
            {
                if (ct.IsCancellationRequested)
                    break;

                var started = DateTimeOffset.UtcNow;
                var clock = Stopwatch.StartNew();
                IScenarioSession? session = null;
                TimelineFactInformationResponse? response = null;
                SafeError? error = null;
                AgentFailureDiagnostic? diagnostic = null;
                var outcome = "Returned";
                var stop = false;

                try
                {
                    session = createSession();
                    await using (session)
                    {
                        response = await session.RunAsync(scenario.Question, ct);
                        ct.ThrowIfCancellationRequested();
                    }
                }
                catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
                {
                    outcome = "Cancelled";
                    error = new("Cancellation", "Cancelled");
                    stop = true;
                    diagnostic = AgentFailureDiagnostic.FromException(ex, TimelineFactExecutionStage.Session);
                }
                catch (Exception ex)
                {
                    outcome = "Failed";
                    error = Classify(ex);
                    diagnostic = AgentFailureDiagnostic.FromException(ex, TimelineFactExecutionStage.Session);
                    stop = ex is UnauthorizedAccessException or KeyNotFoundException or ScopeSafetyException or DbException;
                }

                // An SDK-loop observation is supplementary, never the terminal domain authority.
                if (diagnostic is not null && session?.AgentFailure is { } observed)
                {
                    var cause = new AgentFailureCause(observed.Category, observed.ExceptionType, observed.HttpStatus, observed.ProviderCode, observed.Reason);
                    if (diagnostic.CausalChain?.Contains(cause) != true)
                        diagnostic = diagnostic with { AgentObservation = cause };
                }

                clock.Stop();
                var row = new ScenarioOutcome(
                    manifest.RunId,
                    $"{manifest.RunId:N}:{scenario.Ordinal:D4}",
                    input.Sha256,
                    scenario,
                    session?.ObservedScope ?? scope,
                    started,
                    DateTimeOffset.UtcNow,
                    clock.Elapsed.TotalMilliseconds,
                    outcome,
                    outcome == "Returned" ? response : null,
                    session?.Messages ?? [],
                    session?.Cost,
                    error,
                    diagnostic,
                    session?.CitationDiagnostics);

                // Cancellation cannot suppress the active row's durable terminal outcome.
                await writer.WriteLineAsync(JsonSerializer.Serialize(row, Json));
                await writer.FlushAsync();
                results.Flush(true);

                manifest.Persisted++;
                if (outcome == "Returned")
                    manifest.Returned++;
                else if (outcome == "Cancelled")
                    manifest.Cancelled++;
                else
                    manifest.Failed++;
                manifest.ObservedCostSessions.Add(row.Cost);
                SaveManifest();
                outcomeSink?.Invoke(row); // The exact durable final outcome; never create a second session.

                if (stop)
                {
                    interrupted = true;
                    break;
                }
            }

            if (!interrupted && manifest.Persisted == manifest.ScenarioCount && manifest.Cancelled == 0 && !ct.IsCancellationRequested)
                manifest.Status = "Completed";
            return manifest;
        }
        finally
        {
            manifest.EndedUtc = DateTimeOffset.UtcNow;
            SaveManifest();
        }
    }

    /// <summary>Classifies a terminal failure without using exception messages or payloads.</summary>
    public static SafeError Classify(Exception error) => error switch
    {
        ScopeSafetyException e => new("Scope", e.Failure.ToString()),
        UnauthorizedAccessException => new("Authorization", "AccessDenied"),
        KeyNotFoundException => new("Scope", "ScopeUnavailable"),
        DbException => new("Database", "DatabaseUnavailable"),
        TimelineFactInformationTimeoutException or OperationCanceledException => new("Timeout", "DeadlineExceeded"),
        TimelineFactInformationSynthesisException => new("Agent", "SynthesisUnavailable"),
        TimelineFactConflictException => new("Evidence", "EvidenceChanged"),
        _ => new("Execution", "ExecutionFailed")
    };
}
