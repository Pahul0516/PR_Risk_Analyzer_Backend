using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using PR_Risk_Analyzer.Data;
using PR_Risk_Analyzer.Models;

namespace PR_Risk_Analyzer.Services;

public class RiskAnalysisService : IRiskAnalysisService
{
    private readonly IGitHubService _gitHubService;
    private readonly IRagService _ragService;
    private readonly ILlmService _llmService;
    private readonly AppDbContext _db;
    private readonly ILogger<RiskAnalysisService> _logger;
    private readonly IWebHostEnvironment _env;

    // How many historical RiskCards to include in the prompt
    private const int HistoryCardLimit = 3;
    // Top-K chunks to retrieve from Qdrant
    private const int RagTopK = 5;

    public RiskAnalysisService(
        IGitHubService gitHubService,
        IRagService ragService,
        ILlmService llmService,
        AppDbContext db,
        ILogger<RiskAnalysisService> logger,
        IWebHostEnvironment env)
    {
        _gitHubService = gitHubService;
        _ragService    = ragService;
        _llmService    = llmService;
        _db            = db;
        _logger        = logger;
        _env           = env;
    }

    // ── Public API ────────────────────────────────────────────────────────────

    public async Task<RiskCard> AnalyzePullRequestAsync(
        int prNumber, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("=== Starting risk analysis for PR #{PrNumber} ===", prNumber);

        // ── Step 1: Fetch PR data from GitHub ─────────────────────────────────
        _logger.LogInformation("Step 1/6 — Fetching PR data from GitHub.");
        var prData = await _gitHubService.GetPullRequestDataAsync(prNumber, cancellationToken);

        // ── Step 2: Retrieve RAG context from Qdrant ──────────────────────────
        _logger.LogInformation("Step 2/6 — Retrieving RAG context.");
        var relevantChunks = await _ragService.GetRelevantChunksAsync(
            prData.Diff, RagTopK, cancellationToken);

        // ── Step 3: Fetch historical RiskCards for the same files ──────────────
        _logger.LogInformation("Step 3/6 — Loading PR history from SQLite.");
        var history = await GetHistoryAsync(prData.ChangedFiles, cancellationToken);

        // ── Step 4: Build the LLM prompt ──────────────────────────────────────
        _logger.LogInformation("Step 4/6 — Building LLM prompt.");
        var prompt = BuildPrompt(prData, relevantChunks, history);

        // ── Step 5: Call the LLM ──────────────────────────────────────────────
        _logger.LogInformation("Step 5/6 — Calling LLM.");
        var rawJson = await _llmService.GenerateJsonAsync(prompt, cancellationToken);

        // ── Step 6: Parse response into RiskCard and persist ──────────────────
        _logger.LogInformation("Step 6/6 — Parsing LLM response and persisting.");
        var riskCard = ParseAndPersist(rawJson, prData);
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "=== Analysis complete for PR #{PrNumber}. Score={Score} Level={Level} ===",
            prNumber, riskCard.RiskScore, riskCard.RiskLevel);

