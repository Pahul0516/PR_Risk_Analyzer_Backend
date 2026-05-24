using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PR_Risk_Analyzer.Data;
using PR_Risk_Analyzer.Models;
using PR_Risk_Analyzer.Services;

namespace PR_Risk_Analyzer.Controllers;

/// <summary>Manage and trigger pull request risk analysis.</summary>
[ApiController]
[Route("api/pullrequests")]
[Produces("application/json")]
public class PullRequestController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IRiskAnalysisService _analysisService;
    private readonly IGitHubService _gitHubService;
    private readonly ILogger<PullRequestController> _logger;

    public PullRequestController(
        AppDbContext db,
        IRiskAnalysisService analysisService,
        IGitHubService gitHubService,
        ILogger<PullRequestController> logger)
    {
        _db              = db;
        _analysisService = analysisService;
        _gitHubService   = gitHubService;
        _logger          = logger;
    }

    // ── GET /api/pullrequests ─────────────────────────────────────────────────

    /// <summary>List all analyzed pull requests.</summary>
    /// <remarks>Returns a lightweight summary (no raw LLM output), newest first.</remarks>
    /// <response code="200">List of risk card summaries.</response>
    [HttpGet]
    [ProducesResponseType(typeof(List<RiskCardSummaryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListAsync(CancellationToken cancellationToken)
    {
        var cards = await _db.RiskCards
            .AsNoTracking()
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => RiskCardSummaryDto.FromEntity(c))
            .ToListAsync(cancellationToken);

        return Ok(cards);
    }

    // ── GET /api/pullrequests/{id} ────────────────────────────────────────────

    /// <summary>Get the full risk card for a single analyzed PR.</summary>
    /// <remarks>Includes all risk factors, contextual insights, suggestions, and suggested reviewers.</remarks>
    /// <param name="id">The database ID of the risk card (returned by the analyze endpoint).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <response code="200">Full risk card detail.</response>
    /// <response code="404">No risk card found with this ID.</response>
    [HttpGet("{id:int}")]
    [ProducesResponseType(typeof(RiskCardDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetAsync(int id, CancellationToken cancellationToken)
    {
        var card = await _db.RiskCards
            .AsNoTracking()
            .Include(c => c.RiskFactors)
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (card is null)
            return NotFound(new ProblemDetails
            {
                Title  = "Risk card not found.",
                Detail = $"No risk card with id {id} exists.",
                Status = StatusCodes.Status404NotFound
            });

        return Ok(RiskCardDetailDto.FromEntity(card));
    }

    // ── POST /api/pullrequests/analyze ────────────────────────────────────────

    /// <summary>Manually trigger risk analysis for a pull request.</summary>
    /// <remarks>
    /// Runs the full pipeline synchronously:
    /// **fetch PR from GitHub → embed diff → RAG search → LLM → persist → post GitHub comment**
    ///
    /// Expect this to take 30–120 seconds depending on Ollama performance.
    /// </remarks>
    /// <response code="201">Analysis complete. Returns the full risk card.</response>
    /// <response code="400">Invalid request (e.g. prNumber ≤ 0).</response>
    /// <response code="502">Analysis failed — Ollama or GitHub unreachable.</response>
    [HttpPost("analyze")]
    [ProducesResponseType(typeof(RiskCardDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> AnalyzeAsync(
        [FromBody] AnalyzeRequest request,
        CancellationToken cancellationToken)
    {
        if (request.PrNumber <= 0)
            return BadRequest(new ProblemDetails
            {
                Title  = "Invalid PR number.",
                Detail = "prNumber must be a positive integer.",
                Status = StatusCodes.Status400BadRequest
            });

        _logger.LogInformation("Manual analysis requested for PR #{PrNumber}", request.PrNumber);

        RiskCard riskCard;
        try
        {
            riskCard = await _analysisService.AnalyzePullRequestAsync(
                request.PrNumber, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Analysis failed for PR #{PrNumber}", request.PrNumber);
            return StatusCode(StatusCodes.Status502BadGateway, new ProblemDetails
            {
                Title  = "Analysis failed.",
                Detail = ex.Message,
                Status = StatusCodes.Status502BadGateway
            });
        }

        // Post comment to GitHub (best-effort — don't fail the response if it errors)
        try
        {
            var comment = FormatRiskCardComment(riskCard);
            await _gitHubService.PostCommentAsync(request.PrNumber, comment, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Could not post GitHub comment for PR #{PrNumber} — analysis result still returned.",
                request.PrNumber);
        }

        // Reload with RiskFactors for the full DTO
        var cardWithFactors = await _db.RiskCards
            .AsNoTracking()
            .Include(c => c.RiskFactors)
            .FirstAsync(c => c.Id == riskCard.Id, cancellationToken);

        // ASP.NET Core strips the "Async" suffix when registering action names,
        // so we must pass "Get" (not nameof(GetAsync) which yields "GetAsync").
        return CreatedAtAction(
            "Get",
            new { id = riskCard.Id },
            RiskCardDetailDto.FromEntity(cardWithFactors));
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string FormatRiskCardComment(RiskCard card)
    {
        var emoji = card.RiskLevel switch
        {
            "low"      => "🟢",
            "medium"   => "🟡",
            "high"     => "🔴",
            "critical" => "🚨",
            _          => "⚪"
        };

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"## {emoji} PR Risk Analysis — Score: **{card.RiskScore:F1}/10** ({card.RiskLevel.ToUpperInvariant()})");
        sb.AppendLine();
        sb.AppendLine("| Stat | Value |");
        sb.AppendLine("|------|-------|");
        sb.AppendLine($"| Files changed | {card.FilesChanged} |");
        sb.AppendLine($"| Lines added   | +{card.LinesAdded} |");
        sb.AppendLine($"| Lines removed | -{card.LinesRemoved} |");
        sb.AppendLine($"| Test coverage | {(card.HasTestCoverage ? "✅ Yes" : "❌ No")} |");

        if (card.RiskFactors.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### ⚠️ Risk Factors");
            foreach (var rf in card.RiskFactors)
                sb.AppendLine($"- **[{rf.Category}]** {rf.Description} *(severity: {rf.Severity})*");
        }

        if (card.ContextualInsights.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### 🔍 Contextual Insights");
            foreach (var insight in card.ContextualInsights)
                sb.AppendLine($"- {insight}");
        }

        if (card.Suggestions.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### 💡 Suggestions");
            foreach (var s in card.Suggestions)
                sb.AppendLine($"- {s}");
        }

        if (card.SuggestedReviewers.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"### 👥 Suggested Reviewers: {string.Join(", ", card.SuggestedReviewers)}");
        }

        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine("*Generated by PR Risk Analyzer*");
        return sb.ToString();
    }
}
