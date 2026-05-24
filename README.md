# PR Risk Analyzer

An AI-driven pull request risk analysis backend. When a developer opens or updates a pull request on GitHub, this service automatically fetches the diff, retrieves semantically related code from a vector database, feeds everything to a local LLM, and posts a structured risk assessment as a comment directly on the PR.

---

## How It Works

```
Developer opens / updates a PR on GitHub
            │
            ▼
  POST /api/webhook/github          ← GitHub sends this automatically
            │  validates HMAC-SHA256 signature
            │  responds 200 OK immediately
            │  enqueues PR number
            ▼
     AnalysisWorker (background)
            │
            ├─ 1. Fetch PR data        GitHubService  →  diff, files, commits
            ├─ 2. Embed diff           EmbeddingService → float[768] via Ollama
            ├─ 3. RAG search           VectorStoreService → top-5 similar chunks
            ├─ 4. Load history         SQLite → past RiskCards on same files
            ├─ 5. Build prompt         combines diff + chunks + history
            ├─ 6. Call LLM            LlmService → qwen2.5-coder:7b via Ollama
            ├─ 7. Parse JSON response  → RiskCard entity
            ├─ 8. Save to SQLite       EF Core
            └─ 9. Post GitHub comment  GitHubService → markdown comment on PR
```

---

## Tech Stack

| Concern | Technology |
|---|---|
| Runtime | .NET 10 / ASP.NET Core Web API |
| ORM | Entity Framework Core + SQLite |
| GitHub client | Octokit |
| Vector database | Qdrant (Docker) |
| Embeddings | Ollama — `nomic-embed-text` (768 dimensions) |
| LLM | Ollama — `qwen2.5-coder:7b` |
| Background processing | `System.Threading.Channels` + `IHostedService` |
| API documentation | Swashbuckle (Swagger UI) |

---

## Prerequisites

Before starting, make sure you have:

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/) (for Qdrant)
- [Ollama](https://ollama.com/) installed and running
- [ngrok](https://ngrok.com/) (for local webhook tunneling)
- A GitHub account with a repository and a Personal Access Token

---

## First-Time Setup

### 1. Start Qdrant

```bash
docker run -d --name qdrant -p 6333:6333 qdrant/qdrant
```

### 2. Pull Ollama models

```bash
ollama pull nomic-embed-text   # embedding model (768-dim vectors)
ollama pull qwen2.5-coder:7b   # LLM for risk analysis
```

Both downloads happen once. `nomic-embed-text` is ~274 MB; `qwen2.5-coder:7b` is ~4.7 GB.

### 3. Clone and configure

```bash
git clone <repo-url>
cd "PR Risk Analyzer/PR Risk Analyzer"
```

Create `appsettings.Development.json` (this file is git-ignored — never commit it):

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Debug",
      "Microsoft.AspNetCore": "Information"
    }
  },
  "GitHub": {
    "Token": "github_pat_YOUR_TOKEN_HERE",
    "WebhookSecret": "YOUR_WEBHOOK_SECRET_HERE",
    "Owner": "your-github-username",
    "Repo": "your-repo-name"
  }
}
```

**GitHub Token** — needs `repo` scope. Generate at:  
`GitHub → Settings → Developer Settings → Personal Access Tokens → Fine-grained tokens`

**WebhookSecret** — any random string. You'll paste the same value into the GitHub webhook settings. Generate one with:
```bash
openssl rand -hex 32
```

### 4. Run the app

```bash
dotnet run
```

On first startup the app will automatically:
1. Create `prriskanalyzer.db` and apply EF Core migrations
2. Create the `repo_chunks` collection in Qdrant
3. Index the configured GitHub repository into Qdrant (runs in background)

---

## Configuration Reference

All defaults live in `appsettings.json`. Secrets go in `appsettings.Development.json`.

```json
{
  "GitHub": {
    "Token": "",          // Personal Access Token (repo scope)
    "WebhookSecret": "",  // HMAC secret shared with GitHub webhook
    "Owner": "",          // GitHub username or org name
    "Repo": ""            // Repository name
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
  },
  "DemoRepo": {
    "Path": "../demo-repo"   // fallback local repo path (if GitHub not configured)
  }
}
```

---

## Setting Up the GitHub Webhook

The webhook lets GitHub automatically notify your app when a PR is opened or updated.

### 1. Expose localhost with ngrok

```bash
ngrok http 5000
```

Copy the `https://xxxx.ngrok-free.app` URL shown in the terminal.

