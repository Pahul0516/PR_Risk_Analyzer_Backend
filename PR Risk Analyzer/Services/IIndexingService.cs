namespace PR_Risk_Analyzer.Services;

public interface IIndexingService
{
    /// <summary>
    /// Chunks every supported file in the demo repo, embeds each chunk,
    /// and upserts them into Qdrant.  Safe to call multiple times — upsert is idempotent.
    /// </summary>
    Task IndexRepositoryAsync(CancellationToken cancellationToken = default);
}
