using PR_Risk_Analyzer.Models;

namespace PR_Risk_Analyzer.Services;

public interface IVectorStoreService
{
    /// <summary>Creates the Qdrant collection if it does not already exist.</summary>
    Task EnsureCollectionAsync(CancellationToken cancellationToken = default);

    /// <summary>Stores a code chunk together with its embedding vector.</summary>
    Task UpsertAsync(CodeChunk chunk, float[] vector, CancellationToken cancellationToken = default);

    /// <summary>Returns the top-<paramref name="topK"/> chunks most similar to the query vector.</summary>
    Task<IReadOnlyList<CodeChunk>> SearchAsync(float[] queryVector, int topK = 5, CancellationToken cancellationToken = default);

    /// <summary>Returns true when the collection has no points (i.e. indexing has not run yet).</summary>
    Task<bool> IsCollectionEmptyAsync(CancellationToken cancellationToken = default);
}
