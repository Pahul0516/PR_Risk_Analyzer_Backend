using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DemoApp.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ProductController : ControllerBase
{
    private readonly IProductCatalogService _catalog;
    private readonly ILogger<ProductController> _logger;

    public ProductController(IProductCatalogService catalog, ILogger<ProductController> logger)
    {
        _catalog = catalog;
        _logger  = logger;
    }

    [HttpGet]
    public async Task<IActionResult> ListAsync([FromQuery] ProductFilter filter)
    {
        var products = await _catalog.SearchAsync(filter);
        return Ok(products);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetAsync(Guid id)
    {
        var product = await _catalog.GetByIdAsync(id);
        if (product is null)
            return NotFound();

        return Ok(product);
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> CreateAsync([FromBody] CreateProductRequest request)
    {
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        var product = await _catalog.CreateAsync(request);
        return CreatedAtAction(nameof(GetAsync), new { id = product.Id }, product);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> UpdateAsync(Guid id, [FromBody] UpdateProductRequest request)
    {
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        try
        {
            var updated = await _catalog.UpdateAsync(id, request);
            return Ok(updated);
        }
        catch (ProductNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> DeleteAsync(Guid id)
    {
        try
        {
            await _catalog.DeleteAsync(id);
            return NoContent();
        }
        catch (ProductNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpGet("{id:guid}/reviews")]
    public async Task<IActionResult> GetReviewsAsync(Guid id, [FromQuery] int page = 1)
    {
        var reviews = await _catalog.GetReviewsAsync(id, page);
        return Ok(reviews);
    }

    [HttpPost("{id:guid}/reviews")]
    [Authorize]
    public async Task<IActionResult> AddReviewAsync(Guid id, [FromBody] AddReviewRequest request)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        var review = await _catalog.AddReviewAsync(id, userId.Value, request);
        return Ok(review);
    }

    private Guid? GetCurrentUserId()
    {
        var claim = User.FindFirst("sub")?.Value;
        return Guid.TryParse(claim, out var id) ? id : null;
    }
}
