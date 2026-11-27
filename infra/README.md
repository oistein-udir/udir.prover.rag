# Azure provisioning (disposable demo only)

> **DANGER: DISPOSABLE DEMO ONLY.** `Provision-Azure.ps1` deliberately creates publicly reachable, anonymous, insecure infrastructure and prints secrets to the terminal.
>
> - Use only a dedicated, disposable subscription or resource group. Never use it for production, shared environments, or any environment that holds real or sensitive data.
> - Anyone on the internet can access, modify, exfiltrate, or abuse the services, and they can incur cost on your subscription.
> - Delete the resource group immediately after use (see [Teardown](#teardown)).
> - Terminal output, shell history, and transcripts expose the storage account key and Log Analytics shared key. Treat every printed credential as compromised and rotate it or delete the resources.

`Provision-Azure.ps1` provisions the Azure resources for this demo. It builds and deploys the web container image in ACR, but deliberately stops before building or publishing the backend API and ingestion images, which remain manual steps (see [Deploy containers](#deploy-containers)). `infra/main.bicep` is an inactive legacy sketch: the script does not invoke it, and it does not describe the topology below. Do not deploy it.

## Architecture

The architecture is intentionally open. The public application and data services (API, ingestion UI, Ollama, Qdrant, and the static frontend) are anonymous, unrestricted, and not hardened. Azure management and build operations (`az`, ACR Tasks builds, image pushes) still require Azure authentication (`az login`) over HTTPS.

- Azure Container Registry (Standard SKU) stores the API and ingestion images. The script creates the registry without anonymous pull and then applies `az acr update` with anonymous pull, public network access, and the admin user enabled, so new and existing registries end in the same state. Container Apps pull from the public registry hostname without registry credentials. Pushing and building still require Azure authentication.
- Reconciliation removes legacy pull setup from the API and ingestion apps left by older secure deployments: their Container App registry entry for the registry, the system-assigned identity's `AcrPull` role assignment on the registry, and the system-assigned identity itself (plus a user-assigned identity only if the registry entry referenced one). Newly created apps have no identity or registry entry. These removals are one-way cleanup; the script never grants `AcrPull` or sets registry credentials.
- Azure Container Apps hosts the API, the ingestion UI, Ollama, and the web container. The API, ingestion, and Ollama apps have external ingress over plain HTTP (`--allow-insecure`). None of them requires authentication. Ingestion is not behind Easy Auth.
- The web container (`<prefix>-web`) runs nginx on port 80 in the Consumption workload profile with 0.25 vCPU and 0.5 GiB memory. It serves the React build and has external ingress with anonymous access, like the other apps. Azure terminates TLS on port 443, so the browser-facing web URL is `https://<web-fqdn>`; nginx itself listens on plain HTTP port 80. The script builds its image in ACR Tasks from the `web/` directory of the checkout (`az acr build`, which needs ACR build permission). Local Docker and Node.js are not required. `VITE_API_URL=https://<api-fqdn>/api/chat` is baked into the bundle at build time, so the HTTPS page calls the API over HTTPS and the browser does not block the requests as mixed content. Runtime environment variables cannot change this value; it requires rebuilding the web image. Each script run builds a new uniquely tagged image and redeploys the web app with it, so a rerun rebuilds and republishes the web app. The script's ACR build runs without streaming logs and waits for the run to finish; it fails if the run does not succeed. If the script fails at the web build step, check the run with `az acr task list-runs --registry <registry-name> --output table`, then `az acr task show-run --registry <registry-name> --run-id <run-id> --query status --output tsv`, and fetch logs for the exact run ID with `az acr task logs --registry <registry-name> --run-id <run-id>`. If `az acr task logs` fails with the same Unicode encoding error on Windows, view or download the logs in the Azure Portal under the registry's ACR Tasks > Runs, or use a UTF-8-capable client. Changing the console encoding does not always work.
- A dedicated CPU workload profile hosts Ollama with 4 vCPU and 16 GiB memory by default. CPU inference is significantly slower than GPU inference, and the dedicated node is billed while running. With `-EnableGpu`, Ollama instead runs on a serverless Consumption GPU workload profile `gpu-t4` (`Consumption-GPU-NC8as-T4`, not dedicated) with 8 vCPU, 56 GiB host memory, and one NVIDIA T4 GPU (16 GB VRAM). The CPU profile is still reconciled and kept, and the D8 node is billed in both modes.
- A public Ubuntu VM hosts Qdrant on its managed OS disk. It has a Standard static public IP, SSH access, and a network security group rule `AllowEverythingInbound` that allows all inbound traffic. Qdrant is reachable publicly on port 6333. A NAT gateway is not used for Qdrant.
- Azure Files persists Ollama models and ingestion SQLite/uploads. Storage account keys are required for the share. With `-UseLocalSqlite`, only the ingestion SQLite database moves to ephemeral container storage; uploads and Ollama models stay on Azure Files (see [Local SQLite test](#local-sqlite-test-optional)).
- Azure Storage static website hosting can optionally serve the React build instead of the web container. The storage account has secure transfer disabled, minimum TLS 1.0, public blob access enabled, shared key access enabled, public network access enabled, and default action `Allow`. Publishing to it is a manual step.
- Log Analytics receives Container Apps logs. Its shared key is printed by the script.
- The API CORS policy allows all origins, methods, and headers, with `allow-credentials` false.
- No Microsoft Entra application registrations are created. No Easy Auth is configured.

The API and ingestion apps initially run Microsoft's Container Apps sample image. This reserves their stable URLs before application images are built.

## Azure constraints and caveats

- Azure control plane calls (`az`) and image builds/pushes still require Azure authentication and HTTPS. Container image pulls are anonymous. `http://` URLs printed by the script are not guaranteed to work for every path.
- Azure Files requires a storage account key.
- Encryption at rest cannot be disabled.
- Azure Policy or service minimums may reject TLS 1.0 or disabled secure transfer. If so, the storage step fails and must be adjusted manually.
- A Standard public IP still gets an effectively allow-all NSG here. Do not treat the NSG as protection.
- An existing Container Apps environment with VNet integration may remain immutable. Recreate the resource group rather than trying to change it.
- Re-running the script removes stale environment variables from existing Container Apps: `Auth__Disabled`, `Authentication__JwtBearer__Authority`, `Authentication__JwtBearer__Audience`, `Cors__Origins__0`, `Errors__IncludeDiagnostics` (API) and `Ingestion__AllowedHost` (ingestion). The script also changes settings on the existing ACR and removes legacy pull configuration from existing Container Apps, but it does not reconcile every property of pre-existing resources.
- Old Entra applications from previous script versions are not discovered or deleted by this script. Remove them manually in Microsoft Entra ID if they exist.
- Prerequisites: PowerShell 7.3 or later (`pwsh`), Azure CLI, and the Azure CLI `containerapp` extension. Sign in with `az login`.

## Prerequisites

- PowerShell 7.3 or later (`pwsh`).
- Azure CLI with the `containerapp` extension, authenticated with `az login`.
- Permission to create resources in the target disposable subscription (resource create/update permissions for normal provisioning).
- Permission to run ACR Tasks builds on the registry (`az acr build`) for the web image, and a repository checkout that contains `web/` with `web/Dockerfile`. Local Docker and Node.js are not required.
- Migration cleanup of legacy `AcrPull` role assignments additionally needs role-assignment list/delete permission at the ACR scope, e.g. RBAC Administrator, User Access Administrator, or Owner.
- An Azure region that offers the selected dedicated Container Apps workload profile. The default profile type is `D8`.
- Quota for the dedicated Container Apps profile and the Qdrant VM size (`Standard_D4s_v5` by default).
- With `-EnableGpu`: GPU quota for the T4 workload profile in the region (see [GPU Ollama](#gpu-ollama-optional)).

## Provision

```powershell
./infra/Provision-Azure.ps1 `
  -SubscriptionId '<subscription-id>' `
  -ResourceGroup 'rg-udir-chatbot-demo' `
  -NamePrefix 'udir-chatbot-demo' `
  -Location 'swedencentral'
```

Parameters (all others use defaults):

| Parameter | Default | Notes |
| --- | --- | --- |
| `-SubscriptionId` | required | Use a disposable subscription. |
| `-ResourceGroup` | required | Use a dedicated, disposable resource group. |
| `-NamePrefix` | required | 3 to 20 lowercase letters, digits, or single hyphens; starts with a letter, ends with a letter or digit. The storage account name is the first 14 characters of the prefix with hyphens removed, plus an 8-character hash and `st` (always 24 characters or fewer). |
| `-Location` | `swedencentral` | Azure region. For an existing environment, must match its location; changing `-Location` does not migrate or recreate the environment. |
| `-CpuWorkloadProfileType` | `D8` | Dedicated Container Apps workload profile type. |
| `-ChatModel` | `llama3.1:8b` | Ollama chat model. |
| `-EmbeddingModel` | `bge-m3` | Ollama embedding model. |
| `-QdrantCollection` | `udir-praver` | Qdrant collection name. |
| `-OllamaImage` | `ollama/ollama:latest` | Ollama image. |
| `-QdrantImage` | `qdrant/qdrant:latest` | Qdrant image. |
| `-QdrantVmSize` | `Standard_D4s_v5` | Qdrant VM size. |
| `-EnableGpu` | off (`false`) | Switch. Runs Ollama on the T4 GPU profile instead of CPU. See [GPU Ollama](#gpu-ollama-optional). |
| `-UseLocalSqlite` | off (`false`) | Switch. Diagnostic only: ingestion SQLite DB at `/tmp/udir-ingestion/ingestion.db` inside the container (ephemeral). See [Local SQLite test](#local-sqlite-test-optional). |

Names are deterministic for a subscription and prefix. The script can create missing resources and refresh settings, but it does not reconcile every property of pre-existing resources. Do not reuse a prefix for unrelated deployments. A workload profile type cannot be changed in place. To list profile types available in the region:

```powershell
az containerapp env workload-profile list-supported --location swedencentral --output table
```

The script prints the values needed below, including the storage account key and Log Analytics shared key. Assign the non-secret values to variables for the deployment steps. `$frontendUrl` is the web container URL printed by the script; `$staticWebsiteUrl` is the optional static website URL. Set `$chatModel` and `$embeddingModel` to the same values you passed to the script as `-ChatModel` and `-EmbeddingModel` (defaults shown):

```powershell
$resourceGroup = 'rg-udir-chatbot-demo'
$prefix = 'udir-chatbot-demo'
$registry = '<registry-name>'
$storageAccount = '<storage-account-name>'
$frontendUrl = 'https://<web-fqdn-printed-by-script>'
$staticWebsiteUrl = '<static-website-url-printed-by-script>'
$apiUrl = 'http://<api-fqdn-printed-by-script>'
$webApiUrl = 'https://<api-fqdn-printed-by-script>/api/chat'
$imageTag = (Get-Date -Format 'yyyyMMddHHmmss')
$chatModel = 'llama3.1:8b'
$embeddingModel = 'bge-m3'
```

## GPU Ollama (optional)

GPU support is a switch. Without it, Ollama runs on the `cpu` profile (4 vCPU, 16 GiB), as before. `-EnableGpu` runs Ollama on a `gpu-t4` profile of type `Consumption-GPU-NC8as-T4` with 8 vCPU and 56 GiB memory, using the same image, models, volume, and replica settings (min and max 1). The script adds the profile to the existing environment without min or max node flags. The profile is added only when missing. An existing `gpu-t4` profile of the correct type is reused. A profile with the wrong type, or duplicate profiles, stops the script with an error and nothing is deleted or replaced. An existing environment without workload profiles, or in a different location from `-Location`, stops the script with an error. It is not recreated.

Check that the region offers the profile before you enable it. Before provider registration and any Azure resource changes, the script checks the region and stops early if the profile is not offered. Only local steps run earlier: the Azure CLI check, subscription selection, and the `containerapp` extension install. Existing GPU environments are also checked for location, duplicate `gpu-t4` profiles, and profile type before the CPU profile is changed:

```powershell
az containerapp env workload-profile list-supported --location swedencentral --query "[].name" --output tsv
```

Quota and capacity are not checked or requested by the script. Confirm T4 quota at [Container Apps GPU quotas](https://learn.microsoft.com/en-us/azure/container-apps/quotas#gpu-quotas) before you enable it. The script prints a warning before it allocates the profile. Allocation can fail if capacity is unavailable. Follow the [GPU image generation tutorial](https://learn.microsoft.com/en-us/azure/container-apps/gpu-image-generation) for background.

Enable and disable use the same parameter splat. Disabling reverts only the Ollama app to the `cpu` profile:

```powershell
$provisionParams = @{
  SubscriptionId = '<subscription-id>'
  ResourceGroup  = 'rg-udir-chatbot-demo'
  NamePrefix     = 'udir-chatbot-demo'
  Location       = 'swedencentral'
  EnableGpu      = $true   # set to $false to return Ollama to the CPU profile
}
./infra/Provision-Azure.ps1 @provisionParams
```

Pricing caution: `Consumption-GPU-NC8as-T4` is serverless Consumption GPU, not a dedicated node. While enabled with min and max replicas 1, the Ollama GPU replica is billed as active GPU time continuously, even when idle. Disabling `-EnableGpu` moves Ollama back to the `cpu` profile, which stops that replica's GPU billing. A retained, unused `gpu-t4` profile alone creates no GPU replica billing, but other apps in the environment that use it may still bill. The retained `cpu` D8 dedicated node is billed continuously in both modes. Disabling does not downsize or delete either profile. Delete the profiles manually, or delete the resource group, to stop all charges. Models persist on the `ollama-data` share at `/root/.ollama`, so switching compute does not require a model repull or an image rebuild. Rerunning the script still rebuilds and redeploys the web image as before.

Verify GPU use after the model has loaded. Run a chat request first, then check the processor column. An empty list before a model loads does not prove anything:

```powershell
az containerapp exec --resource-group $resourceGroup --name "$prefix-ollama" --command "ollama ps"
```

The `PROCESSOR` column shows `GPU` or `CPU`. A split such as `xx%/yy% CPU/GPU` is possible, because the model may not fit fully in 16 GB VRAM, and concurrent models (`OLLAMA_MAX_LOADED_MODELS=2`) share VRAM.

## Local SQLite test (optional)

Diagnostic opt-in for investigating the startup `SQLITE_BUSY` on the shared Azure Files database. `-UseLocalSqlite` points only the ingestion `ConnectionStrings__Ingestion` at `Data Source=/tmp/udir-ingestion/ingestion.db` inside the container. The app creates the parent directory itself, so no app change, image rebuild, or extra volume is needed. The `/app/data` share mount and `Ingestion__UploadPath=data/uploads` are unchanged.

- Not a durable production solution. Use a managed database for that.
- Replica or container replacement can lose job history and unfinished jobs.
- Uploads on the share persist, but the local DB does not discover existing files automatically.
- No migration: enabling leaves the shared `data/ingestion.db` untouched. Disabling returns to the shared DB, which may again fail with the original lock error. No files are deleted.
- Run the script with the same parameters you used before. The script prints the chosen DB mode.

Re-running without `-EnableGpu` moves Ollama back to the CPU profile. To keep GPU, include `-EnableGpu` explicitly. The two switches are independent and can be composed. Enable the local DB while keeping GPU:

```powershell
$provisionParams = @{
  SubscriptionId = '<subscription-id>'
  ResourceGroup  = 'rg-udir-chatbot-demo'
  NamePrefix     = 'udir-chatbot-demo'
  Location       = 'swedencentral'
  EnableGpu      = $true   # omit or set $false to return Ollama to the CPU profile
  UseLocalSqlite = $true   # set to $false to return ingestion to the shared DB
}
./infra/Provision-Azure.ps1 @provisionParams
```

Disable the local DB (back to the shared DB), keeping the same splat:

```powershell
$provisionParams['UseLocalSqlite'] = $false
./infra/Provision-Azure.ps1 @provisionParams
```

Note that a full provisioning rerun rebuilds and redeploys the web image. No backend image rebuild is needed for this mode.

## Deploy containers

The script has already built and deployed the web container (`$frontendUrl`). The commands below deploy only the API and ingestion images, which remain a manual step. Run them from the repository root. ACR Tasks performs the builds in Azure, so local Docker is not required.

```powershell
az acr build `
  --registry $registry `
  --image "udir-chatbot-api:$imageTag" `
  --file src/Udir.Chatbot.Api/Dockerfile .

az acr build `
  --registry $registry `
  --image "udir-chatbot-ingestion:$imageTag" `
  --file src/Udir.Chatbot.Ingestion/Dockerfile .

$loginServer = az acr show --name $registry --query loginServer --output tsv

az containerapp update `
  --resource-group $resourceGroup `
  --name "$prefix-api" `
  --image "$loginServer/udir-chatbot-api:$imageTag"

az containerapp update `
  --resource-group $resourceGroup `
  --name "$prefix-ingestion" `
  --image "$loginServer/udir-chatbot-ingestion:$imageTag"
```

## Load Ollama models

The model files persist on the `ollama-data` Azure Files share. Pull both models after the first deployment and whenever model names change. The commands use the `$chatModel` and `$embeddingModel` variables set above:

```powershell
az containerapp exec `
  --resource-group $resourceGroup `
  --name "$prefix-ollama" `
  --command "ollama pull $embeddingModel"

az containerapp exec `
  --resource-group $resourceGroup `
  --name "$prefix-ollama" `
  --command "ollama pull $chatModel"
```

## Publish frontend (optional static website)

The web container is deployed by the script and needs no manual publishing. The static website is an optional alternative that serves the same React build from `$staticWebsiteUrl`. The frontend needs only `VITE_API_URL`, which Vite embeds at build time. The bundle is public. Use the same `$webApiUrl` (HTTPS) as the web container build. Use the HTTPS value even though the static website URL is printed over HTTP: a page loaded over HTTP can call the HTTPS API, but an HTTPS frontend must never call the plain HTTP `$apiUrl`. Setting `VITE_API_URL` at deploy time does not change the web container, which must be rebuilt by rerunning the script.

```powershell
Push-Location web
$env:VITE_API_URL = $webApiUrl
npm ci
npm test
npm run build
Pop-Location

$storageKey = az storage account keys list `
  --resource-group $resourceGroup `
  --account-name $storageAccount `
  --query '[0].value' `
  --output tsv

az storage blob upload-batch `
  --account-name $storageAccount `
  --account-key $storageKey `
  --destination '$web' `
  --source web/dist `
  --overwrite
```

## Verify

Ingestion must run successfully at least once before API readiness can pass. Run an ingestion job through the ingestion UI at `http://<ingestion-fqdn-printed-by-script>` first.

```powershell
Invoke-RestMethod "$apiUrl/health"
Invoke-RestMethod "$apiUrl/health/ready"
Invoke-WebRequest -Uri $frontendUrl -UseBasicParsing | Select-Object StatusCode
az containerapp show --resource-group $resourceGroup --name "$prefix-web" --query 'properties.template.containers[0].image' --output tsv
az containerapp logs show --resource-group $resourceGroup --name "$prefix-api" --follow
az vm run-command invoke --resource-group $resourceGroup --name "$prefix-qdrant" --command-id RunShellScript --scripts 'curl --fail http://localhost:6333/readyz'
```

Open `$frontendUrl` (HTTPS) in a browser after the API and the Ollama models are deployed, and confirm that chat works. Use the `https://` URL. The web container is served over HTTPS and its baked-in API URL is `$webApiUrl` (HTTPS), so chat requests are not blocked as mixed content. The plain HTTP `$apiUrl` is for anonymous direct access and health checks (for example from `Invoke-RestMethod`), not for browser pages served over HTTPS.

Errors and readiness responses include full diagnostic detail, and API logs use Trace level, so logs show request content and secrets may appear in them.

## Teardown

Delete the whole resource group as soon as the demo is finished. This removes every resource the script created:

```powershell
az group delete --name $resourceGroup --yes --no-wait
```

Then manually delete any old Microsoft Entra applications from previous script versions, and rotate or discard every credential printed to the terminal.

## Known limitations

- Ingestion, Ollama, and Qdrant are not protected. Anyone who can reach them can read, change, or delete data.
- Qdrant uses the VM's managed OS disk. Qdrant does not support network filesystems such as Azure Files.
- Ingestion uses one replica because its SQLite database and in-process queue are not designed for horizontal scaling.
- The upstream Ollama and Qdrant image parameters default to `latest`.
- Backups, custom domains, private endpoints, WAF, alerting, and disaster recovery are not included.
