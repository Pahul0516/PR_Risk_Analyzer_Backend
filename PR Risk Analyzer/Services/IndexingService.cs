using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using PR_Risk_Analyzer.Models;

namespace PR_Risk_Analyzer.Services;

public partial class IndexingService : IIndexingService
{
    private readonly IEmbeddingService _embeddingService;
    private readonly IVectorStoreService _vectorStoreService;
    private readonly IGitHubService _gitHubService;
    private readonly IConfiguration _configuration;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<IndexingService> _logger;

    // Chunking constants (from CLAUDE.md)
    private const int WindowLines  = 40;
    private const int OverlapLines = 10;
    private const int MaxChunkChars = 2000; // ~500 tokens at 4 chars/token

    // File types to index
    private static readonly HashSet<string> SupportedExtensions =
        [".cs", ".ts", ".js", ".py", ".json", ".md", ".java", ".xml", ".gradle", ".properties"];

    public IndexingService(
        IEmbeddingService embeddingService,
        IVectorStoreService vectorStoreService,
        IGitHubService gitHubService,
        IConfiguration configuration,
        IWebHostEnvironment env,
        ILogger<IndexingService> logger)
    {
        _embeddingService   = embeddingService;
        _vectorStoreService = vectorStoreService;
        _gitHubService      = gitHubService;
        _configuration      = configuration;
        _env                = env;
        _logger             = logger;
    }

    // ── Public API ────────────────────────────────────────────────────────────

    public async Task IndexRepositoryAsync(CancellationToken cancellationToken = default)
    {
        var githubToken = _configuration["GitHub:Token"];
        var githubOwner = _configuration["GitHub:Owner"];
        var githubRepo  = _configuration["GitHub:Repo"];
        var useGitHub   = !string.IsNullOrWhiteSpace(githubToken) &&
                          !string.IsNullOrWhiteSpace(githubOwner) &&
                          !string.IsNullOrWhiteSpace(githubRepo);

        if (useGitHub)
            await IndexFromGitHubAsync(cancellationToken);
        else
            await IndexFromLocalDiskAsync(cancellationToken);
    }

