namespace PR_Risk_Analyzer.Models;

/// <summary>Lightweight summary returned by GET /api/pullrequests (no LLM output).</summary>
public class RiskCardSummaryDto
{
    public int Id { get; set; }
    public int PrNumber { get; set; }
    public string PrTitle { get; set; } = string.Empty;
    public string PrUrl { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public double RiskScore { get; set; }
    public string RiskLevel { get; set; } = string.Empty;
    public int FilesChanged { get; set; }
    public int LinesAdded { get; set; }
    public int LinesRemoved { get; set; }
    public bool HasTestCoverage { get; set; }
    public DateTime CreatedAt { get; set; }

    public static RiskCardSummaryDto FromEntity(RiskCard card) => new()
    {
        Id             = card.Id,
        PrNumber       = card.PrNumber,
        PrTitle        = card.PrTitle,
        PrUrl          = card.PrUrl,
        Author         = card.Author,
        RiskScore      = card.RiskScore,
        RiskLevel      = card.RiskLevel,
        FilesChanged   = card.FilesChanged,
        LinesAdded     = card.LinesAdded,
        LinesRemoved   = card.LinesRemoved,
        HasTestCoverage = card.HasTestCoverage,
        CreatedAt      = card.CreatedAt
    };
}

/// <summary>Full detail returned by GET /api/pullrequests/{id}.</summary>
public class RiskCardDetailDto
{
    public int Id { get; set; }
    public int PrNumber { get; set; }
    public string PrTitle { get; set; } = string.Empty;
    public string PrUrl { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public double RiskScore { get; set; }
    public string RiskLevel { get; set; } = string.Empty;
    public int FilesChanged { get; set; }
    public int LinesAdded { get; set; }
    public int LinesRemoved { get; set; }
    public bool HasTestCoverage { get; set; }
    public List<RiskFactorDto> RiskFactors { get; set; } = [];
    public List<string> ContextualInsights { get; set; } = [];
    public List<string> Suggestions { get; set; } = [];
    public List<string> SuggestedReviewers { get; set; } = [];
    public List<string> ChangedFiles { get; set; } = [];
    public DateTime CreatedAt { get; set; }

    public static RiskCardDetailDto FromEntity(RiskCard card) => new()
    {
        Id                 = card.Id,
        PrNumber           = card.PrNumber,
        PrTitle            = card.PrTitle,
        PrUrl              = card.PrUrl,
        Author             = card.Author,
        RiskScore          = card.RiskScore,
        RiskLevel          = card.RiskLevel,
        FilesChanged       = card.FilesChanged,
        LinesAdded         = card.LinesAdded,
        LinesRemoved       = card.LinesRemoved,
        HasTestCoverage    = card.HasTestCoverage,
        ContextualInsights = card.ContextualInsights,
        Suggestions        = card.Suggestions,
        SuggestedReviewers = card.SuggestedReviewers,
        ChangedFiles       = card.ChangedFiles,
        CreatedAt          = card.CreatedAt,
        RiskFactors        = card.RiskFactors
            .Select(rf => new RiskFactorDto
            {
                Id          = rf.Id,
                Category    = rf.Category,
                Description = rf.Description,
                Severity    = rf.Severity
            })
            .ToList()
    };
}

public class RiskFactorDto
{
    public int Id { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Severity { get; set; } = string.Empty;
}

/// <summary>Request body for POST /api/pullrequests/analyze.</summary>
public class AnalyzeRequest
{
    public int PrNumber { get; set; }
}
