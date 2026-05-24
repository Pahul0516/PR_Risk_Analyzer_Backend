namespace PR_Risk_Analyzer.Models;

public class RiskCard
{
    public int Id { get; set; }
    public int PrNumber { get; set; }
    public string PrTitle { get; set; } = string.Empty;
    public string PrUrl { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public double RiskScore { get; set; }          // 0.0 – 10.0
    public string RiskLevel { get; set; } = string.Empty; // low | medium | high | critical
    public int FilesChanged { get; set; }
    public int LinesAdded { get; set; }
    public int LinesRemoved { get; set; }
    public List<RiskFactor> RiskFactors { get; set; } = [];
    public List<string> ContextualInsights { get; set; } = [];
    public List<string> Suggestions { get; set; } = [];
    public List<string> SuggestedReviewers { get; set; } = [];
    public bool HasTestCoverage { get; set; }
    public string RawLlmOutput { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }

    /// <summary>File paths touched by this PR — stored as JSON for history queries.</summary>
    public List<string> ChangedFiles { get; set; } = [];
}
