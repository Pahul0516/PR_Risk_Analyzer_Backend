using PR_Risk_Analyzer.Models;

namespace PR_Risk_Analyzer.Services;

public class RagService : IRagService
{
    private readonly IEmbeddingService _embeddingService;
    private readonly IVectorStoreService _vectorStoreService;
    private readonly ILogger<RagService> _logger;

    // nomic-embed-text supports up to 8 192 tokens (~32 000 chars).
    // We cap the query at 6 000 chars to stay safely within limits and keep
    // embedding latency predictable.
    private const int MaxQueryChars = 6_000;

    public RagService(
        IEmbeddingService embeddingService,
        IVectorStoreService vectorStoreService,
        ILogger<RagService> logger)
    {
        _embeddingService   = embeddingService;
        _vectorStoreService = vectorStoreService;
        _logger             = logger;
    }

    public async Task<IReadOnlyList<CodeChunk>> GetRelevantChunksAsync(
        string query,
        int topK = 5,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            _logger.LogWarning("RAG query is empty — returning no chunks.");
            return [];
        }

        // Truncate if the diff is enormous
        var effectiveQuery = query;
        if (query.Length > MaxQueryChars)
        {
            effectiveQuery = query[..MaxQueryChars];
            _logger.LogWarning(
                "RAG query truncated from {Original} to {Truncated} chars to fit embedding model limits.",
                query.Length, MaxQueryChars);
        }

        _logger.LogInformation(
            "RAG: embedding query ({Chars} chars), requesting top {TopK} chunks.",
            effectiveQuery.Length, topK);

        // Step 1 — embed the query
        var queryVector = await _embeddingService.EmbedAsync(effectiveQuery, cancellationToken);

        // Step 2 — search Qdrant
        var chunks = await _vectorStoreService.SearchAsync(queryVector, topK, cancellationToken);

        _logger.LogInformation("RAG: retrieved {Count} relevant chunks.", chunks.Count);

        return chunks;
    }
}
