namespace PR_Risk_Analyzer.Models;

public class RiskFactor
{
    public int Id { get; set; }
    public int RiskCardId { get; set; }            // FK back to RiskCard
    public string Category { get; set; } = string.Empty; // complexity | coverage | history | security | surface_area
    public string Description { get; set; } = string.Empty;
    public string Severity { get; set; } = string.Empty;  // low | medium | high

    public RiskCard? RiskCard { get; set; }
}
