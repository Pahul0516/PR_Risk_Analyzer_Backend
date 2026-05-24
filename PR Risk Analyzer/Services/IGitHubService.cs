using PR_Risk_Analyzer.Models;

namespace PR_Risk_Analyzer.Services;

public interface IGitHubService
{
    /// <summary>
    /// Fetches all data needed for the analysis pipeline:
    /// metadata, diff, changed files, and commit messages.
    /// </summary>
    Task<PullRequestData> GetPullRequestDataAsync(int prNumber, CancellationToken cancellationToken = default);

    /// <summary>
    /// Posts a markdown comment on the given pull request.
    /// </summary>
    Task PostCommentAsync(int prNumber, string markdownBody, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fetches every file in the repository (on the default branch) that matches
    /// one of the supported extensions, yielding path + content pairs.
    /// </summary>
    IAsyncEnumerable<(string path, string content)> GetRepositoryFilesAsync(
        CancellationToken cancellationToken = default);
}
