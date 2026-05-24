using Microsoft.AspNetCore.Mvc;

namespace PR_Risk_Analyzer.Controllers;

/// <summary>Connectivity health checks for dependent services.</summary>
[ApiController]
[Route("api/[controller]")]
[Produces("application/json")]
public class HealthController : ControllerBase
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<HealthController> _logger;
    private readonly IHttpClientFactory _httpClientFactory;

    public HealthController(
        IConfiguration configuration,
        ILogger<HealthController> logger,
        IHttpClientFactory httpClientFactory)
    {
        _configuration = configuration;
        _logger = logger;
        _httpClientFactory = httpClientFactory;
    }

    /// <summary>Check Ollama and Qdrant connectivity.</summary>
    /// <remarks>
    /// Returns <c>200 OK</c> when both services are reachable, <c>503</c> when one or more are down.
    /// Run this first to confirm the environment is ready before calling any analysis endpoint.
    /// </remarks>
    /// <response code="200">Both Ollama and Qdrant are reachable.</response>
    /// <response code="503">One or more dependent services are unreachable.</response>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetAsync(CancellationToken cancellationToken)
    {
        var ollamaStatus = await CheckOllamaAsync(cancellationToken);
        var qdrantStatus = await CheckQdrantAsync(cancellationToken);

        // Explicitly unwrap tuples into anonymous objects — System.Text.Json does not
        // serialize ValueTuple fields (only properties), so tuples come out as {}.
        var result = new
        {
            status    = ollamaStatus.ok && qdrantStatus.ok ? "healthy" : "degraded",
            timestamp = DateTime.UtcNow,
            ollama = new
            {
                reachable = ollamaStatus.ok,
                message   = ollamaStatus.message
            },
            qdrant = new
            {
                reachable = qdrantStatus.ok,
                message   = qdrantStatus.message
            }
        };

        _logger.LogInformation("Health check: Ollama={OllamaOk}, Qdrant={QdrantOk}",
            ollamaStatus.ok, qdrantStatus.ok);

        return result.status == "healthy" ? Ok(result) : StatusCode(503, result);
    }

    private async Task<(bool ok, string message)> CheckOllamaAsync(CancellationToken cancellationToken)
    {
        try
        {
            var baseUrl = _configuration["Ollama:BaseUrl"] ?? "http://localhost:11434";
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(5);

            var response = await client.GetAsync($"{baseUrl}/api/tags", cancellationToken);
            return response.IsSuccessStatusCode
                ? (true, "reachable")
                : (false, $"HTTP {(int)response.StatusCode}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Ollama health check failed: {Message}", ex.Message);
            return (false, ex.Message);
        }
    }

    private async Task<(bool ok, string message)> CheckQdrantAsync(CancellationToken cancellationToken)
    {
        try
        {
            var host = _configuration["Qdrant:Host"] ?? "localhost";
            var port = _configuration.GetValue<int>("Qdrant:Port", 6333);
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(5);

            var response = await client.GetAsync($"http://{host}:{port}/healthz", cancellationToken);
            return response.IsSuccessStatusCode
                ? (true, "reachable")
                : (false, $"HTTP {(int)response.StatusCode}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Qdrant health check failed: {Message}", ex.Message);
            return (false, ex.Message);
        }
    }
}
