using Octokit;
using PR_Risk_Analyzer.Models;

namespace PR_Risk_Analyzer.Services;

public class GitHubService : IGitHubService
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<GitHubService> _logger;

    // Lazy so the token is read once, after DI is fully wired up
    private GitHubClient? _client;

    public GitHubService(IConfiguration configuration, ILogger<GitHubService> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    // ── Public API ────────────────────────────────────────────────────────────

    public async Task<PullRequestData> GetPullRequestDataAsync(
        int prNumber, CancellationToken cancellationToken = default)
    {
        var (owner, repo) = GetOwnerRepo();
        var client = GetClient();

        _logger.LogInformation("Fetching PR #{PrNumber} from {Owner}/{Repo}", prNumber, owner, repo);

        // Run metadata, files, and commits requests concurrently
        var prTask      = client.PullRequest.Get(owner, repo, prNumber);
        var filesTask   = client.PullRequest.Files(owner, repo, prNumber);
        var commitsTask = client.PullRequest.Commits(owner, repo, prNumber);

        await Task.WhenAll(prTask, filesTask, commitsTask);

        var pr      = prTask.Result;
        var files   = filesTask.Result;
        var commits = commitsTask.Result;

        // Build the full diff by concatenating each file's patch
        var diffBuilder = new System.Text.StringBuilder();
        foreach (var file in files)
        {
            diffBuilder.AppendLine($"--- {file.FileName}");
            diffBuilder.AppendLine($"+++ {file.FileName}");
            if (!string.IsNullOrEmpty(file.Patch))
                diffBuilder.AppendLine(file.Patch);
            diffBuilder.AppendLine();
        }

        var data = new PullRequestData
        {
            Number         = pr.Number,
            Title          = pr.Title          ?? string.Empty,
            Url            = pr.HtmlUrl        ?? string.Empty,
            Author         = pr.User?.Login    ?? string.Empty,
            Diff           = diffBuilder.ToString(),
            ChangedFiles   = files.Select(f => f.FileName).ToList(),
            CommitMessages = commits.Select(c => c.Commit.Message ?? string.Empty).ToList(),
            FilesChanged   = files.Count,
            LinesAdded     = files.Sum(f => f.Additions),
            LinesRemoved   = files.Sum(f => f.Deletions)
        };

        _logger.LogInformation(
            "Fetched PR #{PrNumber}: {Files} files, +{Added}/-{Removed} lines, {Commits} commits.",
            prNumber, data.FilesChanged, data.LinesAdded, data.LinesRemoved, commits.Count);

        return data;
    }

    public async Task PostCommentAsync(
        int prNumber, string markdownBody, CancellationToken cancellationToken = default)
    {
        var (owner, repo) = GetOwnerRepo();
        var client = GetClient();

        _logger.LogInformation("Posting analysis comment on PR #{PrNumber}", prNumber);

        // GitHub PRs share the issue comment API
        await client.Issue.Comment.Create(owner, repo, prNumber, markdownBody);

        _logger.LogInformation("Comment posted successfully on PR #{PrNumber}", prNumber);
    }

    public async IAsyncEnumerable<(string path, string content)> GetRepositoryFilesAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var (owner, repo) = GetOwnerRepo();
        var client = GetClient();

        _logger.LogInformation("Fetching repository tree for {Owner}/{Repo}", owner, repo);

        // Get the default branch
        var repository   = await client.Repository.Get(owner, repo);
        var defaultBranch = repository.DefaultBranch ?? "main";

        // Get the full recursive tree — one API call returns every path
        var tree = await client.Git.Tree.GetRecursive(owner, repo, defaultBranch);

        var supportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".cs", ".ts", ".js", ".py", ".json", ".md", ".java", ".xml", ".gradle", ".properties" };

        var filePaths = tree.Tree
            .Where(t => t.Type == TreeType.Blob)
            .Where(t => supportedExtensions.Contains(Path.GetExtension(t.Path)))
            // Skip generated / vendor / dependency folders
            .Where(t => !t.Path.Contains("node_modules") &&
                        !t.Path.Contains(".git") &&
                        !t.Path.Contains("bin/") &&
                        !t.Path.Contains("obj/") &&
                        !t.Path.Contains("dist/") &&
                        !t.Path.Contains("packages/"))
            .Select(t => t.Path)
            .ToList();

        _logger.LogInformation("Found {Count} indexable files in {Owner}/{Repo}:", filePaths.Count, owner, repo);
        foreach (var fp in filePaths)
            _logger.LogInformation("  📄 {File}", fp);

        foreach (var filePath in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string content;
            try
            {
                var rawBytes = await client.Repository.Content.GetRawContent(owner, repo, filePath);
                content = System.Text.Encoding.UTF8.GetString(rawBytes);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Could not fetch {File}: {Message} — skipping.", filePath, ex.Message);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(content))
                yield return (filePath, content);
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private GitHubClient GetClient()
    {
        if (_client is not null)
            return _client;

        var token = _configuration["GitHub:Token"];
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                "GitHub:Token is not configured. Add it to appsettings.Development.json.");

        _client = new GitHubClient(new ProductHeaderValue("PrRiskAnalyzer"))
        {
            Credentials = new Credentials(token)
        };

        return _client;
    }

    private (string owner, string repo) GetOwnerRepo()
    {
        var owner = _configuration["GitHub:Owner"];
        var repo  = _configuration["GitHub:Repo"];

        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repo))
            throw new InvalidOperationException(
                "GitHub:Owner and GitHub:Repo must be configured in appsettings.Development.json.");

        return (owner, repo);
    }
}
