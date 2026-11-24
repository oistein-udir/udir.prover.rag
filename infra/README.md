# Azure provisioning

`Provision-Azure.ps1` provisions the Azure resources needed by this repository. It deliberately stops before building or publishing application artifacts.

## Architecture

- Azure Container Registry stores the API and ingestion images.
- Azure Container Apps hosts the public API, Entra-protected ingestion UI, and private Ollama.
- A dedicated CPU workload profile hosts Ollama with 4 vCPU and 16 GiB memory. CPU inference is significantly slower than GPU inference and the dedicated node is billed while running.
- A private Ubuntu VM hosts Qdrant on its managed OS disk. Its network security group accepts only Qdrant traffic from the virtual network, and a NAT gateway provides outbound bootstrap access without assigning a public IP to the VM.
- Azure Files persists Ollama models and ingestion SQLite/uploads.
- Azure Storage static website hosting serves the React build.
- Log Analytics receives Container Apps logs.
- Three single-tenant Microsoft Entra applications provide SPA/API authentication and protect the ingestion endpoint.

The API and ingestion apps initially run Microsoft's Container Apps sample image. This reserves their stable URLs so Entra and CORS can be configured before application images are built.

## Prerequisites

- PowerShell 7.3 or later.
- Azure CLI, authenticated with `az login`.
- Permission to create resources, role assignments, and Entra applications in the target tenant.
- An Azure region that offers the selected dedicated Container Apps workload profile. The default is `D8`.
- Quota for the dedicated Container Apps profile and the Qdrant VM size (`Standard_D4s_v5` by default).

## Provision

The ingestion application does not implement authentication itself, so the script enables Container Apps built-in Microsoft Entra authentication in front of every route. It remains publicly reachable and keeps one replica running, but anonymous requests are redirected to tenant sign-in.

```powershell
./infra/Provision-Azure.ps1 `
  -SubscriptionId '<subscription-id>' `
  -ResourceGroup 'rg-udir-chatbot-dev' `
  -NamePrefix 'udir-chatbot-dev' `
  -Location 'norwayeast'
```

The signed-in Azure CLI user is assigned as the initial ingestion operator. When provisioning through a service principal, or to select another user or group, pass its Entra object ID with `-IngestionOperatorObjectId`.

Names are deterministic for a subscription and prefix, and the script can safely create missing resources and refresh application settings. It does not reconcile every property of pre-existing resources. Do not use the same prefix for unrelated deployments. A workload profile type cannot be changed in place. To select a profile available in the region, pass `-CpuWorkloadProfileType`; list options with:

```powershell
az containerapp env workload-profile list-supported --location norwayeast --output table
```

The script prints all values needed below. Assign them to variables for the deployment steps:

```powershell
$resourceGroup = 'rg-udir-chatbot-dev'
$prefix = 'udir-chatbot-dev'
$registry = '<registry-name>'
$storageAccount = '<storage-account-name>'
$tenantId = '<tenant-id>'
$spaClientId = '<spa-client-id>'
$apiClientId = '<api-client-id>'
$frontendUrl = '<https://storage-endpoint>'
$apiUrl = '<https://api-container-app-hostname>'
$imageTag = (Get-Date -Format 'yyyyMMddHHmmss')
```

## Deploy containers

Run these commands from the repository root. ACR Tasks performs the builds in Azure, so local Docker is not required.

```powershell
az acr build `
  --registry $registry `
  --image "udir-chatbot-api:$imageTag" `
  --file Dockerfile .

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

The model files persist on the `ollama-data` Azure Files share. Pull both models after the first deployment and whenever model names change:

```powershell
az containerapp exec `
  --resource-group $resourceGroup `
  --name "$prefix-ollama" `
  --command 'ollama pull bge-m3'

az containerapp exec `
  --resource-group $resourceGroup `
  --name "$prefix-ollama" `
  --command 'ollama pull llama3.1:8b'
```

## Publish frontend

Vite embeds these settings at build time. They are public identifiers and URLs, not secrets.

```powershell
Push-Location web
$env:VITE_AUTH_DISABLED = 'false'
$env:VITE_ENTRA_CLIENT_ID = $spaClientId
$env:VITE_ENTRA_AUTHORITY = "https://login.microsoftonline.com/$tenantId"
$env:VITE_API_SCOPE = "api://$apiClientId/access_as_user"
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

Ingestion must run successfully at least once before API readiness can pass.

```powershell
Invoke-RestMethod "$apiUrl/health"
Invoke-RestMethod "$apiUrl/health/ready"
az containerapp logs show --resource-group $resourceGroup --name "$prefix-api" --follow
az vm run-command invoke --resource-group $resourceGroup --name "$prefix-qdrant" --command-id RunShellScript --scripts 'curl --fail http://localhost:6333/readyz'
```

## Security and operations

- The ingestion code is unauthenticated, but Container Apps built-in Entra authentication protects its public ingress. The Enterprise Application requires assignment and the script assigns only the selected ingestion operator initially. Add approved users/groups through Entra Enterprise Applications.
- Ollama uses internal Container Apps ingress. Qdrant runs on a VM and its NSG permits port 6333 only from the virtual network.
- Qdrant uses the VM's managed OS disk because Qdrant does not support network filesystems such as Azure Files. For stronger data-disk lifecycle separation, backup/restore automation, and high availability, move it to a dedicated managed data disk, a supported Qdrant cluster, or Qdrant Cloud.
- Ingestion uses one replica because its SQLite database and in-process queue are not designed for horizontal scaling.
- The upstream Ollama and Qdrant image parameters default to `latest` to match the repository's current Compose setup. Pin approved versions for production.
- Backups, custom domains, private endpoints, WAF, alerting, and disaster recovery are not included. Add them according to the target environment's operational requirements.
