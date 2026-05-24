# PR Risk Analyzer — Backend (Claude Code Instructions)

## Project Overview

**Name:** PR Risk Analyzer — Backend  
**Purpose:** ASP.NET Core Web API that powers an AI-driven pull request risk analysis tool. Receives GitHub webhook events, runs a RAG pipeline over an indexed codebase using Qdrant + Ollama, and produces structured risk cards stored in SQLite.  
**Candidate:** Paul-Mihai  
**Deadline:** Monday, May 25, 2026  

Prioritize clean architecture and explainable decisions over feature completeness. Every design choice should be easy to walk through in a 10–15 minute demo video.

---

## Tech Stack

| Concern | Choice |
|---|---|
| Runtime | .NET 10 (C#) |
| Framework | ASP.NET Core Web API (minimal APIs preferred) |
| ORM | Entity Framework Core |
| Database | SQLite (`prriskanalyzer.db`) |
| GitHub client | `Octokit` NuGet package |
| Vector DB | Qdrant (Docker, port 6333) |
| Embeddings | Ollama — `nomic-embed-text` (port 11434) |
| LLM | Ollama — `qwen2.5-coder:7b` (port 11434) |

---

## Project Structure

```
backend/
├── PrRiskAnalyzer.sln
└── PrRiskAnalyzer.Api/
    ├── Program.cs
    ├── appsettings.json
    ├── appsettings.Development.json        ← secrets go here, never commit
    ├── Controllers/
    │   ├── WebhookController.cs            ← POST /api/webhook/github
    │   └── PullRequestController.cs        ← REST endpoints for frontend
    ├── Services/
    │   ├── GitHubService.cs                ← Octokit wrapper (fetch diff, files, history)
    │   ├── EmbeddingService.cs             ← calls Ollama nomic-embed-text
    │   ├── VectorStoreService.cs           ← Qdrant read/write
    │   ├── IndexingService.cs              ← chunks files + stores embeddings
    │   ├── RagService.cs                   ← retrieves relevant chunks for a diff
    │   ├── LlmService.cs                   ← calls Ollama qwen2.5-coder, parses JSON
    │   └── RiskAnalysisService.cs          ← orchestrates the full pipeline
    ├── Models/
    │   ├── PullRequestAnalysis.cs
    │   ├── RiskCard.cs
    │   ├── RiskFactor.cs
    │   └── CodeChunk.cs
    ├── Data/
    │   ├── AppDbContext.cs
    │   └── Migrations/
    └── Prompts/
        └── RiskAnalysisPrompt.txt          ← system prompt template for LLM
```

---

## Core Data Models

```csharp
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
}

public class RiskFactor
{
    public int Id { get; set; }
    public string Category { get; set; } = string.Empty; // complexity | coverage | history | security | surface_area
    public string Description { get; set; } = string.Empty;
    public string Severity { get; set; } = string.Empty;  // low | medium | high
}

public class CodeChunk
{
    public string FilePath { get; set; } = string.Empty;
    public int StartLine { get; set; }
    public int EndLine { get; set; }
    public string Language { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}
```

---

## Analysis Pipeline (in order)

When a PR webhook fires or a manual trigger hits `POST /api/pullrequests/analyze`:

1. **Fetch PR data** — via `GitHubService`: diff, changed file list, commit messages, author
2. **Retrieve RAG context** — embed the diff via `EmbeddingService`, query Qdrant via `RagService` for the top-K most semantically similar code chunks
3. **Fetch PR history** — from SQLite: past `RiskCard` records touching the same files
4. **Build prompt** — combine diff + retrieved chunks + PR history into the LLM prompt template
5. **Call LLM** — `LlmService` sends the prompt to Ollama, requests structured JSON output
6. **Parse response** — deserialize LLM JSON output into a `RiskCard`, validate fields
7. **Persist** — save `RiskCard` to SQLite via EF Core
8. **Post GitHub comment** — format the risk card as markdown and post via `GitHubService`
9. **Return** — return the `RiskCard` as JSON to the caller

---

## LLM Prompt Strategy

Prompt template lives in `Prompts/RiskAnalysisPrompt.txt`. Rules:

- Instruct the model to respond **only in valid JSON** — no preamble, no explanation, no markdown fences
- Provide the diff, retrieved chunks, and past PR history as clearly labelled sections
- Include the exact JSON schema the model must return
- If the model returns invalid JSON, log the raw output and retry once with a stricter prompt

Example structure:
```
You are a senior code reviewer AI. Analyze the pull request below and return ONLY valid JSON matching the schema. No explanation. No markdown. JSON only.

## PR Diff
{diff}

## Related Codebase Context (retrieved via semantic search)
{retrieved_chunks}

## Historical PRs on Same Files
{pr_history}

## Required JSON Schema
{schema}
```

---

## RAG / Indexing Strategy

### Chunking rules
- Chunk by method/class boundary when possible (use simple regex for C# — find `public|private|protected` method signatures)
- For all other file types: 40-line windows with 10-line overlap
- Max chunk size: ~500 tokens (approximate — 1 token ≈ 4 chars)
- Store per chunk: `filePath`, `startLine`, `endLine`, `language`, `content`

### Qdrant collection
- Collection name: `repo_chunks`
- Vector size: `768` (nomic-embed-text output)
- Distance metric: Cosine

### Indexing trigger
- On startup: check if Qdrant collection is empty — if so, auto-index the demo repo bundled in the project
- Expose `POST /api/index` to re-trigger indexing manually
- The demo repo lives at `/demo-repo/` in the solution root and is committed to the project

---

## GitHub Webhook

- Endpoint: `POST /api/webhook/github`
- Validate `X-Hub-Signature-256` header using HMAC-SHA256 and the webhook secret from config
- Handle event type header `X-GitHub-Event: pull_request` with action `opened` or `synchronize`
- Respond with `200 OK` immediately, process async (don't block the webhook response)
- For local dev: use ngrok to expose localhost, configure the tunnel URL in GitHub repo webhook settings

---

## API Endpoints

| Method | Route | Description |
|--------|-------|-------------|
| POST | `/api/webhook/github` | Receives GitHub webhook events |
| GET | `/api/pullrequests` | List all analyzed PRs (summary, no full LLM output) |
| GET | `/api/pullrequests/{id}` | Full risk card for one PR |
| POST | `/api/pullrequests/analyze` | Manually trigger analysis (`{ "prNumber": 42 }`) |
| POST | `/api/index` | Trigger repo indexing into Qdrant |
| GET | `/api/health` | Check Ollama + Qdrant connectivity |

All responses use `application/json`. Errors return RFC 7807 `ProblemDetails`.

---

## Configuration

`appsettings.json` (safe defaults, no secrets):
```json
{
  "GitHub": {
    "Token": "",
    "WebhookSecret": "",
    "Owner": "",
    "Repo": ""
  },
  "Ollama": {
    "BaseUrl": "http://localhost:11434",
    "LlmModel": "qwen2.5-coder:7b",
    "EmbeddingModel": "nomic-embed-text"
  },
  "Qdrant": {
    "Host": "localhost",
    "Port": 6333,
    "CollectionName": "repo_chunks"
  },
  "ConnectionStrings": {
    "DefaultConnection": "Data Source=prriskanalyzer.db"
  }
}
```

Real values go in `appsettings.Development.json` (git-ignored).

---

## Code Style & Conventions

- **Nullable reference types** enabled — no `!` suppression without a comment explaining why
- **Async all the way** — every I/O operation is `async`/`await`; never use `.Result` or `.Wait()`
- **No magic strings** — model names, collection names, event types go in config or constants
- **Private fields:** `_camelCase`; **local variables:** `camelCase`; **classes/methods:** `PascalCase`
- **Logging:** `ILogger<T>` in every service — Info for pipeline steps, Warning for LLM parse failures, Error for exceptions
- **Error handling:** try/catch in service methods; controllers return `ProblemDetails` on failure — never let raw exceptions reach the client
- **DI:** all services registered in `Program.cs`; no service locator pattern
- **No static state** — everything injected via constructor

---

## Build Order (follow this exactly)

1. Scaffold .NET 8 Web API project, add EF Core + SQLite, wire up `AppDbContext`, run first migration, implement `/api/health` returning `200 OK`
2. Implement `EmbeddingService` — call Ollama `/api/embeddings`, return `float[]`; write a unit test with a hardcoded string
3. Implement `VectorStoreService` — create Qdrant collection on startup, implement `UpsertAsync` and `SearchAsync`
4. Implement `LlmService` — call Ollama `/api/generate`, parse JSON response, handle malformed output gracefully
5. Implement `GitHubService` — fetch PR diff and changed file contents using Octokit
6. Implement `IndexingService` — chunk files from `/demo-repo/`, embed each chunk, upsert to Qdrant
7. Implement `RagService` — embed a query string, search Qdrant, return top-K chunks as context
8. Implement `RiskAnalysisService` — wire steps 2–7 into the full pipeline, produce a `RiskCard`
9. Implement `WebhookController` — receive GitHub events, validate signature, trigger `RiskAnalysisService` async
10. Implement `PullRequestController` — expose all REST endpoints, add GitHub comment posting to the pipeline
11. Seed the DB with pre-computed risk cards for the demo repo (fallback for slow Ollama during demo)

---

## Important Constraints

- Ollama must be running before starting the backend — document this in the README
- The demo repo in `/demo-repo/` must be committed so evaluators can run without extra setup
- Keep the SQLite DB file git-ignored; include a seed script or migration that creates it fresh
- Never commit `appsettings.Development.json` — add it to `.gitignore` immediately
- If Ollama is slow on the demo machine: load pre-seeded risk cards instead of running live analysis
