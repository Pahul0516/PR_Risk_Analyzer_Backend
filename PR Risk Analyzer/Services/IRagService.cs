using PR_Risk_Analyzer.Models;

namespace PR_Risk_Analyzer.Services;

public interface IRagService
{
    /// <summary>
    /// Embeds <paramref name="query"/> and returns the top-<paramref name="topK"/>
    /// code chunks from Qdrant that are most semantically similar to it.
    /// </summary>
    Task<IReadOnlyList<CodeChunk>> GetRelevantChunksAsync(
        string query,
        int topK = 5,
        CancellationToken cancellationToken = default);
}