> ⚠️ Free ngrok URLs change every time you restart ngrok. Update the GitHub webhook URL when this happens.

### 2. Configure the webhook on GitHub

Go to your repository → **Settings → Webhooks → Add webhook**:

| Field | Value |
|---|---|
| Payload URL | `https://xxxx.ngrok-free.app/api/webhook/github` |
| Content type | `application/json` |
| Secret | The same value as `GitHub:WebhookSecret` in your config |
| Events | Select **Pull requests** only |

Click **Add webhook**. GitHub will send a ping event — you should see `200 OK` in Recent Deliveries.

---

## API Endpoints

The full interactive API is available at **`http://localhost:5000/swagger`** when the app is running.

### Health

```
GET /api/health
```
Checks connectivity to Ollama and Qdrant. Use this to verify your infrastructure is up before testing.

**Response:**
```json
{
  "ollama": { "reachable": true, "message": "OK" },
  "qdrant": { "reachable": true, "message": "OK" }
}
```

---

### Pull Requests

#### List all analyzed PRs
```
GET /api/pullrequests
```
Returns all risk cards stored in the database, newest first. Lightweight — no raw LLM output included.

**Response:**
```json
[
  {
    "id": 1,
    "prNumber": 42,
    "prTitle": "Add user authentication",
    "prUrl": "https://github.com/owner/repo/pull/42",
    "author": "developer",
    "riskScore": 7.4,
    "riskLevel": "high",
    "filesChanged": 8,
    "linesAdded": 312,
    "linesRemoved": 45,
    "hasTestCoverage": false,
    "createdAt": "2026-05-24T10:30:00Z"
  }
]
```

#### Get full risk card
```
GET /api/pullrequests/{id}
```
Returns the complete analysis including risk factors, contextual insights, suggestions, and suggested reviewers.

**Response:**
```json
{
  "id": 1,
  "prNumber": 42,
  "riskScore": 7.4,
  "riskLevel": "high",
  "riskFactors": [
    {
      "category": "security",
      "description": "New authentication logic without corresponding unit tests",
      "severity": "high"
    }
  ],
  "contextualInsights": [
    "This file was modified in 3 previous high-risk PRs"
  ],
  "suggestions": [
    "Add unit tests for the new authentication flow",
    "Consider a security review before merging"
  ],
  "suggestedReviewers": ["senior-dev", "security-team"],
  "changedFiles": ["src/auth/Login.cs", "src/auth/TokenService.cs"],
  "hasTestCoverage": false,
  "createdAt": "2026-05-24T10:30:00Z"
}
```

#### Manually trigger analysis
```
POST /api/pullrequests/analyze
Content-Type: application/json

{ "prNumber": 42 }
```
Runs the full analysis pipeline synchronously and returns the result. Use this for testing or re-analyzing a PR without waiting for a webhook. Expect **30–120 seconds** for the LLM to respond.

**Response:** `201 Created` with the full risk card (same shape as above).

---

### Webhook

```
POST /api/webhook/github
```
Receives GitHub webhook events. Called automatically by GitHub — do not call this manually.

Validates the `X-Hub-Signature-256` HMAC header, then enqueues the PR number for background analysis. Responds `200 OK` immediately without waiting for the analysis to complete.

Handles events: `pull_request.opened`, `pull_request.synchronize`

---

### Indexing