    private async Task IndexFromGitHubAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Indexing from GitHub ({Owner}/{Repo})",
            _configuration["GitHub:Owner"], _configuration["GitHub:Repo"]);

        int fileCount  = 0;
        int totalChunks = 0;

        await foreach (var (path, content) in _gitHubService.GetRepositoryFilesAsync(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogInformation("  ✂️  Chunking & embedding: {File}", path);
            var language = DetectLanguage(path);
            var lines    = content.Split('\n');
            var chunks   = language == "csharp"
                ? ChunkByCSharpBoundary(lines, path, language)
                : ChunkBySlidingWindow(lines, path, language);

            foreach (var chunk in chunks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var vector = await _embeddingService.EmbedAsync(chunk.Content, cancellationToken);
                    await _vectorStoreService.UpsertAsync(chunk, vector, cancellationToken);
                    totalChunks++;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to embed/upsert chunk {File}:{Start} — skipping.",
                        path, chunk.StartLine);
                }
            }
            fileCount++;
        }

        _logger.LogInformation("GitHub indexing complete. {Files} files, {Chunks} chunks stored in Qdrant.",
            fileCount, totalChunks);
    }

    private async Task IndexFromLocalDiskAsync(CancellationToken cancellationToken)
    {
        var repoPath = ResolveRepoPath();
        if (!Directory.Exists(repoPath))
        {
            _logger.LogWarning("Local repo path does not exist: {Path}. " +
                               "Configure GitHub:Token + GitHub:Owner + GitHub:Repo to index from GitHub instead.", repoPath);
            return;
        }

        _logger.LogInformation("Indexing from local disk at {Path}", repoPath);

        var files = Directory
            .GetFiles(repoPath, "*.*", SearchOption.AllDirectories)
            .Where(f => SupportedExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .ToList();

        _logger.LogInformation("Found {Count} files to index.", files.Count);

        int totalChunks = 0;
        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunksIndexed = await IndexFileAsync(filePath, repoPath, cancellationToken);
            totalChunks += chunksIndexed;
        }

        _logger.LogInformation("Local indexing complete. {Files} files, {Chunks} chunks stored in Qdrant.",
            files.Count, totalChunks);
    }

    // ── Private ───────────────────────────────────────────────────────────────

    private async Task<int> IndexFileAsync(
        string absolutePath, string repoRoot, CancellationToken cancellationToken)
    {
        string content;
        try
        {
            content = await File.ReadAllTextAsync(absolutePath, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read file {File} — skipping.", absolutePath);
            return 0;
        }

        if (string.IsNullOrWhiteSpace(content))
            return 0;

        // Relative path for storage (keeps payload portable)
        var relativePath = Path.GetRelativePath(repoRoot, absolutePath)
                               .Replace('\\', '/');

        var language = DetectLanguage(absolutePath);
        var lines    = content.Split('\n');
        var chunks   = language == "csharp"
            ? ChunkByCSharpBoundary(lines, relativePath, language)
            : ChunkBySlidingWindow(lines, relativePath, language);

        _logger.LogDebug("File {File}: {Lines} lines → {Chunks} chunks", relativePath, lines.Length, chunks.Count);

        int indexed = 0;
        foreach (var chunk in chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var vector = await _embeddingService.EmbedAsync(chunk.Content, cancellationToken);
                await _vectorStoreService.UpsertAsync(chunk, vector, cancellationToken);
                indexed++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to embed/upsert chunk {File}:{Start}-{End} — skipping.",
                    relativePath, chunk.StartLine, chunk.EndLine);
            }
        }

        return indexed;
    }

    // ── Chunking strategies ───────────────────────────────────────────────────

    /// <summary>
    /// Splits a C# file at method / property / class boundaries detected by regex.
    /// Falls back to sliding-window when no boundaries are found.
    /// </summary>
    private List<CodeChunk> ChunkByCSharpBoundary(string[] lines, string filePath, string language)
    {
        var boundaryIndices = new List<int> { 0 };

        for (int i = 0; i < lines.Length; i++)
        {
            if (CSharpBoundaryRegex().IsMatch(lines[i]))
                boundaryIndices.Add(i);
        }

        // If no boundaries found, fall back to sliding window
        if (boundaryIndices.Count <= 1)
            return ChunkBySlidingWindow(lines, filePath, language);

        var chunks = new List<CodeChunk>();

        for (int b = 0; b < boundaryIndices.Count; b++)
        {
            var startLine = boundaryIndices[b];
            var endLine   = b + 1 < boundaryIndices.Count
                ? boundaryIndices[b + 1] - 1
                : lines.Length - 1;

            var content = BuildContent(lines, startLine, endLine);

            // If a single method is too large, split it with the sliding window
            if (content.Length > MaxChunkChars)
            {
                var subLines  = lines[startLine..(endLine + 1)];
                var subChunks = ChunkBySlidingWindow(subLines, filePath, language, startLine);
                chunks.AddRange(subChunks);
            }
            else if (!string.IsNullOrWhiteSpace(content))
            {
                chunks.Add(new CodeChunk
                {
                    FilePath  = filePath,
                    StartLine = startLine + 1, // 1-indexed for readability
                    EndLine   = endLine   + 1,
                    Language  = language,
                    Content   = content
                });
            }
        }

        return chunks;
    }

    /// <summary>
    /// Splits any file into 40-line windows with 10-line overlap.
    /// <paramref name="lineOffset"/> is added to all line numbers when the
    /// window was extracted from a sub-range of a larger file.
    /// </summary>
    private static List<CodeChunk> ChunkBySlidingWindow(
        string[] lines, string filePath, string language, int lineOffset = 0)
    {
        var chunks = new List<CodeChunk>();
        int i      = 0;

        while (i < lines.Length)
        {
            var start = i;
            var end   = Math.Min(i + WindowLines - 1, lines.Length - 1);
            var content = BuildContent(lines, start, end);

            if (!string.IsNullOrWhiteSpace(content))
            {
                chunks.Add(new CodeChunk
                {
                    FilePath  = filePath,
                    StartLine = lineOffset + start + 1, // 1-indexed
                    EndLine   = lineOffset + end   + 1,
                    Language  = language,
                    Content   = content[..Math.Min(content.Length, MaxChunkChars)]
                });
            }

            // Advance by window minus overlap
            i += WindowLines - OverlapLines;
        }

        return chunks;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string BuildContent(string[] lines, int startIdx, int endIdx)
        => string.Join('\n', lines[startIdx..(endIdx + 1)]);

    private static string DetectLanguage(string filePath) =>
        Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".cs"          => "csharp",
            ".ts"          => "typescript",
            ".js"          => "javascript",
            ".py"          => "python",
            ".json"        => "json",
            ".md"          => "markdown",
            ".java"        => "java",
            ".xml"         => "xml",
            ".gradle"      => "groovy",
            ".properties"  => "properties",
            _              => "text"
        };

    private string ResolveRepoPath()
    {
        var configured = _configuration["DemoRepo:Path"] ?? "../demo-repo";

        // Resolve relative paths against ContentRootPath (the project folder),
        // NOT AppContext.BaseDirectory (the bin/Debug/net10.0 folder).
        // ContentRootPath = .../PR Risk Analyzer/PR Risk Analyzer/
        // ../demo-repo    = .../PR Risk Analyzer/demo-repo/  ✓
        return Path.IsPathRooted(configured)
            ? configured
            : Path.GetFullPath(Path.Combine(_env.ContentRootPath, configured));
    }

    // Matches C# method/constructor/property/class declarations
    [GeneratedRegex(
        @"^\s*(public|private|protected|internal|static|override|virtual|abstract|sealed)" +
        @".*\s+\w+\s*[\(\{]",
        RegexOptions.Compiled)]
    private static partial Regex CSharpBoundaryRegex();
}
