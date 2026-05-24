namespace PR_Risk_Analyzer.Models;

/// <summary>
/// Everything the analysis pipeline needs about a pull request,
/// fetched once from GitHub and passed through each step.
/// </summary>
public class PullRequestData
{
    public int Number { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;

    /// <summary>Full concatenated diff of all changed files.</summary>
    public string Diff { get; set; } = string.Empty;

    /// <summary>Paths of every file touched by the PR.</summary>
    public List<string> ChangedFiles { get; set; } = [];

    /// <summary>Commit messages from all commits in the PR.</summary>
    public List<string> CommitMessages { get; set; } = [];

    public int FilesChanged { get; set; }
    public int LinesAdded { get; set; }
    public int LinesRemoved { get; set; }
}
