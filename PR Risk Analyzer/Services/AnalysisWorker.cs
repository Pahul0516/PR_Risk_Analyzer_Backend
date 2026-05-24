namespace PR_Risk_Analyzer.Services;

/// <summary>
/// Long-running hosted service that drains the <see cref="AnalysisQueue"/>
/// one item at a time, running the full risk-analysis pipeline for each PR.
///
/// Using IHostedService ensures ASP.NET Core keeps this task alive and
/// shuts it down gracefully — unlike fire-and-forget Task.Run.
/// </summary>
public sealed class AnalysisWorker : BackgroundService
{
    private readonly AnalysisQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AnalysisWorker> _logger;

    public AnalysisWorker(
        AnalysisQueue queue,
        IServiceScopeFactory scopeFactory,
        ILogger<AnalysisWorker> logger)
    {
        _queue        = queue;
        _scopeFactory = scopeFactory;
        _logger       = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("AnalysisWorker started — waiting for PR analysis jobs.");

        await foreach (var prNumber in _queue.ReadAllAsync(stoppingToken))
        {
            _logger.LogInformation("[Worker] Picked up analysis job for PR #{PrNumber}", prNumber);
            await RunAnalysisAsync(prNumber, stoppingToken);
        }

        _logger.LogInformation("AnalysisWorker stopping.");
    }

    private async Task RunAnalysisAsync(int prNumber, CancellationToken stoppingToken)
    {
        // Each analysis gets its own DI scope so scoped services (DbContext, etc.) are isolated
        using var scope = _scopeFactory.CreateScope();

        var analysisService = scope.ServiceProvider.GetRequiredService<IRiskAnalysisService>();
        var gitHubService   = scope.ServiceProvider.GetRequiredService<IGitHubService>();
        var logger          = scope.ServiceProvider.GetRequiredService<ILogger<AnalysisWorker>>();

        try
        {
            var riskCard = await analysisService.AnalyzePullRequestAsync(prNumber, stoppingToken);

            logger.LogInformation(
                "[Worker] ✅ PR #{PrNumber} analysed — Score={Score} Level={Level}",
                prNumber, riskCard.RiskScore, riskCard.RiskLevel);

            // Post the result as a GitHub comment (best-effort)
            try
            {
                var comment = FormatRiskCardComment(riskCard);
                await gitHubService.PostCommentAsync(prNumber, comment, stoppingToken);
                logger.LogInformation("[Worker] GitHub comment posted for PR #{PrNumber}", prNumber);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "[Worker] Could not post GitHub comment for PR #{PrNumber} — result still saved.", prNumber);
            }
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("[Worker] Analysis for PR #{PrNumber} cancelled (host shutting down).", prNumber);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[Worker] ❌ Analysis for PR #{PrNumber} failed.", prNumber);
        }
    }

    private static string FormatRiskCardComment(Models.RiskCard card)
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