        return riskCard;
    }

    // ── Private helpers ───────────────────────────────────────────────────────

    private async Task<List<RiskCard>> GetHistoryAsync(
        List<string> changedFiles, CancellationToken cancellationToken)
    {
        // Load the most recent cards, then filter in memory for file overlap.
        // SQLite + EF Core don't natively query JSON arrays, so we fetch a
        // reasonable window and filter client-side.
        var recentCards = await _db.RiskCards
            .Include(c => c.RiskFactors)
            .OrderByDescending(c => c.CreatedAt)
            .Take(50)
            .ToListAsync(cancellationToken);

        var changedSet = changedFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);

        return recentCards
            .Where(c => c.ChangedFiles.Any(f => changedSet.Contains(f)))
            .Take(HistoryCardLimit)
            .ToList();
    }

    private string BuildPrompt(
        PullRequestData prData,
        IReadOnlyList<CodeChunk> chunks,
        List<RiskCard> history)
    {
        var templatePath = Path.Combine(
            _env.ContentRootPath, "Prompts", "RiskAnalysisPrompt.txt");

        string template;
        if (File.Exists(templatePath))
        {
            template = File.ReadAllText(templatePath);
        }
        else
        {
            _logger.LogWarning("Prompt template not found at {Path} — using inline fallback.", templatePath);
            template = FallbackPromptTemplate;
        }

        // Format retrieved code chunks
        var chunksSection = chunks.Count == 0
            ? "(no relevant context found in the codebase)"
            : string.Join("\n\n", chunks.Select(c =>
                $"### {c.FilePath} (lines {c.StartLine}–{c.EndLine})\n```{c.Language}\n{c.Content}\n```"));

        // Format history cards
        var historySection = history.Count == 0
            ? "(no previous PRs on these files)"
            : string.Join("\n\n", history.Select(h =>
                $"- PR #{h.PrNumber} \"{h.PrTitle}\" by {h.Author} " +
                $"— Score: {h.RiskScore:F1} ({h.RiskLevel}), " +
                $"Files: {h.FilesChanged}, " +
                $"Risk factors: {string.Join(", ", h.RiskFactors.Select(rf => rf.Category))}"));

        // Truncate diff to keep prompt within a reasonable size
        var diff = prData.Diff.Length > 8_000
            ? prData.Diff[..8_000] + "\n... (diff truncated)"
            : prData.Diff;

        return template
            .Replace("{pr_number}",    prData.Number.ToString())
            .Replace("{pr_title}",     prData.Title)
            .Replace("{pr_author}",    prData.Author)
            .Replace("{files_changed}", prData.FilesChanged.ToString())
            .Replace("{lines_added}",  prData.LinesAdded.ToString())
            .Replace("{lines_removed}", prData.LinesRemoved.ToString())
            .Replace("{diff}",             diff)
            .Replace("{retrieved_chunks}", chunksSection)
            .Replace("{pr_history}",       historySection);
    }

    private RiskCard ParseAndPersist(string rawJson, PullRequestData prData)
    {
        LlmRiskCardResponse? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<LlmRiskCardResponse>(rawJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            // Should not happen — LlmService already validated the JSON,
            // but guard defensively
            _logger.LogError(ex, "Failed to deserialize LLM response into RiskCard. JSON: {Json}", rawJson);
            throw new InvalidOperationException("LLM returned JSON that could not be mapped to a RiskCard.", ex);
        }

        if (parsed is null)
            throw new InvalidOperationException("LLM response deserialized to null.");

        // Clamp and validate
        var score = Math.Clamp(parsed.RiskScore, 0.0, 10.0);
        var level = NormaliseRiskLevel(parsed.RiskLevel, score);

        var riskCard = new RiskCard
        {
            PrNumber          = prData.Number,
            PrTitle           = prData.Title,
            PrUrl             = prData.Url,
            Author            = prData.Author,
            RiskScore         = Math.Round(score, 1),
            RiskLevel         = level,
            FilesChanged      = prData.FilesChanged,
            LinesAdded        = prData.LinesAdded,
            LinesRemoved      = prData.LinesRemoved,
            HasTestCoverage   = parsed.HasTestCoverage,
            ContextualInsights = parsed.ContextualInsights ?? [],
            Suggestions        = parsed.Suggestions        ?? [],
            SuggestedReviewers = parsed.SuggestedReviewers ?? [],
            RawLlmOutput       = rawJson,
            CreatedAt          = DateTime.UtcNow,
            ChangedFiles       = prData.ChangedFiles,
            RiskFactors        = (parsed.RiskFactors ?? [])
                .Select(rf => new RiskFactor
                {
                    Category    = rf.Category    ?? "complexity",
                    Description = rf.Description ?? string.Empty,
                    Severity    = NormaliseSeverity(rf.Severity)
                })
                .ToList()
        };

        _db.RiskCards.Add(riskCard);
        return riskCard;
    }

    private static string NormaliseRiskLevel(string? raw, double score) =>
        raw?.ToLowerInvariant() switch
        {
            "low"      => "low",
            "medium"   => "medium",
            "high"     => "high",
            "critical" => "critical",
            _ => score switch        // fall back to score-based level
            {
                < 3.0  => "low",
                < 6.0  => "medium",
                < 8.5  => "high",
                _      => "critical"
            }
        };

    private static string NormaliseSeverity(string? raw) =>
        raw?.ToLowerInvariant() switch
        {
            "low"    => "low",
            "medium" => "medium",
            "high"   => "high",
            _        => "medium"
        };

    // ── JSON options ──────────────────────────────────────────────────────────

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    // ── LLM response DTOs ─────────────────────────────────────────────────────

    private sealed class LlmRiskCardResponse
    {
        [JsonPropertyName("riskScore")]
        public double RiskScore { get; set; }

        [JsonPropertyName("riskLevel")]
        public string? RiskLevel { get; set; }

        [JsonPropertyName("riskFactors")]
        public List<LlmRiskFactor>? RiskFactors { get; set; }

        [JsonPropertyName("contextualInsights")]
        public List<string>? ContextualInsights { get; set; }

        [JsonPropertyName("suggestions")]
        public List<string>? Suggestions { get; set; }

        [JsonPropertyName("suggestedReviewers")]
        public List<string>? SuggestedReviewers { get; set; }

        [JsonPropertyName("hasTestCoverage")]
        public bool HasTestCoverage { get; set; }
    }

    private sealed class LlmRiskFactor
    {
        [JsonPropertyName("category")]
        public string? Category { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("severity")]
        public string? Severity { get; set; }
    }

    // ── Inline fallback prompt (used when the .txt file is missing) ───────────

    private const string FallbackPromptTemplate =
        """
        You are a senior code reviewer AI. Analyze the pull request and return ONLY valid JSON.
        No explanation. No markdown. JSON only.

        PR #{pr_number} "{pr_title}" by {pr_author}
        Files: {files_changed} | +{lines_added} / -{lines_removed}

        ## Diff
        {diff}

        ## Related Code
        {retrieved_chunks}

        ## History
        {pr_history}

        Return JSON: {"riskScore":0.0,"riskLevel":"low","riskFactors":[],"contextualInsights":[],"suggestions":[],"suggestedReviewers":[],"hasTestCoverage":false}
        """;
}
