namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>Immutable capture policy. Content is disclosed by default; pass false for private traces.</summary>
/// <param name="CaptureAgentContent">Whether to enable sensitive content capture in native agent telemetry.</param>
public sealed record AgentTelemetryOptions(bool CaptureAgentContent = true);
