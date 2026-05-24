using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace PR_Risk_Analyzer.Services;

public class EmbeddingService : IEmbeddingService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<EmbeddingService> _logger;

    public EmbeddingService(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        ILogger<EmbeddingService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Cannot embed empty text.", nameof(text));

        var baseUrl = _configuration["Ollama:BaseUrl"] ?? "http://localhost:11434";
        var model = _configuration["Ollama:EmbeddingModel"] ?? "nomic-embed-text";

        var requestBody = new OllamaEmbeddingRequest(model, text);

        _logger.LogInformation("Requesting embedding from Ollama. Model={Model}, TextLength={Length}",
            model, text.Length);

        var client = _httpClientFactory.CreateClient();

        HttpResponseMessage response;
        try
        {
            response = await client.PostAsJsonAsync(
                $"{baseUrl}/api/embeddings",
                requestBody,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reach Ollama at {BaseUrl}", baseUrl);
            throw new InvalidOperationException(
                $"Could not connect to Ollama at {baseUrl}. Make sure Ollama is running.", ex);
        }

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogError("Ollama returned {Status}: {Body}", (int)response.StatusCode, errorBody);
            throw new InvalidOperationException(
                $"Ollama embedding request failed with HTTP {(int)response.StatusCode}: {errorBody}");
        }

        var result = await response.Content.ReadFromJsonAsync<OllamaEmbeddingResponse>(
            cancellationToken: cancellationToken);

        if (result?.Embedding is null || result.Embedding.Length == 0)
        {
            _logger.LogError("Ollama returned an empty or null embedding vector");
            throw new InvalidOperationException("Ollama returned an empty embedding vector.");
        }

        _logger.LogInformation("Embedding received. Dimensions={Dims}", result.Embedding.Length);
        return result.Embedding;
    }

    // ── Private request / response DTOs ──────────────────────────────────────

    private sealed record OllamaEmbeddingRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("prompt")] string Prompt);

    private sealed class OllamaEmbeddingResponse
    {
        [JsonPropertyName("embedding")]
        public float[] Embedding { get; set; } = [];
    }
}
