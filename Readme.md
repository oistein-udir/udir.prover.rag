# Udir Prøver Chatbot

Prøver solution har a lot of questions from users that easly could be answered from a chatbot, but since the solution has personal and sensitive data a online chatbot can not be uses. 
We want to use a retrieval augmented generation (RAG) to train the model with approved data.  

## Tech Stack
Prøver is a c# dotnet core 10 code with react/typescript frontend.
Runs in Azure on a web service.

> **DANGER: DISPOSABLE DEMO ONLY.** This repository is deliberately maximally insecure. Use it only in a dedicated, disposable environment. Never use it for production, shared systems, or real or sensitive data.
>
> - The API and ingestion are anonymous. There is no sign-in, JWT, bearer token, or Entra integration.
> - CORS allows all origins, rate limiting is off, antiforgery is disabled, and the PII scrubber is removed. Raw chat and document text is processed and logged.
> - Ingestion can crawl any host. Malformed URLs, unsupported file types, and oversized files may still be rejected so the app keeps working.
> - Error details, readiness details, and EF sensitive data logging are always visible. Trace-level logs are enabled.
> - Anyone who can reach the services can access, modify, exfiltrate, or abuse them, and can incur cost. Terminal logs can expose secrets.
> - Azure provisioning (`infra/Provision-Azure.ps1`) publishes the storage account and Log Analytics keys to the console. Delete the resource group immediately after use. See [`infra/README.md`](infra/README.md).

## Architecture

The solution is under `src/`: Core holds the domain contracts and prompt/chunking logic, Infrastructure connects self-hosted Ollama and Qdrant, Api provides anonymous SSE chat, and Ingestion imports source material without restrictions. The React app in `web/` calls the API directly with no sign-in. Supported response languages are Norwegian Bokmål, Norwegian Nynorsk, and English.

All inference and embeddings run on self-hosted Ollama; there are no hosted LLM API calls. Defaults are `llama3.1:8b` for chat and multilingual `bge-m3` for embeddings. Configure Ollama URLs/model names in API settings. A Norwegian-capable model (for example a NorwAI or Mistral variant) can replace the default chat model. Chat input and ingested document text are not PII-scrubbed; raw text goes to retrieval and inference.

`infra/main.bicep` is an inactive legacy sketch. It is not invoked by `infra/Provision-Azure.ps1` and does not describe the current topology.

## Getting started

