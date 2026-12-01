using System.Text.Json;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;

namespace ProjectTimeline.FactsEvaluator;

/// <summary>Lifecycle stage of the most recent response callback.</summary>
public enum FactCaptureStage
{
    /// <summary>No callback has been observed.</summary>
    NoResponse,
    /// <summary>Text was recorded before validation completed.</summary>
    Captured,
    /// <summary>The wrapped validator did not complete successfully.</summary>
    CallbackRejected,
    /// <summary>The wrapped validator returned successfully.</summary>
    CallbackAdmitted
}

/// <summary>Bounded response text and callback metadata for a single attempt.</summary>
/// <param name="Stage">Stage of the latest callback.</param>
/// <param name="CallbackCount">Number of callbacks observed so far.</param>
/// <param name="Text">Captured response text, if any.</param>
/// <param name="TextTruncated">Whether the retained text was clipped.</param>
public sealed record FactResponseCapture(FactCaptureStage Stage, int CallbackCount, string? Text, bool TextTruncated);

/// <summary>One sequential invocation's capture, also readable after native caller cancellation.</summary>
public sealed class FactAttemptCapture
{
    /// <summary>Gets the latest capture, even if the invocation did not return an outcome.</summary>
    public FactResponseCapture Snapshot { get; internal set; } = new(FactCaptureStage.NoResponse, 0, null, false);
}

/// <summary>Provider failure represented by codes rather than exception details.</summary>
public sealed record FactTechnicalFailure
{
    /// <summary>Gets the sanitized failure code.</summary>
    public string Code { get; }

    /// <summary>Gets the optional sanitized diagnostic code.</summary>
    public string? DiagnosticCode { get; }

    /// <summary>Normalizes the reported failure through the production code vocabulary.</summary>
    internal FactTechnicalFailure(TimelineFactProviderException error)
    {
        var safe = new TimelineFactProviderException(error.Code, error.DiagnosticCode);
        Code = safe.Code;
        DiagnosticCode = safe.DiagnosticCode;
    }
}

/// <summary>Separates a production outcome from evidence observed at the callback boundary.</summary>
/// <typeparam name="TOutcome">The production operation's outcome type.</typeparam>
/// <param name="Outcome">The typed outcome, when returned.</param>
/// <param name="Response">Successful evaluation response: canonical typed result for verification, admitted wire object for extraction.</param>
/// <param name="CallbackAdmittedJson">A complete admitted object retained only as a diagnostic.</param>
/// <param name="UnadmittedRawText">Bounded text from a pending or rejected callback.</param>
/// <param name="RawTextTruncated">Whether the captured text was clipped.</param>
/// <param name="CaptureStage">Stage of the latest callback.</param>
/// <param name="CallbackCount">Number of observed callbacks.</param>
/// <param name="Failure">Sanitized technical failure, if any.</param>
public sealed record FactAgentAttempt<TOutcome>(
    TOutcome? Outcome,
    JsonElement? Response,
    JsonElement? CallbackAdmittedJson,
    string? UnadmittedRawText,
    bool RawTextTruncated,
    FactCaptureStage CaptureStage,
    int CallbackCount,
    FactTechnicalFailure? Failure) where TOutcome : class;

/// <summary>Converts a completed invocation and its capture into a reportable attempt.</summary>
internal static class FactAgentAttempts
{
    /// <summary>Classifies admitted JSON as a canonical response or a diagnostic.</summary>
    internal static FactAgentAttempt<TOutcome> Complete<TOutcome>(
        TOutcome? outcome, FactResponseCapture capture, FactTechnicalFailure? failure) where TOutcome : class
    {
        JsonElement? json = null;
        if (capture.Stage == FactCaptureStage.CallbackAdmitted && !capture.TextTruncated && capture.Text is not null)
        {
            try
            {
                using var document = JsonDocument.Parse(capture.Text, new JsonDocumentOptions { MaxDepth = 16 });
                // Clone the object before disposing its owning document.
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                    json = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                // A callback alone never authorizes a malformed response.
            }
        }

        var success = outcome is not null && failure is null;
        // Admission remains mandatory. Publish canonical verification IDs without rewriting the captured callback.
        var verification = success && json is not null ? outcome as TimelineFactVerificationOutcome : null;
        var response = verification is null ? json
            : JsonSerializer.SerializeToElement(verification.Result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return new(outcome, success ? response : null, !success ? json : null,
            capture.Stage is FactCaptureStage.Captured or FactCaptureStage.CallbackRejected ? capture.Text : null,
            capture.TextTruncated, capture.Stage, capture.CallbackCount, failure);
    }
}
