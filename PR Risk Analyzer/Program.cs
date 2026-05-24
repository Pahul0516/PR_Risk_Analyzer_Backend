using System.Reflection;
using Microsoft.EntityFrameworkCore;
using PR_Risk_Analyzer.Data;
using PR_Risk_Analyzer.Services;

var builder = WebApplication.CreateBuilder(args);

// ── Services ──────────────────────────────────────────────────────────────────

builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        // camelCase JSON, ignore null values in responses
        o.JsonSerializerOptions.DefaultIgnoreCondition =
            System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
    });
builder.Services.AddProblemDetails();      // RFC 7807 ProblemDetails for all error responses
builder.Services.AddHttpClient();          // IHttpClientFactory (used by HealthController + services)

// ── CORS ──────────────────────────────────────────────────────────────────────
builder.Services.AddCors(options =>
{
    options.AddPolicy("DevCors", policy =>
    {
        policy.AllowAnyOrigin()   // OK for local dev — lock this down in production
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

// ── Swagger / OpenAPI ─────────────────────────────────────────────────────────
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    // Use target-typed new() — avoids Microsoft.OpenApi.Models version conflict
    options.SwaggerDoc("v1", new()
    {
        Title       = "PR Risk Analyzer API",
        Version     = "v1",
        Description =
            "AI-driven pull request risk analysis.\n\n" +
            "**Pipeline:** GitHub PR → RAG (Qdrant + nomic-embed-text) → LLM (qwen2.5-coder:7b) → RiskCard\n\n" +
            "**Prerequisites:**\n" +
            "- Ollama on `localhost:11434` with `nomic-embed-text` and `qwen2.5-coder:7b`\n" +
            "- Qdrant on `localhost:6333` (`docker run -p 6333:6333 qdrant/qdrant`)\n" +
            "- GitHub token + webhook secret in `appsettings.Development.json`"
    });

    // Pull in XML doc comments from the compiled assembly
    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
        options.IncludeXmlComments(xmlPath);

    // Group endpoints by controller tag
    options.TagActionsBy(api => [api.GroupName ?? api.ActionDescriptor.RouteValues["controller"]!]);
    options.DocInclusionPredicate((_, _) => true);
});

// EF Core + SQLite
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection")));

// AI services
builder.Services.AddScoped<IEmbeddingService, EmbeddingService>();
builder.Services.AddScoped<IVectorStoreService, VectorStoreService>();
builder.Services.AddScoped<ILlmService, LlmService>();

// GitHub
builder.Services.AddScoped<IGitHubService, GitHubService>();

// Indexing + RAG
builder.Services.AddScoped<IIndexingService, IndexingService>();
builder.Services.AddScoped<IRagService, RagService>();

// Orchestration
builder.Services.AddScoped<IRiskAnalysisService, RiskAnalysisService>();

// Background analysis queue + worker
builder.Services.AddSingleton<AnalysisQueue>();
builder.Services.AddHostedService<AnalysisWorker>();

// ── Pipeline ──────────────────────────────────────────────────────────────────

var app = builder.Build();

// Apply migrations automatically on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();

    // Ensure the Qdrant collection exists (creates it if missing)
    var vectorStore = scope.ServiceProvider.GetRequiredService<IVectorStoreService>();
    var startupLogger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        await vectorStore.EnsureCollectionAsync();

        // Auto-index the demo repo if the collection is empty
        var isEmpty = await vectorStore.IsCollectionEmptyAsync();
        if (isEmpty)
        {
            startupLogger.LogInformation("Qdrant collection is empty — starting demo repo indexing.");
            var indexingService = scope.ServiceProvider.GetRequiredService<IIndexingService>();
            // Run in background so startup doesn't block waiting for Ollama
            _ = Task.Run(async () =>
            {
                try { await indexingService.IndexRepositoryAsync(); }
                catch (Exception bgEx)
                {
                    startupLogger.LogError(bgEx, "Background indexing failed.");
                }
            });
        }
        else
        {
            startupLogger.LogInformation("Qdrant collection already has data — skipping auto-index.");
        }
    }
    catch (Exception ex)
    {
        // Non-fatal: log and continue — Qdrant may not be running yet in dev
        startupLogger.LogWarning(ex, "Could not connect to Qdrant on startup — collection setup skipped.");
    }
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "PR Risk Analyzer v1");
        options.RoutePrefix      = "swagger";      // UI lives at /swagger
        options.DocumentTitle    = "PR Risk Analyzer API";
        options.DisplayRequestDuration();          // shows how long each call took
        options.EnableDeepLinking();               // bookmark individual endpoints
        options.EnableFilter();                    // search / filter box
        options.DefaultModelsExpandDepth(1);       // collapse schemas by default
    });
}

// Only redirect HTTP → HTTPS in production.
// In development ngrok forwards to the HTTP port — redirecting breaks webhook delivery.
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseExceptionHandler();     // returns ProblemDetails for unhandled exceptions
app.UseCors("DevCors");        // must be before UseAuthorization + MapControllers
app.UseAuthorization();
app.MapControllers();

app.Run();
