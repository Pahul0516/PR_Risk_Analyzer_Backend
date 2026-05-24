using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PR_Risk_Analyzer.Models;

namespace PR_Risk_Analyzer.Services;

public class VectorStoreService : IVectorStoreService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<VectorStoreService> _logger;

    // nomic-embed-text always returns 768-dimensional vectors
    private const int VectorSize = 768;

    public VectorStoreService(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        ILogger<VectorStoreService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _logger = logger;
    }

    // ── Public API ────────────────────────────────────────────────────────────

    public async Task EnsureCollectionAsync(CancellationToken cancellationToken = default)
    {
        var collectionName = CollectionName;
        var client = CreateClient();

        // Check if collection already exists
        var checkResponse = await client.GetAsync(
            $"{BaseUrl}/collections/{collectionName}", cancellationToken);

        if (checkResponse.IsSuccessStatusCode)
        {
            _logger.LogInformation("Qdrant collection '{Collection}' already exists.", collectionName);
            return;
        }

        if (checkResponse.StatusCode != System.Net.HttpStatusCode.NotFound)
        {
            var body = await checkResponse.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException(
                $"Unexpected response from Qdrant while checking collection: {(int)checkResponse.StatusCode} {body}");
        }

        // Create the collection
        _logger.LogInformation("Creating Qdrant collection '{Collection}' (size={Size}, distance=Cosine).",
            collectionName, VectorSize);

        var createRequest = new
        {
            vectors = new
            {
                size = VectorSize,
                distance = "Cosine"
            }
        };

        var createResponse = await client.PutAsJsonAsync(
            $"{BaseUrl}/collections/{collectionName}", createRequest, cancellationToken);

        if (!createResponse.IsSuccessStatusCode)
        {
            var body = await createResponse.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException(
                $"Failed to create Qdrant collection '{collectionName}': {(int)createResponse.StatusCode} {body}");
        }

        _logger.LogInformation("Qdrant collection '{Collection}' created successfully.", collectionName);
    }

    public async Task UpsertAsync(CodeChunk chunk, float[] vector, CancellationToken cancellationToken = default)
    {
        if (vector.Length != VectorSize)
            throw new ArgumentException(
                $"Expected vector of size {VectorSize}, got {vector.Length}.", nameof(vector));

        var pointId = ComputePointId(chunk.FilePath, chunk.StartLine);

        var upsertRequest = new
        {
            points = new[]
            {
                new
                {
                    id = pointId,
                    vector,
                    payload = new
                    {
                        file_path  = chunk.FilePath,
                        start_line = chunk.StartLine,
                        end_line   = chunk.EndLine,
                        language   = chunk.Language,
                        content    = chunk.Content
                    }
                }
            }
        };

        var client = CreateClient();
        var response = await client.PutAsJsonAsync(
            $"{BaseUrl}/collections/{CollectionName}/points",
            upsertRequest,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogError("Qdrant upsert failed for {File}:{Line} — {Status} {Body}",
                chunk.FilePath, chunk.StartLine, (int)response.StatusCode, body);
            throw new InvalidOperationException(
                $"Qdrant upsert failed: {(int)response.StatusCode} {body}");
        }

        _logger.LogDebug("Upserted chunk {File}:{Start}-{End} (id={Id})",
            chunk.FilePath, chunk.StartLine, chunk.EndLine, pointId);
    }

    public async Task<IReadOnlyList<CodeChunk>> SearchAsync(
        float[] queryVector, int topK = 5, CancellationToken cancellationToken = default)
    {
        var searchRequest = new
        {
            vector = queryVector,
            limit = topK,
            with_payload = true
        };

        var client = CreateClient();
        var response = await client.PostAsJsonAsync(
            $"{BaseUrl}/collections/{CollectionName}/points/search",
            searchRequest,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogError("Qdrant search failed — {Status} {Body}", (int)response.StatusCode, body);
            throw new InvalidOperationException(
                $"Qdrant search failed: {(int)response.StatusCode} {body}");
        }

        var searchResult = await response.Content.ReadFromJsonAsync<QdrantSearchResponse>(
            cancellationToken: cancellationToken);

        if (searchResult?.Result is null)
            return [];

        var chunks = searchResult.Result
            .Where(r => r.Payload is not null)
            .Select(r => new CodeChunk
            {
                FilePath  = r.Payload!.FilePath  ?? string.Empty,
                StartLine = r.Payload.StartLine,
                EndLine   = r.Payload.EndLine,
                Language  = r.Payload.Language   ?? string.Empty,
                Content   = r.Payload.Content    ?? string.Empty
            })
            .ToList();

        _logger.LogInformation("Qdrant search returned {Count} results (topK={TopK}).", chunks.Count, topK);
        return chunks;
    }

    public async Task<bool> IsCollectionEmptyAsync(CancellationToken cancellationToken = default)
    {
        var countRequest = new { exact = true };
        var client = CreateClient();

        var response = await client.PostAsJsonAsync(
            $"{BaseUrl}/collections/{CollectionName}/points/count",
            countRequest,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Could not get point count from Qdrant — assuming empty.");
            return true;
        }

        var result = await response.Content.ReadFromJsonAsync<QdrantCountResponse>(
            cancellationToken: cancellationToken);

        var count = result?.Result?.Count ?? 0;
        _logger.LogInformation("Qdrant collection '{Collection}' has {Count} points.", CollectionName, count);
        return count == 0;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private string BaseUrl
    {
        get
        {
            var host = _configuration["Qdrant:Host"] ?? "localhost";
            var port = _configuration.GetValue<int>("Qdrant:Port", 6333);
            return $"http://{host}:{port}";
        }
    }

    private string CollectionName =>
        _configuration["Qdrant:CollectionName"] ?? "repo_chunks";

    private HttpClient CreateClient()
    {
        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(30);
        return client;
    }

    /// <summary>
    /// Produces a stable, unsigned 64-bit ID for a chunk based on its file path and start line.
    /// Re-indexing the same file produces the same IDs, so upsert is idempotent.
    /// </summary>
    private static ulong ComputePointId(string filePath, int startLine)
    {
        var input = $"{filePath}:{startLine}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return BitConverter.ToUInt64(hash, 0);
    }

    // ── Qdrant response DTOs ──────────────────────────────────────────────────

    private sealed class QdrantSearchResponse
    {
        [JsonPropertyName("result")]
        public List<QdrantSearchHit>? Result { get; set; }
    }

    private sealed class QdrantSearchHit
    {
        [JsonPropertyName("id")]
        public ulong Id { get; set; }

        [JsonPropertyName("score")]
        public float Score { get; set; }

        [JsonPropertyName("payload")]
        public QdrantPayload? Payload { get; set; }
    }

    private sealed class QdrantCountResponse
    {
        [JsonPropertyName("result")]
        public QdrantCountResult? Result { get; set; }
    }

    private sealed class QdrantCountResult
    {
        [JsonPropertyName("count")]
        public long Count { get; set; }
    }

    private sealed class QdrantPayload
    {
        [JsonPropertyName("file_path")]
        public string? FilePath { get; set; }

        [JsonPropertyName("start_line")]
        public int StartLine { get; set; }

        [JsonPropertyName("end_line")]
        public int EndLine { get; set; }

        [JsonPropertyName("language")]
        public string? Language { get; set; }

        [JsonPropertyName("content")]
        public string? Content { get; set; }
    }
}
