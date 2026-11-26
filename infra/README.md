# Azure provisioning (disposable demo only)

> **DANGER: DISPOSABLE DEMO ONLY.** `Provision-Azure.ps1` deliberately creates publicly reachable, anonymous, insecure infrastructure and prints secrets to the terminal.
>
> - Use only a dedicated, disposable subscription or resource group. Never use it for production, shared environments, or any environment that holds real or sensitive data.
> - Anyone on the internet can access, modify, exfiltrate, or abuse the services, and they can incur cost on your subscription.
> - Delete the resource group immediately after use (see [Teardown](#teardown)).
> - Terminal output, shell history, and transcripts expose the storage account key and Log Analytics shared key. Treat every printed credential as compromised and rotate it or delete the resources.

`Provision-Azure.ps1` provisions the Azure resources for this demo. It deliberately stops before building or publishing application artifacts. `infra/main.bicep` is an inactive legacy sketch: the script does not invoke it, and it does not describe the topology below. Do not deploy it.

## Architecture

The architecture is intentionally open. The public application and data services (API, ingestion UI, Ollama, Qdrant, and the static frontend) are anonymous, unrestricted, and not hardened. Azure management and build operations (`az`, ACR Tasks builds, image pushes) still require Azure authentication (`az login`) over HTTPS.

- Azure Container Registry (Standard SKU) stores the API and ingestion images. The script creates the registry without anonymous pull and then applies `az acr update` with anonymous pull, public network access, and the admin user enabled, so new and existing registries end in the same state. Container Apps pull from the public registry hostname without registry credentials. Pushing and building still require Azure authentication.
- Reconciliation removes legacy pull setup from the API and ingestion apps left by older secure deployments: their Container App registry entry for the registry, the system-assigned identity's `AcrPull` role assignment on the registry, and the system-assigned identity itself (plus a user-assigned identity only if the registry entry referenced one). Newly created apps have no identity or registry entry. These removals are one-way cleanup; the script never grants `AcrPull` or sets registry credentials.
- Azure Container Apps hosts the API, the ingestion UI, and Ollama. The API, ingestion, and Ollama apps have external ingress over plain HTTP (`--allow-insecure`). None of them requires authentication. Ingestion is not behind Easy Auth.
- A dedicated CPU workload profile hosts Ollama with 4 vCPU and 16 GiB memory. CPU inference is significantly slower than GPU inference, and the dedicated node is billed while running.
- A public Ubuntu VM hosts Qdrant on its managed OS disk. It has a Standard static public IP, SSH access, and a network security group rule `AllowEverythingInbound` that allows all inbound traffic. Qdrant is reachable publicly on port 6333. A NAT gateway is not used for Qdrant.
- Azure Files persists Ollama models and ingestion SQLite/uploads. Storage account keys are required for the share.
- Azure Storage static website hosting serves the React build. The storage account has secure transfer disabled, minimum TLS 1.0, public blob access enabled, shared key access enabled, public network access enabled, and default action `Allow`.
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
- Migration cleanup of legacy `AcrPull` role assignments additionally needs role-assignment list/delete permission at the ACR scope, e.g. RBAC Administrator, User Access Administrator, or Owner.
- An Azure region that offers the selected dedicated Container Apps workload profile. The default profile type is `D8`.
- Quota for the dedicated Container Apps profile and the Qdrant VM size (`Standard_D4s_v5` by default).

## Provision

```powershell
./infra/Provision-Azure.ps1 `
  -SubscriptionId '<subscription-id>' `
  -ResourceGroup 'rg-udir-chatbot-demo' `
  -NamePrefix 'udir-chatbot-demo' `
  -Location 'norwayeast'
```

Parameters (all others use defaults):

| Parameter | Default | Notes |
| --- | --- | --- |
| `-SubscriptionId` | required | Use a disposable subscription. |
| `-ResourceGroup` | required | Use a dedicated, disposable resource group. |
| `-NamePrefix` | required | 3 to 20 lowercase letters, digits, or single hyphens; starts with a letter, ends with a letter or digit. The storage account name is the first 14 characters of the prefix with hyphens removed, plus an 8-character hash and `st` (always 24 characters or fewer). |
| `-Location` | `norwayeast` | Azure region. |
| `-CpuWorkloadProfileType` | `D8` | Dedicated Container Apps workload profile type. |
| `-ChatModel` | `llama3.1:8b` | Ollama chat model. |
| `-EmbeddingModel` | `bge-m3` | Ollama embedding model. |
| `-QdrantCollection` | `udir-praver` | Qdrant collection name. |
| `-OllamaImage` | `ollama/ollama:latest` | Ollama image. |
| `-QdrantImage` | `qdrant/qdrant:latest` | Qdrant image. |
| `-QdrantVmSize` | `Standard_D4s_v5` | Qdrant VM size. |

Names are deterministic for a subscription and prefix. The script can create missing resources and refresh settings, but it does not reconcile every property of pre-existing resources. Do not reuse a prefix for unrelated deployments. A workload profile type cannot be changed in place. To list profile types available in the region:

```powershell
az containerapp env workload-profile list-supported --location norwayeast --output table
```

The script prints the values needed below, including the storage account key and Log Analytics shared key. Assign the non-secret values to variables for the deployment steps. Set `$chatModel` and `$embeddingModel` to the same values you passed to the script as `-ChatModel` and `-EmbeddingModel` (defaults shown):

```powershell
$resourceGroup = 'rg-udir-chatbot-demo'
$prefix = 'udir-chatbot-demo'
$registry = '<registry-name>'
$storageAccount = '<storage-account-name>'
$frontendUrl = '<frontend-url-printed-by-script>'
$apiUrl = 'http://<api-fqdn-printed-by-script>'
$imageTag = (Get-Date -Format 'yyyyMMddHHmmss')
$chatModel = 'llama3.1:8b'
$embeddingModel = 'bge-m3'
```

## Deploy containers

Run these commands from the repository root. ACR Tasks performs the builds in Azure, so local Docker is not required.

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

## Publish frontend

The frontend needs only `VITE_API_URL`, which Vite embeds at build time. The bundle is public.

```powershell
Push-Location web
$env:VITE_API_URL = "$apiUrl/api/chat"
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
az containerapp logs show --resource-group $resourceGroup --name "$prefix-api" --follow
az vm run-command invoke --resource-group $resourceGroup --name "$prefix-qdrant" --command-id RunShellScript --scripts 'curl --fail http://localhost:6333/readyz'
```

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
