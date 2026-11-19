using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.Framework;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Resolves the existing provider only when an admitted search needs a query vector.</summary>
public sealed class TimelineFactSearchEmbeddingClient(Func<ICustomEmbeddingClient> resolve) : ICustomEmbeddingClient
{
    public Task<float[]> EmbedAsync(string input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return resolve().EmbedAsync(input, ct);
    }

    public static ICustomEmbeddingClient Create(IConfiguration configuration, AgentTelemetryOptions telemetry) =>
        new TimelineFactSearchEmbeddingClient(() =>
        {
            var key = configuration["OPENAI_API_KEY"] ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");
            if (string.IsNullOrWhiteSpace(key)) throw new TimelineFactProviderException("Unavailable");
            return new CustomOpenAIClient(key, transport: null, isolateHarnessFacilities: false, telemetryOptions: telemetry);
        });
}
