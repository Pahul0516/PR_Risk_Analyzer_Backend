using PR_Risk_Analyzer.Models;

namespace PR_Risk_Analyzer.Services;

public interface IRiskAnalysisService
{
    /// <summary>
    /// Runs the full analysis pipeline for a pull request:
    /// fetch → RAG → history → prompt → LLM → parse → persist.
    /// </summary>
    Task<RiskCard> AnalyzePullRequestAsync(int prNumber, CancellationToken cancellationToken = default);
}
