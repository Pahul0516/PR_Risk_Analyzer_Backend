using Microsoft.AspNetCore.Mvc;
using PR_Risk_Analyzer.Services;

namespace PR_Risk_Analyzer.Controllers;

/// <summary>Trigger re-indexing of the demo repository into Qdrant.</summary>
[ApiController]
[Route("api/index")]
[Produces("application/json")]
public class IndexController : ControllerBase
{
    private readonly IIndexingService _indexingService;
    private readonly IVectorStoreService _vectorStoreService;
    private readonly ILogger<IndexController> _logger;

    public IndexController(
        IIndexingService indexingService,
        IVectorStoreService vectorStoreService,
        ILogger<IndexController> logger)
    {
        _indexingService    = indexingService;
        _vectorStoreService = vectorStoreService;
        _logger             = logger;
    }

    /// <summary>Re-index the demo repository into Qdrant.</summary>
    /// <remarks>
    /// Chunks every file in <c>/demo-repo/</c>, embeds each chunk via Ollama
    /// (<c>nomic-embed-text</c>), and upserts into Qdrant.
    ///
    /// **Runs synchronously** — expect 1–3 minutes on CPU Ollama.
    /// Safe to call multiple times; upsert is idempotent (same chunk → same point ID).
    /// </remarks>
    /// <response code="200">Indexing finished successfully.</response>
    /// <response code="502">Indexing failed — Ollama or Qdrant unreachable.</response>
    [HttpPost]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> TriggerIndexingAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Manual re-indexing triggered via POST /api/index");

        try
        {
            // Ensure the collection exists before indexing
            await _vectorStoreService.EnsureCollectionAsync(cancellationToken);
            await _indexingService.IndexRepositoryAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Re-indexing failed.");
            return StatusCode(StatusCodes.Status502BadGateway, new ProblemDetails
            {
                Title  = "Indexing failed.",
                Detail = ex.Message,
                Status = StatusCodes.Status502BadGateway
            });
        }

        return Ok(new { message = "Indexing complete." });
    }
}
