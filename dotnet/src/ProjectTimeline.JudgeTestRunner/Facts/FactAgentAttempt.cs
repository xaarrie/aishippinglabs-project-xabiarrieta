using System.Text.Json;
using ProjectTimeline.BusinessLogic;

namespace ProjectTimeline.FactsEvaluator;

public enum FactCaptureStage { NoResponse, Captured, CallbackRejected, CallbackAdmitted }

public sealed record FactResponseCapture(FactCaptureStage Stage, int CallbackCount, string? Text, bool TextTruncated);

/// <summary>One sequential invocation's capture, also readable after native caller cancellation.</summary>
public sealed class FactAttemptCapture
{
    public FactResponseCapture Snapshot { get; internal set; } = new(FactCaptureStage.NoResponse, 0, null, false);
}

public sealed record FactTechnicalFailure
{
    public string Code { get; }
    public string? DiagnosticCode { get; }

    internal FactTechnicalFailure(TimelineFactProviderException error)
    {
        var safe = new TimelineFactProviderException(error.Code, error.DiagnosticCode);
        Code = safe.Code;
        DiagnosticCode = safe.DiagnosticCode;
    }
}

/// <summary>Response is canonical-safe only after the individual production outcome returns successfully.</summary>
public sealed record FactAgentAttempt<TOutcome>(TOutcome? Outcome, JsonElement? Response,
    JsonElement? CallbackAdmittedJson, string? UnadmittedRawText, bool RawTextTruncated,
    FactCaptureStage CaptureStage, int CallbackCount, FactTechnicalFailure? Failure) where TOutcome : class;

internal static class FactAgentAttempts
{
    internal static FactAgentAttempt<TOutcome> Complete<TOutcome>(TOutcome? outcome, FactResponseCapture capture,
        FactTechnicalFailure? failure) where TOutcome : class
    {
        JsonElement? json = null;
        if (capture.Stage == FactCaptureStage.CallbackAdmitted && !capture.TextTruncated && capture.Text is not null)
        {
            try
            {
                using var document = JsonDocument.Parse(capture.Text, new JsonDocumentOptions { MaxDepth = 16 });
                if (document.RootElement.ValueKind == JsonValueKind.Object) json = document.RootElement.Clone();
            }
            catch (JsonException) { /* A callback alone never authorizes a non-object or malformed response. */ }
        }
        var success = outcome is not null && failure is null;
        return new(outcome, success ? json : null, !success ? json : null,
            capture.Stage is FactCaptureStage.Captured or FactCaptureStage.CallbackRejected ? capture.Text : null,
            capture.TextTruncated, capture.Stage, capture.CallbackCount, failure);
    }
}
