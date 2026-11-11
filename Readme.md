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

1. Install .NET 10 SDK, Node.js/npm, Docker Compose, and Ollama-compatible model resources.
2. From the repository root, run `docker compose up --build`. Pull the configured models in Ollama (`ollama pull llama3.1:8b` and `ollama pull bge-m3`).
3. Configure API JWT bearer authority/audience and the frontend `VITE_ENTRA_CLIENT_ID`, `VITE_ENTRA_AUTHORITY`, `VITE_API_SCOPE`, and `VITE_API_URL` values for your Entra application. The chat endpoint requires an authenticated bearer token.
4. In `web/`, run `npm install` then `npm run dev`. Ingest trusted material with `dotnet run --project src/Udir.Chatbot.Ingestion -- --path ./approved-material` or supply `--urls https://www.udir.no/... --allowed-host udir.no`.
5. Run `dotnet test src/Udir.Chatbot.sln` for the core tests.

For production, deploy the API and static frontend behind HTTPS, and keep Ollama and Qdrant private on a VNet. `infra/main.bicep` is an infrastructure sketch; GPU-backed Ollama may require a private GPU VM if regional Container Apps GPU capacity is unavailable. Configure Qdrant persistent storage and private networking for the chosen hosting environment.

