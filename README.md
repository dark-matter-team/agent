# Nodus AI generation service

Builds a learning roadmap draft (a graph of topics) for a goal: web research, the model call, validation with one fix retry, link check, model fallback. The Nodus backend calls it over HTTP; it has no users and no database.

The API contract is `ai-service-contract.md` (agreed with the backend). In Development the OpenAPI document is at `/openapi/v1.json`.

## API
- `POST /v1/generate`: one request, one draft, within `Agent:GenerationTimeoutSeconds` (180 s). Needs the `X-Api-Key` header; `X-Request-Id` goes into the logs.
- `GET /health`: no key, for the Azure probes.
- Errors are `{"error": "..."}`: `400` invalid request, `401` wrong key, `429` all generation slots busy (with `Retry-After`), `503` the generation failed (all models failed, invalid draft after the fix retry, time budget used up).

## Run locally
```bash
# no model keys: the Fake provider, no network
Agent__Provider=Fake dotnet run --project src/Roadmap.Api

# free Gemini (+ optional Tavily search)
dotnet user-secrets --project src/Roadmap.Api set "Agent:OpenAICompatible:ApiKey" "<AI Studio key>"
dotnet user-secrets --project src/Roadmap.Api set "Agent:Tavily:ApiKey" "<Tavily key>"   # optional
dotnet run --project src/Roadmap.Api
```
`src/Roadmap.Api/Roadmap.Api.http` has sample calls. Locally the service key is `local-dev-key` (`appsettings.Development.json`); the backend's `Ai:ApiKey` must be the same.

## Docker
```bash
docker build -t nodus-ai .
docker run -p 8080:8080 \
  -e Service__ApiKey=<shared key> \
  -e Agent__OpenAICompatible__ApiKey=<AI Studio key> \
  -e Agent__Tavily__ApiKey=<Tavily key> \
  nodus-ai
curl localhost:8080/health
```
- The image runs as Production on port 8080 (non-root). `appsettings.Development.json` is not in the image.
- `Service__ApiKey` is required: without it the container stops at startup with an options validation error.
- Azure Container Apps (KNU-91): internal ingress on port 8080, health probes on `/health`, one replica. The same environment variables, with the keys as container app secrets.
- Try it without model keys: add `-e Agent__Provider=Fake`.
- The shared `Service__ApiKey` is temporary, for the demo. Later the service runs in Kubernetes behind a service mesh (e.g. Istio) with mTLS, and only the backend's service account may call it, so the shared key goes away.

## Settings
| Setting | Default | What it does |
|---|---|---|
| `Service:ApiKey` | — (required) | Shared key the backend sends. On Azure: the container app secret `Service__ApiKey`. |
| `Service:MaxConcurrentGenerations` | 2 | More parallel requests get `429`. |
| `Service:BusyRetryAfterSeconds` | 10 | `Retry-After` of that `429`. |
| `Agent:GenerationTimeoutSeconds` | 180 | One deadline for the whole generation, retries and fallbacks included. |
| `Agent:Provider` | `OpenAICompatible` | `OpenAICompatible` (Gemini etc.), `Claude`, or `Fake`. |
| `Agent:OpenAICompatible:Model`, `FallbackModels`, `FallbackAfterSeconds` | see `appsettings.json` | Model order; switch to the next model after 40 s without an answer. The models that answered in our runs go first (`3.5-flash`, `3.1-flash-lite`); `3.6-flash` and `3.8-flash` often return 503 or hang on the free tier. |
| `Agent:OpenAICompatible:ApiKey`, `Agent:Tavily:ApiKey` | — | Provider keys: user secrets locally, container app secrets on Azure. Never in Git. |
| `Agent:Claude:MaxTokens` | 16000 | Output limit per Claude request (research and build). |
| `Agent:Validation:MinNodes`, `MaxNodes` | 3, 50 | Allowed number of nodes in a roadmap. |
| `Agent:Validation:MaxTextLength`, `MaxSteps` | 200, 8 | Longest title / checklist item (the backend column is 200), checklist items per node. |
| `Agent:Validation:MaxEstimatedHours` | 500 | A node estimated above this is treated as a model mistake. |
| `Agent:Validation:MinNodesForShapeCheck`, `MaxDepthShare` | 8, 0.6 | From this size the tree must branch: the longest chain may hold at most this share of the nodes. |

Invalid values (e.g. `MinNodes` above `MaxNodes`) stop the service at startup.

## Projects
- `src/Roadmap.Generation`: the AI integration: prompts (`Claude/Resources/*.md`), model providers, web research, validation, the generation pipeline.
- `src/Roadmap.Api`: the HTTP service the backend calls.
- `src/Roadmap.Cli`: runs a generation from the console, for prompt work.

The config section is still called `Agent` (and the user secrets id `roadmap-agent-dev`), so existing Azure settings and local secrets keep working.

## Tests
```bash
dotnet test RoadmapGeneration.slnx
```
