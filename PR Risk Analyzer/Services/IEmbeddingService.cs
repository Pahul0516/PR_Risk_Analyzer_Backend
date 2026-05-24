namespace PR_Risk_Analyzer.Services;

public interface IEmbeddingService
{
    /// <summary>
    /// Converts <paramref name="text"/> into a dense vector using the
    /// configured Ollama embedding model (nomic-embed-text → 768 floats).
    /// </summary>
    Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken = default);
}