```
POST /api/index
```
Re-triggers indexing of the repository into Qdrant. Useful after significant code changes or if you want to refresh the vector store.

**Response:** `200 OK { "message": "Indexing complete." }`

---

## The Analysis Pipeline in Detail

### Step 1 — Fetch PR Data
Uses Octokit to call the GitHub API concurrently for:
- PR metadata (title, author, URL)
- Changed files list
- File patches (the actual diff)
- Commit messages

### Step 2 — RAG Context Retrieval
The PR diff is embedded via `nomic-embed-text` into a 768-dimensional vector. Qdrant finds the top-5 most semantically similar code chunks from the indexed repository. This gives the LLM context about what the changed code interacts with.

### Step 3 — Historical Context
SQLite is queried for previous `RiskCard` records that touched the same files. If a file has been involved in multiple high-risk PRs before, the LLM is informed.

### Step 4 — Prompt Construction
The prompt template (`Prompts/RiskAnalysisPrompt.txt`) is filled with:
- PR metadata (number, title, author, stats)
- The diff (truncated at 8,000 characters)
- Retrieved code chunks with file paths and line numbers
- Historical PR summaries
- The required JSON output schema

### Step 5 — LLM Generation
The prompt is sent to `qwen2.5-coder:7b` via the Ollama `/api/generate` endpoint with `"format": "json"` to enforce structured output. If the response is not valid JSON, the service retries once with a stricter prompt. The HTTP timeout is **5 minutes**.

### Step 6 — Persist & Comment
The parsed JSON is mapped to a `RiskCard` entity and saved to SQLite. The risk card is then formatted as a markdown comment and posted on the GitHub PR via `GitHubService`.

---

## Indexing & RAG

### How the repository is indexed

On startup, if the Qdrant collection is empty, the app automatically indexes the configured GitHub repository:

1. Fetches the full recursive file tree via the GitHub API
2. Filters to supported extensions: `.cs .ts .js .py .java .xml .gradle .properties .json .md`
3. Skips generated folders: `node_modules`, `bin/`, `obj/`, `dist/`, `packages/`
4. Chunks each file:
   - **C# files** — splits at method/property/class boundaries using regex
   - **All other files** — 40-line sliding window with 10-line overlap
   - Max chunk size: ~2,000 characters (~500 tokens)
5. Embeds each chunk with `nomic-embed-text`
6. Upserts into Qdrant with SHA-256 point IDs (deterministic — safe to re-index)

### Qdrant collection

| Setting | Value |
|---|---|
| Collection name | `repo_chunks` |
| Vector size | 768 |
| Distance metric | Cosine |

### Re-indexing

Call `POST /api/index` or restart the app with an empty Qdrant collection.

---

## Data Models

### RiskCard

The central entity stored in SQLite after each analysis.

| Field | Type | Description |
|---|---|---|
| `id` | int | Database primary key |
| `prNumber` | int | GitHub PR number |
| `prTitle` | string | PR title |
| `prUrl` | string | Link to the PR on GitHub |
| `author` | string | GitHub username of PR author |
| `riskScore` | double | 0.0 – 10.0 (LLM-assigned) |
| `riskLevel` | string | `low` / `medium` / `high` / `critical` |
| `filesChanged` | int | Number of files in the PR |
| `linesAdded` | int | Total lines added |
| `linesRemoved` | int | Total lines removed |
| `hasTestCoverage` | bool | Whether the PR includes test changes |
| `riskFactors` | list | Specific issues found (see below) |
| `contextualInsights` | list | Observations from codebase context |
| `suggestions` | list | Actionable recommendations |
| `suggestedReviewers` | list | GitHub usernames to request review from |
| `changedFiles` | list | File paths touched by this PR |
| `createdAt` | datetime | UTC timestamp of analysis |

### RiskFactor

A specific risk issue identified within a PR.

| Field | Type | Values |
|---|---|---|
| `category` | string | `complexity` / `coverage` / `history` / `security` / `surface_area` |
| `description` | string | Human-readable explanation |
| `severity` | string | `low` / `medium` / `high` |

