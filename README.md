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

## Settings
| Setting | Default | What it does |
|---|---|---|
| `Service:ApiKey` | — (required) | Shared key the backend sends. On Azure: the container app secret `Service__ApiKey`. |
| `Service:MaxConcurrentGenerations` | 2 | More parallel requests get `429`. |
| `Service:BusyRetryAfterSeconds` | 10 | `Retry-After` of that `429`. |
| `Agent:GenerationTimeoutSeconds` | 180 | One deadline for the whole generation, retries and fallbacks included. |
| `Agent:Provider` | `OpenAICompatible` | `OpenAICompatible` (Gemini etc.), `Claude`, or `Fake`. |
| `Agent:OpenAICompatible:Model`, `FallbackModels`, `FallbackAfterSeconds` | see `appsettings.json` | Model order; switch to the next model after 40 s without an answer. |
| `Agent:OpenAICompatible:ApiKey`, `Agent:Tavily:ApiKey` | — | Provider keys: user secrets locally, container app secrets on Azure. Never in Git. |

## Tests
```bash
dotnet test RoadmapAgent.slnx
```
