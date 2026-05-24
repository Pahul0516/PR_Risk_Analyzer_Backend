using System.Security.Cryptography;
using System.Text;   // Encoding — still used by ValidateSignature
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using PR_Risk_Analyzer.Services;


namespace PR_Risk_Analyzer.Controllers;

/// <summary>GitHub webhook receiver.</summary>
[ApiController]
[Route("api/webhook")]
[Produces("application/json")]
public class WebhookController : ControllerBase
{
    private readonly AnalysisQueue _queue;
    private readonly IConfiguration _configuration;
    private readonly ILogger<WebhookController> _logger;

    public WebhookController(
        AnalysisQueue queue,
        IConfiguration configuration,
        ILogger<WebhookController> logger)
    {
        _queue         = queue;
        _configuration = configuration;
        _logger        = logger;
    }

    /// <summary>Receive a GitHub webhook event.</summary>
    /// <remarks>
    /// Validates the <c>X-Hub-Signature-256</c> HMAC header, then fires analysis
    /// asynchronously for <c>pull_request</c> events with action <c>opened</c> or <c>synchronize</c>.
    ///
    /// Configure this URL in your GitHub repo → Settings → Webhooks.
    /// For local dev, use **ngrok** to expose localhost: `ngrok http 5000`
    /// </remarks>
    /// <response code="200">Webhook accepted (analysis running in background).</response>
    /// <response code="401">Invalid or missing HMAC signature.</response>
    /// <response code="400">Payload could not be parsed.</response>
    [HttpPost("github")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReceiveAsync()
    {
        // ── 1. Read raw body bytes (needed for HMAC before JSON parsing) ───────
        Request.EnableBuffering();
        byte[] rawBody;
        using (var ms = new MemoryStream())
        {
            await Request.Body.CopyToAsync(ms);
            rawBody = ms.ToArray();
        }

        // ── 2. Validate HMAC-SHA256 signature ─────────────────────────────────
        if (!ValidateSignature(rawBody, out var sigError))
        {
            _logger.LogWarning("Webhook signature validation failed: {Reason}", sigError);
            return Unauthorized(new { error = sigError });
        }

        // ── 3. Check event type ────────────────────────────────────────────────
        var eventType = Request.Headers["X-GitHub-Event"].FirstOrDefault();
        if (eventType != "pull_request")
        {
            _logger.LogInformation("Ignoring GitHub event type: {EventType}", eventType);
            return Ok(new { message = $"Event type '{eventType}' ignored." });
        }

        // ── 4. Parse payload ───────────────────────────────────────────────────
        GitHubWebhookPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<GitHubWebhookPayload>(
                rawBody, JsonOptions);
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse GitHub webhook payload.");
            return BadRequest(new { error = "Invalid JSON payload." });
        }

        if (payload?.PullRequest is null)
        {
            _logger.LogWarning("Webhook payload missing pull_request object.");
            return BadRequest(new { error = "Payload is missing pull_request." });
        }

        // ── 5. Filter by action ────────────────────────────────────────────────
        if (payload.Action is not ("opened" or "synchronize"))
        {
            _logger.LogInformation("Ignoring pull_request action: {Action}", payload.Action);
            return Ok(new { message = $"Action '{payload.Action}' ignored." });
        }

        var prNumber = payload.PullRequest.Number;
        _logger.LogInformation(
            "Received pull_request.{Action} for PR #{PrNumber} — queuing analysis.",
            payload.Action, prNumber);

        // ── 6. Enqueue for background processing — respond immediately ─────────
        _queue.Enqueue(prNumber);

        return Ok(new { message = $"Webhook received. Analysis for PR #{prNumber} queued." });
    }

    /// <summary>
    /// Validates the X-Hub-Signature-256 header using HMAC-SHA256.
    /// Returns true when:
    ///   - the secret is configured AND the signature matches, OR
    ///   - the secret is not configured (permissive dev mode — logged as a warning).
    /// </summary>
    private bool ValidateSignature(byte[] body, out string reason)
    {
        var secret = _configuration["GitHub:WebhookSecret"];

        if (string.IsNullOrWhiteSpace(secret))
        {
            _logger.LogWarning(
                "GitHub:WebhookSecret is not configured — skipping HMAC validation (dev mode).");
            reason = string.Empty;
            return true;
        }

        var signatureHeader = Request.Headers["X-Hub-Signature-256"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(signatureHeader))
        {
            reason = "Missing X-Hub-Signature-256 header.";
            return false;
        }

        // Compute expected signature
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var hash     = HMACSHA256.HashData(keyBytes, body);
        var expected = "sha256=" + Convert.ToHexString(hash).ToLowerInvariant();

        // Timing-safe comparison to prevent timing attacks
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var actualBytes   = Encoding.UTF8.GetBytes(signatureHeader);

        if (!CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
        {
            reason = "Signature mismatch.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    // ── JSON options ──────────────────────────────────────────────────────────

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    // ── Payload DTOs ──────────────────────────────────────────────────────────

    private sealed class GitHubWebhookPayload
    {
        [JsonPropertyName("action")]
        public string? Action { get; set; }

        [JsonPropertyName("number")]
        public int Number { get; set; }

        [JsonPropertyName("pull_request")]
        public GitHubPullRequestPayload? PullRequest { get; set; }
    }

    private sealed class GitHubPullRequestPayload
    {
        [JsonPropertyName("number")]
        public int Number { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }
    }
}