---

## Project Structure

```
PR Risk Analyzer/
├── Controllers/
│   ├── HealthController.cs          GET  /api/health
│   ├── PullRequestController.cs     GET  /api/pullrequests, POST /api/pullrequests/analyze
│   ├── WebhookController.cs         POST /api/webhook/github
│   └── IndexController.cs           POST /api/index
├── Services/
│   ├── AnalysisQueue.cs             Thread-safe Channel<int> for PR numbers
│   ├── AnalysisWorker.cs            IHostedService — drains queue, runs pipeline
│   ├── RiskAnalysisService.cs       Orchestrates the 6-step analysis pipeline
│   ├── GitHubService.cs             Octokit wrapper — fetch PR, post comment, index repo
│   ├── EmbeddingService.cs          Calls Ollama nomic-embed-text
│   ├── VectorStoreService.cs        Qdrant REST client — upsert, search, collection mgmt
│   ├── LlmService.cs                Calls Ollama qwen2.5-coder:7b, parses JSON
│   ├── RagService.cs                Embeds query → searches Qdrant → returns chunks
│   └── IndexingService.cs           Chunks files, embeds, upserts to Qdrant
├── Models/
│   ├── RiskCard.cs                  EF Core entity
│   ├── RiskFactor.cs                EF Core entity (child of RiskCard)
│   ├── CodeChunk.cs                 Value object for indexed code segments
│   ├── PullRequestData.cs           DTO from GitHub API
│   └── Dtos.cs                      API response shapes
├── Data/
│   ├── AppDbContext.cs              EF Core context + JSON column converters
│   └── Migrations/                  EF Core migration history
├── Prompts/
│   └── RiskAnalysisPrompt.txt       LLM prompt template
├── demo-repo/                       Sample C# files for local fallback indexing
├── appsettings.json                 Safe defaults (no secrets)
└── appsettings.Development.json     ← create this, never commit it
```

---

## Resetting Everything

To start completely fresh (empty database + empty vector store):

```bash
# 1. Stop the app
# 2. Delete the SQLite database
del prriskanalyzer.db

# 3. Delete the Qdrant collection
curl -X DELETE http://localhost:6333/collections/repo_chunks

# 4. Restart — migrations and indexing run automatically
dotnet run
```

---

## Troubleshooting

### Webhook receives 200 OK but the DB never updates

The analysis runs in the background and takes **30–120 seconds**. Check the console for:
```
[Worker] ✅ PR #X analysed — Score=X.X Level=XXX
```
If you see `[Worker] ❌ Analysis for PR #X failed` instead, the exception message on the next line explains the cause.

### `GET /api/pullrequests` returns an empty list

The analysis hasn't finished yet. The endpoint only reads already-completed results from SQLite. Wait for the `[Worker] ✅` log line.

### Health check shows Ollama unreachable

Make sure Ollama is running: `ollama serve`  
Default URL is `http://localhost:11434`. Verify with: `curl http://localhost:11434/api/tags`

### Health check shows Qdrant unreachable

Make sure the Docker container is running: `docker start qdrant`  
Verify with: `curl http://localhost:6333/healthz`

### Webhook not being received (no logs at all)

- Check that ngrok is still running — free tunnels expire after ~2 hours
- Check that the GitHub webhook URL matches your current ngrok URL
- Check **GitHub → Settings → Webhooks → Recent Deliveries** for delivery status

### LLM returns invalid JSON

The service retries once automatically. If it fails twice, check the raw LLM output in the error log. You can switch to a more instruction-following model by changing `Ollama:LlmModel` in config.

### Only README.md gets indexed (Java/TypeScript repo)

The app supports: `.cs .ts .js .py .java .xml .gradle .properties .json .md`  
If your repo uses other extensions, add them to `SupportedExtensions` in both `IndexingService.cs` and `GitHubService.cs`.

---

## License

MIT
