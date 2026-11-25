using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.Framework;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Resolves the existing provider only when an admitted search needs a query vector.</summary>
/// <param name="resolve">The factory that supplies the embedding client on demand.</param>
public sealed class TimelineFactSearchEmbeddingClient(Func<ICustomEmbeddingClient> resolve) : ICustomEmbeddingClient
{
    /// <summary>Requests an embedding without resolving the client if cancellation was already requested.</summary>
    public Task<float[]> EmbedAsync(string input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return resolve().EmbedAsync(input, ct);
    }

    /// <summary>Creates a deferred embedding client using the configured provider and telemetry policy.</summary>
    public static ICustomEmbeddingClient Create(IConfiguration configuration, AgentTelemetryOptions telemetry) =>
        new TimelineFactSearchEmbeddingClient(() =>
        {
            var key = configuration["OPENAI_API_KEY"] ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");
            if (string.IsNullOrWhiteSpace(key))
                throw new TimelineFactProviderException("Unavailable");

            // Resolve configuration only when the search calls EmbedAsync.
            return new CustomOpenAIClient(
                key, transport: null, isolateHarnessFacilities: false, telemetryOptions: telemetry);
        });
}