1. Install .NET 10 SDK, Node.js/npm, Docker Compose, and Ollama-compatible model resources. CPU is the default: the `deploy` GPU block under `ollama` in `docker-compose.yml` is commented out, so `ollama` runs on CPU (inference is much slower). To use an NVIDIA GPU instead, uncomment that block; this needs an NVIDIA driver and the [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html). With the GPU block enabled, `docker compose exec ollama nvidia-smi` should work and `docker compose exec ollama ollama ps` should show the model running on `GPU` after the first chat.
2. From the repository root, run `docker compose up --build`. The one-shot `ollama-init` service pulls the configured models (`bge-m3` and `llama3.1:8b`) into the `ollama` container before the API starts; the first run can take a while. To pull models manually, run `docker compose exec ollama ollama pull bge-m3` and `docker compose exec ollama ollama pull llama3.1:8b` (plain `ollama pull ...` only works for a host-installed Ollama). Override the models with the `OLLAMA_CHAT_MODEL` / `OLLAMA_EMBEDDING_MODEL` environment variables.
3. No sign-in or authentication setup is needed. The API and ingestion are anonymous. The frontend needs only `VITE_API_URL` (default `http://localhost:8080/api/chat`).
4. The `web` compose service builds the frontend (`web/Dockerfile`) and serves it with nginx at `http://localhost:5173`. Because Vite bakes `VITE_API_URL` into the bundle at build time, set it as an environment variable (or in a root `.env`) before `docker compose build web`. To build the image on its own: `docker build -t udir-chatbot-web --build-arg VITE_API_URL=http://<api-host>:8080/api/chat ./web`. For hot reload instead, stop the `web` service and in `web/` run `npm install` then `npm run dev`. To ingest trusted material, see [Ingestion](#ingestion). The chat cannot answer until ingestion has run successfully; until then it reports "Knowledge base not available" (code `vector_collection_missing`). Check `GET http://localhost:8080/health/ready` to confirm everything is in place.
5. Run `dotnet test /Udir.Chatbot.slnx` for the core tests, and `npm test` in `web/` for the web tests (vitest; requires Node.js 22.12+).

### Ingestion

Ingestion is an ASP.NET Core Razor Pages app. It is anonymous and has no sign-in. Run it with `dotnet run --project src/Udir.Chatbot.Ingestion` (UI at `http://localhost:5000` unless you pass `-- --urls http://localhost:8081`), or with `docker compose up ingestion` (UI at `http://localhost:8081`). Its settings live in `src/Udir.Chatbot.Ingestion/appsettings.json`; `Ollama:BaseUrl`/`EmbeddingModel` and `Qdrant:Url`/`Collection` match the API. Rows marked *API only* below are read only by the API (`src/Udir.Chatbot.Api/appsettings.json`); Ingestion uses fixed 600 s / 300 s Ollama/Qdrant timeouts.

- **Crawl URLs:** enter one URL per line. Each URL becomes a job. The crawl is not restricted to any host, so it may follow content from any domain.
- **Upload files:** `.pdf`, `.eml`, `.txt` and `.md` files, up to 100 MB per request. Each file becomes a job, stored under `Ingestion:UploadPath` with a unique name.
- **Jobs:** a table shows every job and its status, refreshed every 3 seconds from `GET /api/jobs`. Finished jobs can be re-run. Jobs are kept in SQLite (`ConnectionStrings:Ingestion`) and processed one at a time by a background worker; jobs interrupted by a restart are re-queued at startup.
- **Scripts:** `POST /api/jobs` with `{ "urls": [...] }` queues URL jobs.

At startup, and before each job, Ingestion checks that Ollama is reachable and that the embedding model has been pulled. A missing model fails the job with an "Embedding model '...' not found" message. Set `Ingestion:PullMissing` to `true` to pull it automatically. The embedding model must match the API's `Ollama:EmbeddingModel`.

| Setting | Default | Description |
| --- | --- | --- |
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

`POST /api/chat` is anonymous and has wildcard CORS. It takes `{ "message": "...", "language": "nb" | "nn" | "en" }` (`language` defaults to `nb`) and responds with a server-sent event stream: zero or more `token` events (each a JSON string), then a `sources` event (camelCase JSON array). If the answer fails after streaming has started, a final `error` event `{ status, code, title, detail }` is sent instead of `sources`.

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

`detail` always contains full diagnostic detail (URLs, model names, upstream error text, fix commands). It is never generic. The server logs also contain the full detail, at Trace level. The web app shows a localised message based on `code` and may also show the server `detail`.

`GET /health/ready` is anonymous and returns 200 when ready, otherwise 503, with `{ status, checks: [{ name, status, description? }] }` for the checks `ollama`, `chat-model`, `embedding-model`, `qdrant` and `collection`. `description` is always included. Results are cached for 5 seconds. `GET /health` is a liveness check only.

At startup, the API logs a warning for each failing readiness check (see `docker compose logs api`); this never blocks startup.

Quick diagnostics (works in PowerShell):

```
curl.exe http://localhost:8080/health/ready
curl.exe http://localhost:6333/collections
docker compose exec ollama ollama list
```

## Production

This repository is not production-ready. Do not deploy it for production or real data. Ollama, Qdrant, the API, and ingestion are all publicly reachable and unauthenticated.

For an Azure CLI-based disposable CPU deployment, see [`infra/README.md`](infra/README.md) and `infra/Provision-Azure.ps1`. The script deliberately exposes resources anonymously, prints secrets, and must be torn down after use. `infra/main.bicep` is an inactive legacy sketch, is not invoked by the script, and does not describe the current topology. Artifact build and deployment remain explicit follow-up steps.
