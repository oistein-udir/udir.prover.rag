# Udir Prøver Chatbot

Prøver solution har a lot of questions from users that easly could be answered from a chatbot, but since the solution has personal and sensitive data a online chatbot can not be uses. 
We want to use a retrieval augmented generation (RAG) to train the model with approved data.  

## Tech Stack
Prøver is a c# dotnet core 10 code with react/typescript frontend.
Runs in Azure on a web service.

## Architecture

The solution is under `src/`: Core holds the domain contracts and prompt/chunking logic, Infrastructure connects self-hosted Ollama and Qdrant, Api provides authenticated SSE chat, and Ingestion imports approved source material. The React app in `web/` uses Entra ID via MSAL. Supported response languages are Norwegian Bokmål, Norwegian Nynorsk, and English.

All inference and embeddings run on self-hosted Ollama; there are no hosted LLM API calls. Defaults are `llama3.1:8b` for chat and multilingual `bge-m3` for embeddings. Configure Ollama URLs/model names in API settings. A Norwegian-capable model (for example a NorwAI or Mistral variant) can replace the default chat model. Chat input is scrubbed for common PII patterns before retrieval or inference; user-specific data is not an ingestion source.

## Getting started

1. Install .NET 10 SDK, Node.js/npm, Docker Compose, and Ollama-compatible model resources. The `ollama` service reserves an NVIDIA GPU, so the host needs an NVIDIA driver and the [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html). Verify with `docker compose exec ollama nvidia-smi`; after the first chat, `docker compose exec ollama ollama ps` should show the model running on `GPU`. To run on CPU only, remove the `deploy` block under `ollama` in `docker-compose.yml` (inference will be much slower).
2. From the repository root, run `docker compose up --build`. The one-shot `ollama-init` service pulls the configured models (`bge-m3` and `llama3.1:8b`) into the `ollama` container before the API starts; the first run can take a while. To pull models manually, run `docker compose exec ollama ollama pull bge-m3` and `docker compose exec ollama ollama pull llama3.1:8b` (plain `ollama pull ...` only works for a host-installed Ollama). Override the models with the `OLLAMA_CHAT_MODEL` / `OLLAMA_EMBEDDING_MODEL` environment variables.
3. Configure API JWT bearer authority/audience and the frontend `VITE_ENTRA_CLIENT_ID`, `VITE_ENTRA_AUTHORITY`, `VITE_API_SCOPE`, and `VITE_API_URL` values for your Entra application. The chat endpoint requires an authenticated bearer token. In the Development environment, `Auth:Disabled` in `src/Udir.Chatbot.Api/appsettings.Development.json` turns this off for local use, and `Cors:Origins` there includes the Prøver origin `https://localhost:44336` so Prøver's chatbot can call the API locally.
4. The `web` compose service builds the frontend (`web/Dockerfile`) and serves it with nginx at `http://localhost:5173`. Because Vite bakes `VITE_*` values into the bundle at build time, set them as environment variables (or in a root `.env`) before `docker compose build web`; by default the image is built with `VITE_AUTH_DISABLED=true`. To build the image on its own: `docker build -t udir-chatbot-web --build-arg VITE_API_URL=https://<api-host>/api/chat ./web`. For hot reload instead, stop the `web` service and in `web/` run `npm install` then `npm run dev`. To ingest trusted material, see [Ingestion](#ingestion). The chat cannot answer until ingestion has run successfully; until then it reports "Knowledge base not available" (code `vector_collection_missing`). Check `GET http://localhost:8080/health/ready` to confirm everything is in place.
5. Run `dotnet test /Udir.Chatbot.slnx` for the core tests, and `npm test` in `web/` for the web tests (vitest; requires Node.js 22.12+).

### Ingestion

Ingestion is an ASP.NET Core Razor Pages app. Run it with `dotnet run --project src/Udir.Chatbot.Ingestion` (UI at `http://localhost:5000` unless you pass `-- --urls http://localhost:8081`), or with `docker compose up ingestion` (UI at `http://localhost:8081`). Its settings live in `src/Udir.Chatbot.Ingestion/appsettings.json`; `Ollama:BaseUrl`/`EmbeddingModel` and `Qdrant:Url`/`Collection` match the API. Rows marked *API only* below are read only by the API (`src/Udir.Chatbot.Api/appsettings.json`); Ingestion uses fixed 600 s / 300 s Ollama/Qdrant timeouts.

- **Crawl URLs:** enter one URL per line plus an allowed host (default `udir.no`). Each URL becomes a job.
- **Upload files:** `.pdf`, `.eml`, `.txt` and `.md` files, up to 100 MB per request. Each file becomes a job, stored under `Ingestion:UploadPath` with a unique name.
- **Jobs:** a table shows every job and its status, refreshed every 3 seconds from `GET /api/jobs`. Finished jobs can be re-run. Jobs are kept in SQLite (`ConnectionStrings:Ingestion`) and processed one at a time by a background worker; jobs interrupted by a restart are re-queued at startup.
- **Scripts:** `POST /api/jobs` with `{ "urls": [...], "allowedHost": "udir.no" }` queues URL jobs. `TestIngest.ps1` starts the app and queues a sample crawl.

At startup, and before each job, Ingestion checks that Ollama is reachable and that the embedding model has been pulled. A missing model fails the job with an "Embedding model '...' not found" message. Set `Ingestion:PullMissing` to `true` to pull it automatically. The embedding model must match the API's `Ollama:EmbeddingModel`.

| Setting | Default | Description |
| --- | --- | --- |
| `Ingestion:AllowedHost` | `udir.no` | Default host (and subdomains) allowed when crawling. |
| `Ingestion:MaxPages` | `250` | Maximum pages fetched per URL job. |
| `Ingestion:FollowLinks` | `false` | Also follow links found on crawled pages. |
| `Ingestion:PullMissing` | `false` | Pull the embedding model if Ollama does not have it. |
| `Ingestion:UploadPath` | `data/uploads` | Where uploaded files are stored (relative to the content root). |
| `Ingestion:MaxUploadMegabytes` | `100` | Request size limit for uploads. |
| `ConnectionStrings:Ingestion` | `Data Source=data/ingestion.db` | SQLite database for jobs. |
| `Ollama:BaseUrl`, `Ollama:EmbeddingModel` | `http://localhost:11434`, `bge-m3` | Ollama endpoint and embedding model. |
| `Qdrant:Url`, `Qdrant:Collection` | `http://localhost:6333`, `udir-praver` | Qdrant endpoint and collection. |
| `Ollama:TimeoutSeconds`, `Qdrant:TimeoutSeconds` | `300`, `30` | *API only.* HTTP timeouts for Ollama and Qdrant calls. Timeouts are reported as `upstream_timeout`. |
| `Retrieval:TopK` | `3` | *API only.* Number of document chunks retrieved per question. |
| `Ollama:KeepAlive`, `Ollama:NumCtx`, `Ollama:NumPredict` | `-1m`, `4096`, `512` | *API only.* Ollama `keep_alive` (`-1` keeps models loaded), context window and maximum generated tokens for chat. |
| `Ollama:WarmUpOnStartup` | `true` | *API only.* Send one tiny embedding and chat request in the background at startup so the models are loaded before the first question. |

## API and troubleshooting

`POST /api/chat` takes `{ "message": "...", "language": "nb" | "nn" | "en" }` (`language` defaults to `nb`) and responds with a server-sent event stream: zero or more `token` events (each a JSON string), then a `sources` event (camelCase JSON array). If the answer fails after streaming has started, a final `error` event `{ status, code, title, detail }` is sent instead of `sources`.

Errors before streaming starts are returned as `application/problem+json`. Upstream failures carry a `code` extension:

| Code | Status | Meaning / fix |
| --- | --- | --- |
| `vector_collection_missing` | 503 | Qdrant collection missing. Run [Ingestion](#ingestion). |
| `ollama_model_missing` | 503 | Model not pulled. Run `docker compose exec ollama ollama pull <model>`. |
| `ollama_unreachable` / `qdrant_unreachable` | 503 | Start the service (e.g. `docker compose up -d ollama`) or check `Ollama:BaseUrl` / `Qdrant:Url`. |
| `upstream_timeout` | 503 | Ollama or Qdrant did not respond in time. Try again shortly. |
| `ollama_error` | 502 | Ollama returned an error. Check `Ollama:BaseUrl` and the Ollama logs. |
| `qdrant_error` | 502 | Qdrant returned an error, e.g. a vector dimension mismatch after changing the embedding model. Delete the collection and re-ingest. |
| `internal_error` | 500 | Unexpected error. Sent only as a stream `error` event; before streaming, it is a plain 500 problem without `code`. |
| – | 400 | Blank `message` or malformed JSON. |
| – | 429 | Rate limited (`RateLimit:PermitLimit` requests per minute, default 20). |

`detail` contains operator diagnostics (URLs, model names, fix commands) only when `Errors:IncludeDiagnostics` is true, which is the default in Development; otherwise it is a generic message. The server logs always contain the full detail. The web app shows a localised message based on `code`, and in dev mode it also shows the server `detail`.

`GET /health/ready` is anonymous and returns 200 when ready, otherwise 503, with `{ status, checks: [{ name, status, description? }] }` for the checks `ollama`, `chat-model`, `embedding-model`, `qdrant` and `collection`. `description` is included only when diagnostics are enabled. Results are cached for 5 seconds. `GET /health` is a liveness check only.

At startup, the API logs a warning for each failing readiness check (see `docker compose logs api`); this never blocks startup.

Quick diagnostics (works in PowerShell):

```
curl.exe http://localhost:8080/health/ready
curl.exe http://localhost:6333/collections
docker compose exec ollama ollama list
```

## Production

For production, deploy the API and static frontend behind HTTPS, and keep Ollama and Qdrant private on a VNet. `infra/main.bicep` is an infrastructure sketch. Ollama runs on a serverless GPU workload profile in Azure Container Apps (`gpuProfileType`: `Consumption-GPU-NC8as-T4` by default, or `Consumption-GPU-NC24-A100`). This requires GPU quota for the chosen profile in the target subscription and region; check availability before deploying, as serverless GPU is limited to supported regions. If quota or region support is missing, deploy with `useGpu=false` to fall back to CPU (4 vCPU / 16Gi, slower inference), or use a private GPU VM instead. Configure Qdrant persistent storage and private networking for the chosen hosting environment.

For an Azure CLI-based CPU deployment, see [`infra/README.md`](infra/README.md) and `infra/Provision-Azure.ps1`. The script provisions infrastructure and Entra registrations; artifact build and deployment remain explicit follow-up steps.
