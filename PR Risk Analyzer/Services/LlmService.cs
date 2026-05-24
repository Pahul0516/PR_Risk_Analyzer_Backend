using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PR_Risk_Analyzer.Services;

public partial class LlmService : ILlmService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<LlmService> _logger;

    public LlmService(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        ILogger<LlmService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _logger = logger;
    }

    // ── Public API ────────────────────────────────────────────────────────────

    public async Task<string> GenerateJsonAsync(string prompt, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Prompt must not be empty.", nameof(prompt));

        // ── First attempt ─────────────────────────────────────────────────────
        _logger.LogInformation("Sending prompt to LLM (length={Length} chars).", prompt.Length);
        var rawResponse = await CallOllamaAsync(prompt, cancellationToken);
        var cleaned = ExtractJson(rawResponse);

        if (IsValidJson(cleaned))
        {
            _logger.LogInformation("LLM returned valid JSON on first attempt.");
            return cleaned;
        }

        // ── Retry with a stricter prompt ──────────────────────────────────────
        _logger.LogWarning(
            "LLM returned invalid JSON on first attempt. Raw output: {Raw}", rawResponse);

        var retryPrompt = BuildRetryPrompt(rawResponse);
        var retryRaw = await CallOllamaAsync(retryPrompt, cancellationToken);
        var retryCleaned = ExtractJson(retryRaw);

        if (IsValidJson(retryCleaned))
        {
            _logger.LogInformation("LLM returned valid JSON after retry.");
            return retryCleaned;
        }

        _logger.LogError(
            "LLM failed to produce valid JSON after retry. Raw output: {Raw}", retryRaw);

        throw new InvalidOperationException(
            "The LLM did not return valid JSON after two attempts. " +
            $"Last raw output: {retryRaw[..Math.Min(500, retryRaw.Length)]}");
    }

    // ── Private helpers ───────────────────────────────────────────────────────

    private async Task<string> CallOllamaAsync(string prompt, CancellationToken cancellationToken)
    {
        var baseUrl = _configuration["Ollama:BaseUrl"] ?? "http://localhost:11434";
        var model   = _configuration["Ollama:LlmModel"] ?? "qwen2.5-coder:7b";

        var requestBody = new OllamaGenerateRequest(model, prompt, Stream: false, Format: "json");

        HttpResponseMessage response;
        try
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromMinutes(5); // LLM inference can be slow on CPU

            response = await client.PostAsJsonAsync(
                $"{baseUrl}/api/generate", requestBody, cancellationToken);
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
                $"Ollama LLM request failed with HTTP {(int)response.StatusCode}: {errorBody}");
        }

        var result = await response.Content.ReadFromJsonAsync<OllamaGenerateResponse>(
            cancellationToken: cancellationToken);

        if (string.IsNullOrWhiteSpace(result?.Response))
        {
            _logger.LogError("Ollama returned an empty response body.");
            throw new InvalidOperationException("Ollama returned an empty response.");
        }

        _logger.LogDebug("Raw LLM response (length={Length}): {Preview}",
            result.Response.Length,
            result.Response[..Math.Min(200, result.Response.Length)]);

        return result.Response;
    }

    /// <summary>
    /// Strips markdown code fences and finds the outermost JSON object or array.
    /// The LLM sometimes wraps its output in ```json ... ``` even when told not to.
    /// </summary>
    private static string ExtractJson(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        // Remove ```json ... ``` or ``` ... ``` fences
        var stripped = MarkdownFenceRegex().Replace(raw.Trim(), "$1").Trim();

        // Find the first { or [ and last matching } or ]
        var start = stripped.IndexOfAny(['{', '[']);
        if (start == -1)
            return stripped;

        var openChar  = stripped[start];
        var closeChar = openChar == '{' ? '}' : ']';
        var end       = stripped.LastIndexOf(closeChar);

        return end > start ? stripped[start..(end + 1)] : stripped;
    }

    private static bool IsValidJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Builds a second prompt that shows the malformed output back to the model
    /// and asks it to fix it.
    /// </summary>
    private static string BuildRetryPrompt(string malformedOutput) =>
        $"""
        Your previous response was not valid JSON. Here is what you returned:

        {malformedOutput}

        Return ONLY the corrected, valid JSON object. No explanation. No markdown. No code fences. JSON only.
        """;

    // ── Source-generated regex ────────────────────────────────────────────────
    [GeneratedRegex(@"```(?:json)?\s*([\s\S]*?)\s*```", RegexOptions.IgnoreCase)]
    private static partial Regex MarkdownFenceRegex();

    // ── DTOs ──────────────────────────────────────────────────────────────────

    private sealed record OllamaGenerateRequest(
        [property: JsonPropertyName("model")]  string Model,
        [property: JsonPropertyName("prompt")] string Prompt,
        [property: JsonPropertyName("stream")] bool   Stream,
        [property: JsonPropertyName("format")] string Format);

    private sealed class OllamaGenerateResponse
    {
        [JsonPropertyName("response")]
        public string? Response { get; set; }

        [JsonPropertyName("done")]
        public bool Done { get; set; }
    }
}
