namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>Numerical embeddings only; storage-specific vector types belong to persistence.</summary>
public interface ICustomEmbeddingClient
{
    /// <summary>Generates a numerical embedding for the input text, with cancellation.</summary>
    Task<float[]> EmbedAsync(string input, CancellationToken ct);
}
