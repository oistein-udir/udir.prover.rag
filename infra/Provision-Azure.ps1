#requires -Version 7.3

# DISPOSABLE DEMO ONLY. This script deliberately exposes application and data resources anonymously and publishes secrets
# (storage account key, Log Analytics shared key) to the console. Never use it for real data.

[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $SubscriptionId,

    [Parameter(Mandatory)]
    [ValidatePattern('^(?!.*--)[a-z][a-z0-9-]{1,18}[a-z0-9]$')]
    [string] $NamePrefix,

    [Parameter(Mandatory)]
    [string] $ResourceGroup,

    [string] $Location = 'swedencentral',

    [string] $CpuWorkloadProfileType = 'D8',

    [string] $ChatModel = 'llama3.1:8b',

    [string] $EmbeddingModel = 'bge-m3',

    [string] $QdrantCollection = 'udir-praver',

    [string] $OllamaImage = 'ollama/ollama:latest',

    [string] $QdrantImage = 'qdrant/qdrant:latest',

    [string] $QdrantVmSize = 'Standard_D4s_v5',

    [switch] $EnableGpu,

    [switch] $UseLocalSqlite = $false
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$webContextPath = [IO.Path]::GetFullPath((Join-Path $repositoryRoot 'web'))
$webDockerfilePath = Join-Path $webContextPath 'Dockerfile'
if (-not (Test-Path -LiteralPath $webContextPath -PathType Container)) {
    throw "Web context directory '$webContextPath' was not found. Run the script from a complete repository checkout that contains ./web."
}
if (-not (Test-Path -LiteralPath $webDockerfilePath -PathType Leaf)) {
    throw "Web Dockerfile '$webDockerfilePath' was not found. Restore web/Dockerfile before provisioning."
}

function Invoke-Az {
    param([Parameter(Mandatory)][string[]] $Arguments)

    $displayCommand = "az $($Arguments -join ' ')"
    Write-Host "+ $displayCommand" -ForegroundColor DarkGray
    $PSNativeCommandUseErrorActionPreference = $false

    # Windows Python (az) writes Unicode logs such as U+2713 to a piped stdout. With a cp1252 code page this
    # raises UnicodeEncodeError, so force UTF-8 for the az child process and the captured output decoder,
    # then restore the caller's state. A null previous value means the variable was absent.
    $previousPythonEncoding = [Environment]::GetEnvironmentVariable('PYTHONIOENCODING')
    $previousConsoleEncoding = [Console]::OutputEncoding
    try {
        [Environment]::SetEnvironmentVariable('PYTHONIOENCODING', 'utf-8')
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        $output = & az @Arguments
        $exitCode = $LASTEXITCODE
    }
    finally {
        try {
            [Console]::OutputEncoding = $previousConsoleEncoding
        }
        finally {
            [Environment]::SetEnvironmentVariable('PYTHONIOENCODING', $previousPythonEncoding)
        }
    }

    $text = ($output -join "`n").Trim()
    if ($text) {
        Write-Host $text
    }
    if ($exitCode -ne 0) {
        throw "Azure CLI failed with exit code $exitCode while running: $displayCommand"
    }
    return $text
}

function Test-AzItem {
    param(
        [Parameter(Mandatory)][string[]] $Arguments,
        [Parameter(Mandatory)][string] $Query
    )

    $count = Invoke-Az -Arguments ($Arguments + @('--query', $Query, '--output', 'tsv', '--only-show-errors'))
    return [int]$count -gt 0
}

function Wait-ProviderRegistration {
    param([Parameter(Mandatory)][string] $Namespace)

    Write-Host "Registering resource provider $Namespace..."
    [void](Invoke-Az -Arguments @('provider', 'register', '--namespace', $Namespace, '--output', 'none', '--only-show-errors'))

    $deadline = [DateTime]::UtcNow.AddMinutes(10)
    do {
        $state = Invoke-Az -Arguments @(
            'provider', 'show', '--namespace', $Namespace,
            '--query', 'registrationState', '--output', 'tsv', '--only-show-errors'
        )
        if ($state -eq 'Registered') {
            return
        }
        Start-Sleep -Seconds 5
    } while ([DateTime]::UtcNow -lt $deadline)

    throw "Resource provider $Namespace was not registered within 10 minutes."
}

function Get-StableSuffix {
    param([Parameter(Mandatory)][string] $Value)

    $bytes = [Text.Encoding]::UTF8.GetBytes($Value)
    $hash = [Security.Cryptography.SHA256]::HashData($bytes)
    return ([Convert]::ToHexString($hash).Substring(0, 8)).ToLowerInvariant()
}

function Set-ContainerAppVolume {
    param(
        [Parameter(Mandatory)][string] $AppName,
        [Parameter(Mandatory)][string] $ContainerName,
        [Parameter(Mandatory)][string] $VolumeName,
        [Parameter(Mandatory)][string] $EnvironmentStorageName,
        [Parameter(Mandatory)][string] $MountPath
    )

    $app = Invoke-Az -Arguments @(
        'containerapp', 'show', '--name', $AppName, '--resource-group', $ResourceGroup,
        '--output', 'json', '--only-show-errors'
    ) | ConvertFrom-Json

    $container = @($app.properties.template.containers | Where-Object { $_.name -eq $ContainerName })
    if ($container.Count -ne 1) {
        throw "Expected one container named '$ContainerName' in '$AppName'."
    }

    $volumesProperty = $app.properties.template.PSObject.Properties['volumes']
    $volumes = if ($volumesProperty -and $null -ne $volumesProperty.Value) {
        @($app.properties.template.volumes)
    }
    else {
        @()
    }
    $mountsProperty = $container[0].PSObject.Properties['volumeMounts']
    $mounts = if ($mountsProperty -and $null -ne $mountsProperty.Value) {
        @($container[0].volumeMounts)
    }
    else {
        @()
    }
    $existingVolume = @($volumes | Where-Object {
        $_.name -eq $VolumeName -and $_.storageName -eq $EnvironmentStorageName
    })
    $existingMount = @($mounts | Where-Object {
        $_.volumeName -eq $VolumeName -and $_.mountPath -eq $MountPath
    })
    if ($existingVolume.Count -eq 1 -and $existingMount.Count -eq 1) {
        return
    }

    $updatedVolumes = @($volumes | Where-Object { $null -ne $_ -and $_.name -ne $VolumeName }) + @(
        [pscustomobject]@{
            name = $VolumeName
            storageName = $EnvironmentStorageName
            storageType = 'AzureFile'
        }
    )
    $updatedMounts = @($mounts | Where-Object { $null -ne $_ -and $_.volumeName -ne $VolumeName }) + @(
        [pscustomobject]@{
            volumeName = $VolumeName
            mountPath = $MountPath
        }
    )
    $app.properties.template | Add-Member -NotePropertyName volumes -NotePropertyValue $updatedVolumes -Force
    $container[0] | Add-Member -NotePropertyName volumeMounts -NotePropertyValue $updatedMounts -Force

    $tempFile = Join-Path ([IO.Path]::GetTempPath()) "udir-containerapp-$([Guid]::NewGuid()).json"
    try {
        $app | ConvertTo-Json -Depth 100 | Set-Content -Path $tempFile -Encoding utf8
        [void](Invoke-Az -Arguments @(
            'containerapp', 'update', '--name', $AppName, '--resource-group', $ResourceGroup,
            '--yaml', $tempFile, '--output', 'none', '--only-show-errors'
        ))
    }
    finally {
        Remove-Item -Path $tempFile -Force -ErrorAction SilentlyContinue
    }
}

function Ensure-ContainerApp {
    param(
        [Parameter(Mandatory)][string] $AppName,
        [Parameter(Mandatory)][string] $ContainerName,
        [Parameter(Mandatory)][string] $Image,
        [Parameter(Mandatory)][ValidateSet('external', 'internal')][string] $Ingress,
        [Parameter(Mandatory)][int] $TargetPort,
        [Parameter(Mandatory)][decimal] $Cpu,
        [Parameter(Mandatory)][string] $Memory,
        [Parameter(Mandatory)][int] $MinReplicas,
        [Parameter(Mandatory)][int] $MaxReplicas,
        [Parameter(Mandatory)][string] $WorkloadProfile,
        [string[]] $EnvironmentVariables = @(),
        [string[]] $RemoveEnvironmentVariables = @(),
        [switch] $PreserveExistingImage
    )

    $exists = Test-AzItem -Arguments @('containerapp', 'list', '--resource-group', $ResourceGroup) `
        -Query "[?name=='$AppName'] | length(@)"

    if (-not $exists) {
        Write-Host "Creating Container App $AppName..."
        $arguments = @(
            'containerapp', 'create', '--name', $AppName, '--resource-group', $ResourceGroup,
            '--environment', $environmentName, '--container-name', $ContainerName,
            '--image', $Image, '--ingress', $Ingress, '--target-port', $TargetPort.ToString(),
            '--transport', 'http', '--allow-insecure',
            '--cpu', $Cpu.ToString([Globalization.CultureInfo]::InvariantCulture),
            '--memory', $Memory, '--min-replicas', $MinReplicas.ToString(),
            '--max-replicas', $MaxReplicas.ToString(), '--workload-profile-name', $WorkloadProfile,
            '--revisions-mode', 'single', '--output', 'none', '--only-show-errors'
        )
        if ($EnvironmentVariables.Count -gt 0) {
            $arguments += '--env-vars'
            $arguments += $EnvironmentVariables
        }
        [void](Invoke-Az -Arguments $arguments)
        return
    }

    $arguments = @(
        'containerapp', 'update', '--name', $AppName, '--resource-group', $ResourceGroup,
        '--container-name', $ContainerName, '--workload-profile-name', $WorkloadProfile,
        '--cpu', $Cpu.ToString([Globalization.CultureInfo]::InvariantCulture), '--memory', $Memory,
        '--min-replicas', $MinReplicas.ToString(), '--max-replicas', $MaxReplicas.ToString()
    )
    if (-not $PreserveExistingImage) {
        $arguments += @('--image', $Image)
    }
    if ($RemoveEnvironmentVariables.Count -gt 0) {
        $arguments += '--remove-env-vars'
        $arguments += $RemoveEnvironmentVariables
    }
    if ($EnvironmentVariables.Count -gt 0) {
        $arguments += '--set-env-vars'
        $arguments += $EnvironmentVariables
    }
    $arguments += @('--output', 'none', '--only-show-errors')
    [void](Invoke-Az -Arguments $arguments)

    [void](Invoke-Az -Arguments @(
        'containerapp', 'ingress', 'update', '--name', $AppName, '--resource-group', $ResourceGroup,
        '--type', $Ingress, '--target-port', $TargetPort.ToString(), '--transport', 'http',
        '--allow-insecure', '--output', 'none', '--only-show-errors'
    ))
}

function Set-ContainerAppWideOpen {
    param([Parameter(Mandatory)][string] $AppName)

    Write-Host "Opening Container App $AppName to anonymous public access..."

    # Easy Auth: disable, allow anonymous, do not require HTTPS, no token store.
    [void](Invoke-Az -Arguments @(
        'containerapp', 'auth', 'update', '--name', $AppName, '--resource-group', $ResourceGroup,
        '--enabled', 'false', '--unauthenticated-client-action', 'AllowAnonymous',
        '--require-https', 'false', '--token-store', 'false', '--yes',
        '--output', 'none', '--only-show-errors'
    ))

    # Remove all ingress IP access restrictions (read names via show, then remove each by rule name).
    $restrictionJson = Invoke-Az -Arguments @(
        'containerapp', 'show', '--name', $AppName, '--resource-group', $ResourceGroup,
        '--query', 'properties.configuration.ingress.ipSecurityRestrictions[].name',
        '--output', 'json', '--only-show-errors'
    )
    $restrictionNames = @($restrictionJson | ConvertFrom-Json | Where-Object { $_ })
    foreach ($ruleName in $restrictionNames) {
        [void](Invoke-Az -Arguments @(
            'containerapp', 'ingress', 'access-restriction', 'remove', '--name', $AppName,
            '--resource-group', $ResourceGroup, '--rule-name', [string]$ruleName,
            '--output', 'none', '--only-show-errors'
        ))
    }

    # Wildcard CORS. Credentials stay false (wildcard origins are incompatible with credentials).
    [void](Invoke-Az -Arguments @(
        'containerapp', 'ingress', 'cors', 'enable', '--name', $AppName, '--resource-group', $ResourceGroup,
        '--allowed-origins', '*', '--allowed-methods', '*', '--allowed-headers', '*', '--expose-headers', '*',
        '--max-age', '86400', '--allow-credentials', 'false', '--output', 'none', '--only-show-errors'
    ))

    # Clear any client-certificate requirement on ingress (ARM property; no first-class CLI flag).
    $containerAppUrl = "https://management.azure.com/subscriptions/$SubscriptionId/resourceGroups/$ResourceGroup/providers/Microsoft.App/containerApps/${AppName}?api-version=2024-03-01"
    $bodyFile = Join-Path ([IO.Path]::GetTempPath()) "udir-containerapp-clientcert-$([Guid]::NewGuid()).json"
    try {
        [IO.File]::WriteAllText($bodyFile, '{"properties":{"configuration":{"ingress":{"clientCertificateMode":"ignore"}}}}', [Text.UTF8Encoding]::new($false))
        [void](Invoke-Az -Arguments @(
            'rest', '--method', 'patch', '--url', $containerAppUrl,
            '--body', "@$bodyFile",
            '--headers', 'Content-Type=application/json',
            '--output', 'none', '--only-show-errors'
        ))
    }
    finally {
        Remove-Item -Path $bodyFile -Force -ErrorAction SilentlyContinue
    }
}

function Remove-ContainerAppAcrPullConfig {
    param([Parameter(Mandatory)][string] $AppName)

    # Migration cleanup only: removes registry credentials, AcrPull grants, and identities left by older secure deployments.
    # Idempotent: every step is skipped when its target is absent. Nothing here creates identities or role assignments.
    $registries = @(Invoke-Az -Arguments @(
        'containerapp', 'registry', 'list', '--name', $AppName, '--resource-group', $ResourceGroup,
        '--output', 'json', '--only-show-errors'
    ) | ConvertFrom-Json | Where-Object { $null -ne $_ -and $null -ne $_.PSObject.Properties['server'] -and $_.PSObject.Properties['server'].Value -eq $acrLoginServer })

    $registryIdentityProperty = if ($registries.Count -gt 0) { $registries[0].PSObject.Properties['identity'] } else { $null }
    $registryIdentity = if ($registryIdentityProperty -and $null -ne $registryIdentityProperty.Value) { [string]$registryIdentityProperty.Value } else { '' }

    $identityJson = Invoke-Az -Arguments @(
        'containerapp', 'show', '--name', $AppName, '--resource-group', $ResourceGroup,
        '--query', '{type:identity.type,principalId:identity.principalId,userAssignedIdentities:identity.userAssignedIdentities}', '--output', 'json', '--only-show-errors'
    )
    $identity = $identityJson | ConvertFrom-Json
    $principalId = if ($identity) { [string]$identity.principalId } else { '' }
    $hasSystemIdentity = [bool]($identity -and $identity.type -match 'SystemAssigned')

    if ($registries.Count -gt 0) {
        Write-Host "Removing legacy registry credentials for $acrLoginServer from $AppName..."
        [void](Invoke-Az -Arguments @(
            'containerapp', 'registry', 'remove', '--name', $AppName, '--resource-group', $ResourceGroup,
            '--server', $acrLoginServer, '--output', 'none', '--only-show-errors'
        ))
    }

    if ($principalId) {
        $acrId = Invoke-Az -Arguments @(
            'acr', 'show', '--name', $acrName, '--resource-group', $ResourceGroup,
            '--query', 'id', '--output', 'tsv', '--only-show-errors'
        )
        $hasAcrPull = Test-AzItem -Arguments @(
            'role', 'assignment', 'list', '--assignee-object-id', $principalId, '--scope', $acrId, '--role', 'AcrPull'
        ) -Query 'length(@)'
        if ($hasAcrPull) {
            Write-Host "Removing legacy AcrPull assignment for $AppName on $acrName..."
            [void](Invoke-Az -Arguments @(
                'role', 'assignment', 'delete', '--assignee-object-id', $principalId, '--scope', $acrId,
                '--role', 'AcrPull', '--output', 'none', '--only-show-errors'
            ))
        }
    }

    if ($hasSystemIdentity) {
        Write-Host "Removing legacy system-assigned identity from $AppName..."
        [void](Invoke-Az -Arguments @(
            'containerapp', 'identity', 'remove', '--name', $AppName, '--resource-group', $ResourceGroup,
            '--system-assigned', '--output', 'none', '--only-show-errors'
        ))
    }

    # Only a user-assigned identity that the registry entry actually referenced is removed; the identity resource itself is kept.
    $userIdentityIds = if ($identity -and $identity.userAssignedIdentities) {
        @($identity.userAssignedIdentities.PSObject.Properties.Name)
    } else {
        @()
    }
    $legacyUserIdentity = @($userIdentityIds | Where-Object { $registryIdentity -and $_ -ieq $registryIdentity })
    if ($legacyUserIdentity.Count -gt 0) {
        Write-Host "Removing legacy user-assigned identity from $AppName..."
        [void](Invoke-Az -Arguments @(
            'containerapp', 'identity', 'remove', '--name', $AppName, '--resource-group', $ResourceGroup,
            '--user-assigned', $legacyUserIdentity[0], '--output', 'none', '--only-show-errors'
        ))
    }
}

if (-not (Get-Command az -ErrorAction SilentlyContinue)) {
    throw 'Azure CLI is required. Install it from https://aka.ms/installazurecli and run az login.'
}

[void](Invoke-Az -Arguments @('account', 'show', '--output', 'none', '--only-show-errors'))

[void](Invoke-Az -Arguments @('account', 'set', '--subscription', $SubscriptionId, '--output', 'none', '--only-show-errors'))

Write-Host 'Installing or updating the Azure Container Apps CLI extension...'
[void](Invoke-Az -Arguments @('extension', 'add', '--name', 'containerapp', '--upgrade', '--output', 'none', '--only-show-errors'))

$supportedProfiles = @((Invoke-Az -Arguments @(
    'containerapp', 'env', 'workload-profile', 'list-supported', '--location', $Location,
    '--output', 'json', '--only-show-errors'
) | ConvertFrom-Json) | ForEach-Object { $_.name })
if ($CpuWorkloadProfileType -notin $supportedProfiles) {
    throw "Workload profile '$CpuWorkloadProfileType' is not offered in '$Location'. Supported profiles: $($supportedProfiles -join ', ')."
}
$gpuWorkloadProfileName = 'gpu-t4'
$gpuWorkloadProfileType = 'Consumption-GPU-NC8as-T4'
if ($EnableGpu -and $gpuWorkloadProfileType -notin $supportedProfiles) {
    throw "GPU workload profile '$gpuWorkloadProfileType' is not offered in '$Location'. Use a region that offers it (supported profiles: $($supportedProfiles -join ', ')) or omit -EnableGpu to use the CPU default."
}

foreach ($provider in @('Microsoft.App', 'Microsoft.Compute', 'Microsoft.ContainerRegistry', 'Microsoft.Network', 'Microsoft.OperationalInsights', 'Microsoft.Storage')) {
    Wait-ProviderRegistration -Namespace $provider
}

$suffix = Get-StableSuffix -Value "$SubscriptionId/$NamePrefix"
$compactPrefix = $NamePrefix.Replace('-', '')
$environmentName = "$NamePrefix-env"
$workspaceName = "$NamePrefix-logs"
$acrName = "$compactPrefix${suffix}acr"
# Storage names are 3-24 lowercase alphanumerics: truncate the compact prefix to 14 chars so that 14 + 8 (suffix) + 2 ("st") <= 24.
$storageCompactPrefix = $compactPrefix.Substring(0, [Math]::Min(14, $compactPrefix.Length))
$storageAccountName = "$storageCompactPrefix${suffix}st"
$apiName = "$NamePrefix-api"
$ingestionName = "$NamePrefix-ingestion"
$webName = "$NamePrefix-web"
$ollamaName = "$NamePrefix-ollama"
$qdrantName = "$NamePrefix-qdrant"
$vnetName = "$NamePrefix-vnet"
$qdrantNsgName = "$NamePrefix-qdrant-nsg"
$natGatewayName = "$NamePrefix-nat"
$natPublicIpName = "$NamePrefix-nat-pip"
$qdrantPublicIpName = "$NamePrefix-qdrant-pip"
$ollamaStorageName = 'ollama-data'
$ingestionStorageName = 'ingestion-data'
$placeholderImage = 'mcr.microsoft.com/dotnet/samples:aspnetapp'

if ($environmentName.Length -gt 32 -or $ingestionName.Length -gt 32) {
    throw 'NamePrefix produces a Container Apps name longer than 32 characters. Use a shorter prefix.'
}
if ($storageAccountName.Length -gt 24) {
    throw 'NamePrefix produces a storage account name longer than 24 characters. Use a shorter prefix.'
}

Write-Host "Creating or updating resource group $ResourceGroup in $Location..."
[void](Invoke-Az -Arguments @(
    'group', 'create', '--name', $ResourceGroup, '--location', $Location,
    '--output', 'none', '--only-show-errors'
))
[void](Invoke-Az -Arguments @(
    'group', 'update', '--name', $ResourceGroup,
    '--set', 'tags.application=udir-chatbot', 'tags.managed-by=Provision-Azure.ps1',
    '--output', 'none', '--only-show-errors'
))

$workspaceExists = Test-AzItem -Arguments @('monitor', 'log-analytics', 'workspace', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$workspaceName'] | length(@)"
if (-not $workspaceExists) {
    Write-Host "Creating Log Analytics workspace $workspaceName..."
    [void](Invoke-Az -Arguments @(
        'monitor', 'log-analytics', 'workspace', 'create', '--name', $workspaceName,
        '--resource-group', $ResourceGroup, '--location', $Location,
        '--retention-time', '30', '--output', 'none', '--only-show-errors'
    ))
}
$workspaceCustomerId = Invoke-Az -Arguments @(
    'monitor', 'log-analytics', 'workspace', 'show', '--name', $workspaceName,
    '--resource-group', $ResourceGroup, '--query', 'customerId', '--output', 'tsv', '--only-show-errors'
)
$workspaceKey = Invoke-Az -Arguments @(
    'monitor', 'log-analytics', 'workspace', 'get-shared-keys', '--name', $workspaceName,
    '--resource-group', $ResourceGroup, '--query', 'primarySharedKey', '--output', 'tsv', '--only-show-errors'
)

$acrExists = Test-AzItem -Arguments @('acr', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$acrName'] | length(@)"
if (-not $acrExists) {
    $acrAvailable = Invoke-Az -Arguments @(
        'acr', 'check-name', '--name', $acrName, '--query', 'nameAvailable', '--output', 'tsv', '--only-show-errors'
    )
    if ($acrAvailable -ne 'true') {
        throw "The deterministic ACR name '$acrName' is unavailable. Use a different NamePrefix."
    }
    Write-Host "Creating Azure Container Registry $acrName..."
    [void](Invoke-Az -Arguments @(
        'acr', 'create', '--name', $acrName, '--resource-group', $ResourceGroup,
        '--location', $Location, '--sku', 'Standard', '--admin-enabled', 'true',
        '--public-network-enabled', 'true',
        '--output', 'none', '--only-show-errors'
    ))
}
# Anonymous pull is applied via update (not create) so fresh and existing registries converge.
[void](Invoke-Az -Arguments @(
    'acr', 'update', '--name', $acrName, '--resource-group', $ResourceGroup,
    '--sku', 'Standard', '--anonymous-pull-enabled', 'true', '--public-network-enabled', 'true',
    '--admin-enabled', 'true',
    '--output', 'none', '--only-show-errors'
))
$acrLoginServer = Invoke-Az -Arguments @(
    'acr', 'show', '--name', $acrName, '--resource-group', $ResourceGroup,
    '--query', 'loginServer', '--output', 'tsv', '--only-show-errors'
)

$storageExists = Test-AzItem -Arguments @('storage', 'account', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$storageAccountName'] | length(@)"
if (-not $storageExists) {
    $storageAvailable = Invoke-Az -Arguments @(
        'storage', 'account', 'check-name', '--name', $storageAccountName,
        '--query', 'nameAvailable', '--output', 'tsv', '--only-show-errors'
    )
    if ($storageAvailable -ne 'true') {
        throw "The deterministic storage account name '$storageAccountName' is unavailable. Use a different NamePrefix."
    }
    Write-Host "Creating storage account $storageAccountName..."
    [void](Invoke-Az -Arguments @(
        'storage', 'account', 'create', '--name', $storageAccountName,
        '--resource-group', $ResourceGroup, '--location', $Location,
        '--kind', 'StorageV2', '--sku', 'Standard_LRS', '--https-only', 'false',
        '--min-tls-version', 'TLS1_0', '--allow-blob-public-access', 'true',
        '--allow-shared-key-access', 'true', '--public-network-access', 'Enabled',
        '--default-action', 'Allow',
        '--output', 'none', '--only-show-errors'
    ))
}
[void](Invoke-Az -Arguments @(
    'storage', 'account', 'update', '--name', $storageAccountName, '--resource-group', $ResourceGroup,
    '--https-only', 'false', '--min-tls-version', 'TLS1_0', '--allow-blob-public-access', 'true',
    '--allow-shared-key-access', 'true', '--public-network-access', 'Enabled', '--default-action', 'Allow',
    '--output', 'none', '--only-show-errors'
))
$storageKey = Invoke-Az -Arguments @(
    'storage', 'account', 'keys', 'list', '--account-name', $storageAccountName,
    '--resource-group', $ResourceGroup, '--query', '[0].value', '--output', 'tsv', '--only-show-errors'
)
[void](Invoke-Az -Arguments @(
    'storage', 'blob', 'service-properties', 'update', '--account-name', $storageAccountName,
    '--account-key', $storageKey, '--static-website', '--index-document', 'index.html',
    '--404-document', 'index.html', '--output', 'none', '--only-show-errors'
))
# Static website endpoint is served over HTTP as well when secure transfer is disabled; we print the http:// form.
$frontendUrl = ((Invoke-Az -Arguments @(
    'storage', 'account', 'show', '--name', $storageAccountName, '--resource-group', $ResourceGroup,
    '--query', 'primaryEndpoints.web', '--output', 'tsv', '--only-show-errors'
)).TrimEnd('/')) -replace '^https://', 'http://'

$shares = @(
    @{ Name = $ollamaStorageName; Quota = 512 },
    @{ Name = $ingestionStorageName; Quota = 20 }
)
foreach ($share in $shares) {
    $shareExists = Invoke-Az -Arguments @(
        'storage', 'share', 'exists', '--name', $share.Name, '--account-name', $storageAccountName,
        '--account-key', $storageKey, '--query', 'exists', '--output', 'tsv', '--only-show-errors'
    )
    if ($shareExists -ne 'true') {
        Write-Host "Creating Azure Files share $($share.Name)..."
        [void](Invoke-Az -Arguments @(
            'storage', 'share', 'create', '--name', $share.Name, '--account-name', $storageAccountName,
            '--account-key', $storageKey, '--quota', $share.Quota.ToString(),
            '--output', 'none', '--only-show-errors'
        ))
    }
}

$vnetExists = Test-AzItem -Arguments @('network', 'vnet', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$vnetName'] | length(@)"
if (-not $vnetExists) {
    Write-Host "Creating virtual network $vnetName..."
    [void](Invoke-Az -Arguments @(
        'network', 'vnet', 'create', '--name', $vnetName, '--resource-group', $ResourceGroup,
        '--location', $Location, '--address-prefixes', '10.20.0.0/16',
        '--output', 'none', '--only-show-errors'
    ))
}
$qdrantSubnetExists = Test-AzItem -Arguments @(
    'network', 'vnet', 'subnet', 'list', '--vnet-name', $vnetName, '--resource-group', $ResourceGroup
) -Query "[?name=='qdrant'] | length(@)"
if (-not $qdrantSubnetExists) {
    [void](Invoke-Az -Arguments @(
        'network', 'vnet', 'subnet', 'create', '--name', 'qdrant',
        '--vnet-name', $vnetName, '--resource-group', $ResourceGroup,
        '--address-prefixes', '10.20.4.0/24', '--output', 'none', '--only-show-errors'
    ))
}
# Detach the qdrant subnet from any NAT gateway, NSG, or route table (literal 'null' clears the association).
[void](Invoke-Az -Arguments @(
    'network', 'vnet', 'subnet', 'update', '--name', 'qdrant', '--vnet-name', $vnetName,
    '--resource-group', $ResourceGroup, '--nat-gateway', 'null', '--network-security-group', 'null',
    '--route-table', 'null', '--output', 'none', '--only-show-errors'
))

# Remove the legacy NAT gateway and its public IP now that nothing references them.
$natGatewayExists = Test-AzItem -Arguments @('network', 'nat', 'gateway', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$natGatewayName'] | length(@)"
if ($natGatewayExists) {
    Write-Host "Deleting legacy NAT gateway $natGatewayName..."
    [void](Invoke-Az -Arguments @(
        'network', 'nat', 'gateway', 'delete', '--name', $natGatewayName,
        '--resource-group', $ResourceGroup, '--output', 'none', '--only-show-errors'
    ))
}
$natPublicIpExists = Test-AzItem -Arguments @('network', 'public-ip', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$natPublicIpName'] | length(@)"
if ($natPublicIpExists) {
    Write-Host "Deleting legacy NAT public IP $natPublicIpName..."
    [void](Invoke-Az -Arguments @(
        'network', 'public-ip', 'delete', '--name', $natPublicIpName,
        '--resource-group', $ResourceGroup, '--output', 'none', '--only-show-errors'
    ))
}

$qdrantPublicIpExists = Test-AzItem -Arguments @('network', 'public-ip', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$qdrantPublicIpName'] | length(@)"
if (-not $qdrantPublicIpExists) {
    Write-Host "Creating Standard static public IP $qdrantPublicIpName..."
    [void](Invoke-Az -Arguments @(
        'network', 'public-ip', 'create', '--name', $qdrantPublicIpName, '--resource-group', $ResourceGroup,
        '--location', $Location, '--sku', 'Standard', '--allocation-method', 'Static',
        '--output', 'none', '--only-show-errors'
    ))
}

# Standard public IPs need an NSG on the NIC. One allow-everything inbound rule; drop the old custom rules.
$nsgExists = Test-AzItem -Arguments @('network', 'nsg', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$qdrantNsgName'] | length(@)"
if (-not $nsgExists) {
    [void](Invoke-Az -Arguments @(
        'network', 'nsg', 'create', '--name', $qdrantNsgName, '--resource-group', $ResourceGroup,
        '--location', $Location, '--output', 'none', '--only-show-errors'
    ))
}
foreach ($oldRule in @('AllowQdrantFromVnet', 'DenyOtherVnetInbound')) {
    $oldRuleExists = Test-AzItem -Arguments @(
        'network', 'nsg', 'rule', 'list', '--nsg-name', $qdrantNsgName, '--resource-group', $ResourceGroup
    ) -Query "[?name=='$oldRule'] | length(@)"
    if ($oldRuleExists) {
        [void](Invoke-Az -Arguments @(
            'network', 'nsg', 'rule', 'delete', '--name', $oldRule, '--nsg-name', $qdrantNsgName,
            '--resource-group', $ResourceGroup, '--output', 'none', '--only-show-errors'
        ))
    }
}
$allowAllRuleExists = Test-AzItem -Arguments @(
    'network', 'nsg', 'rule', 'list', '--nsg-name', $qdrantNsgName, '--resource-group', $ResourceGroup
) -Query "[?name=='AllowEverythingInbound'] | length(@)"
$allowAllRuleArguments = @(
    '--nsg-name', $qdrantNsgName, '--resource-group', $ResourceGroup,
    '--priority', '100', '--access', 'Allow', '--protocol', '*', '--direction', 'Inbound',
    '--source-address-prefixes', '*', '--source-port-ranges', '*',
    '--destination-address-prefixes', '*', '--destination-port-ranges', '*',
    '--output', 'none', '--only-show-errors'
)
if ($allowAllRuleExists) {
    [void](Invoke-Az -Arguments (@('network', 'nsg', 'rule', 'update', '--name', 'AllowEverythingInbound') + $allowAllRuleArguments))
}
else {
    [void](Invoke-Az -Arguments (@('network', 'nsg', 'rule', 'create', '--name', 'AllowEverythingInbound') + $allowAllRuleArguments))
}

$qdrantVmExists = Test-AzItem -Arguments @('vm', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$qdrantName'] | length(@)"
if (-not $qdrantVmExists) {
    Write-Host "Creating Qdrant VM $qdrantName with managed-disk storage..."
    [void](Invoke-Az -Arguments @(
        'vm', 'create', '--name', $qdrantName, '--resource-group', $ResourceGroup,
        '--location', $Location, '--image', 'Ubuntu2204', '--size', $QdrantVmSize,
        '--vnet-name', $vnetName, '--subnet', 'qdrant', '--nsg', $qdrantNsgName,
        '--nsg-rule', 'NONE', '--public-ip-address', $qdrantPublicIpName, '--admin-username', 'azureuser',
        '--generate-ssh-keys', '--os-disk-size-gb', '128', '--storage-sku', 'Premium_LRS',
        '--output', 'none', '--only-show-errors'
    ))
}

# Attach the Standard static public IP to the VM's primary NIC (covers new and pre-existing VMs).
$qdrantNicId = Invoke-Az -Arguments @(
    'vm', 'show', '--name', $qdrantName, '--resource-group', $ResourceGroup,
    '--query', 'networkProfile.networkInterfaces[0].id', '--output', 'tsv', '--only-show-errors'
)
$qdrantNicName = $qdrantNicId.Split('/')[-1]
$qdrantIpConfigName = Invoke-Az -Arguments @(
    'network', 'nic', 'show', '--name', $qdrantNicName, '--resource-group', $ResourceGroup,
    '--query', 'ipConfigurations[0].name', '--output', 'tsv', '--only-show-errors'
)
[void](Invoke-Az -Arguments @(
    'network', 'nic', 'update', '--name', $qdrantNicName, '--resource-group', $ResourceGroup,
    '--network-security-group', $qdrantNsgName, '--output', 'none', '--only-show-errors'
))
[void](Invoke-Az -Arguments @(
    'network', 'nic', 'ip-config', 'update', '--name', $qdrantIpConfigName, '--nic-name', $qdrantNicName,
    '--resource-group', $ResourceGroup, '--public-ip-address', $qdrantPublicIpName,
    '--output', 'none', '--only-show-errors'
))

$qdrantPublicIp = Invoke-Az -Arguments @(
    'network', 'public-ip', 'show', '--name', $qdrantPublicIpName, '--resource-group', $ResourceGroup,
    '--query', 'ipAddress', '--output', 'tsv', '--only-show-errors'
)

Write-Host 'Installing or refreshing Qdrant on its VM...'
$qdrantReadySentinel = "QDRANT_READY_$([Guid]::NewGuid().ToString('N'))"
# $qdrantImage is supplied via --parameters and referenced quoted; it is never interpolated into the script text.
$qdrantBootstrap = 'set -eu; export DEBIAN_FRONTEND=noninteractive; if ! command -v docker >/dev/null 2>&1; then apt-get update; apt-get install -y docker.io; fi; if ! command -v curl >/dev/null 2>&1; then apt-get update; apt-get install -y curl; fi; systemctl enable --now docker; mkdir -p /var/lib/qdrant; docker pull "$qdrantImage"; docker rm -f qdrant >/dev/null 2>&1 || true; docker run --detach --name qdrant --restart unless-stopped --env RUST_LOG=trace --publish 6333:6333 --volume /var/lib/qdrant:/qdrant/storage "$qdrantImage"; for i in $(seq 1 30); do if curl --fail --silent http://localhost:6333/readyz >/dev/null; then echo __QDRANT_READY_SENTINEL__; exit 0; fi; sleep 2; done; docker logs qdrant; exit 1'.Replace('__QDRANT_READY_SENTINEL__', $qdrantReadySentinel)
$qdrantRunOutput = Invoke-Az -Arguments @(
    'vm', 'run-command', 'invoke', '--name', $qdrantName, '--resource-group', $ResourceGroup,
    '--command-id', 'RunShellScript', '--scripts', $qdrantBootstrap,
    '--parameters', "qdrantImage=$QdrantImage",
    '--output', 'json', '--only-show-errors'
)
if ($qdrantRunOutput -notmatch [regex]::Escape($qdrantReadySentinel)) {
    throw "Qdrant bootstrap on '$qdrantName' did not report readiness (sentinel '$qdrantReadySentinel' missing). See the run-command output above."
}
$qdrantUrl = "http://${qdrantPublicIp}:6333"

$environmentExists = Test-AzItem -Arguments @('containerapp', 'env', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$environmentName'] | length(@)"
if (-not $environmentExists) {
    Write-Host "Creating Container Apps environment $environmentName..."
    [void](Invoke-Az -Arguments @(
        'containerapp', 'env', 'create', '--name', $environmentName,
        '--resource-group', $ResourceGroup, '--location', $Location,
        '--enable-workload-profiles', 'true', '--logs-destination', 'log-analytics',
        '--logs-workspace-id', $workspaceCustomerId, '--logs-workspace-key', $workspaceKey,
        '--output', 'none', '--only-show-errors'
    ))
}

if ($EnableGpu) {
    $environmentInfo = Invoke-Az -Arguments @(
        'containerapp', 'env', 'show', '--name', $environmentName, '--resource-group', $ResourceGroup,
        '--query', '{location:location,workloadProfiles:properties.workloadProfiles}', '--output', 'json', '--only-show-errors'
    ) | ConvertFrom-Json
    $locationProperty = $environmentInfo.PSObject.Properties['location']
    $environmentLocation = if ($locationProperty -and $null -ne $locationProperty.Value) { [string]$locationProperty.Value } else { '' }
    if (($environmentLocation -replace '\s', '').ToLowerInvariant() -ne ($Location -replace '\s', '').ToLowerInvariant()) {
        throw "Container Apps environment '$environmentName' is in '$environmentLocation', not '$Location'. Use a matching location or a different NamePrefix."
    }
    $profilesProperty = $environmentInfo.PSObject.Properties['workloadProfiles']
    if (-not $profilesProperty -or $null -eq $profilesProperty.Value -or @($profilesProperty.Value).Count -eq 0) {
        throw "Container Apps environment '$environmentName' has no workload profiles and is incompatible with GPU profiles. It was not recreated; use a new NamePrefix or resource group."
    }
    $gpuProfiles = @($environmentInfo.workloadProfiles | Where-Object { $_.PSObject.Properties['name'] -and $_.name -eq $gpuWorkloadProfileName })
    if ($gpuProfiles.Count -gt 1) {
        throw "Container Apps environment '$environmentName' has $($gpuProfiles.Count) '$gpuWorkloadProfileName' workload profiles. Remove the duplicates manually; the script does not delete profiles."
    }
    if ($gpuProfiles.Count -eq 1) {
        $typeProperty = $gpuProfiles[0].PSObject.Properties['workloadProfileType']
        $existingGpuProfileType = if ($typeProperty -and $null -ne $typeProperty.Value) { [string]$typeProperty.Value } else { '' }
        if ($existingGpuProfileType -ne $gpuWorkloadProfileType) {
            throw "Existing '$gpuWorkloadProfileName' workload profile type '$existingGpuProfileType' does not match '$gpuWorkloadProfileType'. Workload profile types cannot be changed in place; the script does not delete or replace profiles."
        }
    }
}

$existingCpuProfileType = Invoke-Az -Arguments @(
    'containerapp', 'env', 'show', '--name', $environmentName, '--resource-group', $ResourceGroup,
    '--query', "properties.workloadProfiles[?name=='cpu'].workloadProfileType | [0]", '--output', 'tsv', '--only-show-errors'
)
if (-not $existingCpuProfileType) {
    Write-Host "Adding $CpuWorkloadProfileType CPU workload profile (one always-on node)..."
    [void](Invoke-Az -Arguments @(
        'containerapp', 'env', 'workload-profile', 'add', '--name', $environmentName,
        '--resource-group', $ResourceGroup, '--workload-profile-name', 'cpu',
        '--workload-profile-type', $CpuWorkloadProfileType, '--min-nodes', '1', '--max-nodes', '1',
        '--output', 'none', '--only-show-errors'
    ))
}
else {
    if ($existingCpuProfileType -ne $CpuWorkloadProfileType) {
        throw "Existing 'cpu' workload profile type '$existingCpuProfileType' does not match '$CpuWorkloadProfileType'. Workload profile types cannot be changed in place."
    }
    [void](Invoke-Az -Arguments @(
        'containerapp', 'env', 'workload-profile', 'update', '--name', $environmentName,
        '--resource-group', $ResourceGroup, '--workload-profile-name', 'cpu',
        '--min-nodes', '1', '--max-nodes', '1', '--output', 'none', '--only-show-errors'
    ))
}

if ($EnableGpu) {
    Write-Warning "GPU quota and regional capacity for '$gpuWorkloadProfileType' are not checked automatically and this script does not request quota. Confirm quota at https://learn.microsoft.com/en-us/azure/container-apps/quotas#gpu-quotas; allocation can fail if capacity is unavailable. '$gpuWorkloadProfileType' is serverless Consumption GPU, not a dedicated node: with min replicas 1 the GPU replica is billed as active GPU time continuously, even when idle."
    if ($gpuProfiles.Count -eq 0) {
        Write-Host "Adding $gpuWorkloadProfileType GPU workload profile $gpuWorkloadProfileName..."
        [void](Invoke-Az -Arguments @(
            'containerapp', 'env', 'workload-profile', 'add', '--name', $environmentName,
            '--resource-group', $ResourceGroup, '--workload-profile-name', $gpuWorkloadProfileName,
            '--workload-profile-type', $gpuWorkloadProfileType,
            '--output', 'none', '--only-show-errors'
        ))
    }
}

foreach ($storage in $shares) {
    [void](Invoke-Az -Arguments @(
        'containerapp', 'env', 'storage', 'set', '--name', $environmentName,
        '--resource-group', $ResourceGroup, '--storage-name', $storage.Name,
        '--access-mode', 'ReadWrite', '--azure-file-account-name', $storageAccountName,
        '--azure-file-account-key', $storageKey, '--azure-file-share-name', $storage.Name,
        '--output', 'none', '--only-show-errors'
    ))
}

if ($EnableGpu) {
    $ollamaWorkloadProfile = $gpuWorkloadProfileName
    $ollamaCpu = 8
    $ollamaMemory = '56Gi'
    $ollamaCompute = "T4 GPU ($gpuWorkloadProfileName, 8 vCPU, 56Gi)"
}
else {
    $ollamaWorkloadProfile = 'cpu'
    $ollamaCpu = 4
    $ollamaMemory = '16Gi'
    $ollamaCompute = 'CPU (cpu, 4 vCPU, 16Gi)'
}
Write-Host "Selected Ollama compute: $ollamaCompute"
Ensure-ContainerApp -AppName $ollamaName -ContainerName 'ollama' -Image $OllamaImage `
    -Ingress external -TargetPort 11434 -Cpu $ollamaCpu -Memory $ollamaMemory -MinReplicas 1 -MaxReplicas 1 `
    -WorkloadProfile $ollamaWorkloadProfile -EnvironmentVariables @(
        'OLLAMA_KEEP_ALIVE=-1',
        'OLLAMA_MAX_LOADED_MODELS=2',
        'OLLAMA_NUM_PARALLEL=2',
        'OLLAMA_ORIGINS=*',
        'OLLAMA_DEBUG=1'
    )
Set-ContainerAppVolume -AppName $ollamaName -ContainerName 'ollama' -VolumeName 'ollama-volume' `
    -EnvironmentStorageName $ollamaStorageName -MountPath '/root/.ollama'
Set-ContainerAppWideOpen -AppName $ollamaName
$ollamaFqdn = Invoke-Az -Arguments @(
    'containerapp', 'show', '--name', $ollamaName, '--resource-group', $ResourceGroup,
    '--query', 'properties.configuration.ingress.fqdn', '--output', 'tsv', '--only-show-errors'
)
$ollamaUrl = "http://$ollamaFqdn"

$staleApiVariables = @(
    'Auth__Disabled',
    'Authentication__JwtBearer__Authority',
    'Authentication__JwtBearer__Audience',
    'Cors__Origins__0',
    'Errors__IncludeDiagnostics'
)
Ensure-ContainerApp -AppName $apiName -ContainerName 'api' -Image $placeholderImage `
    -Ingress external -TargetPort 8080 -Cpu 1 -Memory '2Gi' -MinReplicas 1 -MaxReplicas 1 `
    -WorkloadProfile 'Consumption' -PreserveExistingImage `
    -EnvironmentVariables @(
        'ASPNETCORE_ENVIRONMENT=Development',
        'ASPNETCORE_DETAILEDERRORS=true',
        'Logging__LogLevel__Default=Trace',
        'Logging__LogLevel__Microsoft=Trace',
        "Ollama__BaseUrl=$ollamaUrl",
        "Ollama__ChatModel=$ChatModel",
        "Ollama__EmbeddingModel=$EmbeddingModel",
        "Qdrant__Url=$qdrantUrl",
        "Qdrant__Collection=$QdrantCollection"
    ) `
    -RemoveEnvironmentVariables $staleApiVariables
Remove-ContainerAppAcrPullConfig -AppName $apiName
Set-ContainerAppWideOpen -AppName $apiName

$apiFqdn = Invoke-Az -Arguments @(
    'containerapp', 'show', '--name', $apiName, '--resource-group', $ResourceGroup,
    '--query', 'properties.configuration.ingress.fqdn', '--output', 'tsv', '--only-show-errors'
)
if ([string]::IsNullOrWhiteSpace($apiFqdn) -or $apiFqdn -match '\s') {
    throw "API ingress FQDN for '$apiName' is empty or malformed: '$apiFqdn'."
}

$webApiUrl = "https://${apiFqdn}/api/chat"
$webImageRef = "udir-chatbot-web:$([Guid]::NewGuid().ToString('N'))"
$webImage = "$acrLoginServer/$webImageRef"
Write-Host "Building web image $webImageRef in ACR (VITE_API_URL=$webApiUrl); waiting for the build without streaming logs (Windows console compatibility)..."
[void](Invoke-Az -Arguments @(
    'acr', 'build', '--registry', $acrName, '--resource-group', $ResourceGroup,
    '--image', $webImageRef, '--file', $webDockerfilePath,
    '--build-arg', "VITE_API_URL=$webApiUrl",
    '--no-logs', '--output', 'none', '--only-show-errors', $webContextPath
))

Ensure-ContainerApp -AppName $webName -ContainerName 'web' -Image $webImage `
    -Ingress external -TargetPort 80 -Cpu 0.25 -Memory '0.5Gi' -MinReplicas 1 -MaxReplicas 1 `
    -WorkloadProfile 'Consumption'
Remove-ContainerAppAcrPullConfig -AppName $webName
Set-ContainerAppWideOpen -AppName $webName
$webFqdn = Invoke-Az -Arguments @(
    'containerapp', 'show', '--name', $webName, '--resource-group', $ResourceGroup,
    '--query', 'properties.configuration.ingress.fqdn', '--output', 'tsv', '--only-show-errors'
)
if ([string]::IsNullOrWhiteSpace($webFqdn) -or $webFqdn -match '\s') {
    throw "Web ingress FQDN for '$webName' is empty or malformed: '$webFqdn'."
}
$webUrl = "https://$webFqdn"

$staleIngestionVariables = @('Ingestion__AllowedHost')
$ingestionConnectionString = if ($UseLocalSqlite) { 'Data Source=/tmp/udir-ingestion/ingestion.db' } else { 'Data Source=data/ingestion.db' }
if ($UseLocalSqlite) {
    Write-Warning 'Ingestion DB mode: LOCAL EPHEMERAL (container /tmp). Job history and unfinished jobs are lost on replica or container replacement. Uploads on the shared share persist, but the local DB does not discover existing files. Diagnostic only, not durable.'
}
else {
    Write-Host 'Ingestion DB mode: shared AzureFiles (data/ingestion.db).'
}
Ensure-ContainerApp -AppName $ingestionName -ContainerName 'ingestion' -Image $placeholderImage `
    -Ingress external -TargetPort 8080 -Cpu 1 -Memory '2Gi' -MinReplicas 1 -MaxReplicas 1 `
    -WorkloadProfile 'Consumption' -PreserveExistingImage `
    -EnvironmentVariables @(
        'ASPNETCORE_ENVIRONMENT=Development',
        'ASPNETCORE_DETAILEDERRORS=true',
        'Logging__LogLevel__Default=Trace',
        'Logging__LogLevel__Microsoft=Trace',
        "Ollama__BaseUrl=$ollamaUrl",
        "Ollama__ChatModel=$ChatModel",
        "Ollama__EmbeddingModel=$EmbeddingModel",
        "Qdrant__Url=$qdrantUrl",
        "Qdrant__Collection=$QdrantCollection",
        "ConnectionStrings__Ingestion=$ingestionConnectionString",
        'Ingestion__UploadPath=data/uploads',
        'Ingestion__PullMissing=false'
    ) `
    -RemoveEnvironmentVariables $staleIngestionVariables
Remove-ContainerAppAcrPullConfig -AppName $ingestionName
Set-ContainerAppVolume -AppName $ingestionName -ContainerName 'ingestion' -VolumeName 'ingestion-volume' `
    -EnvironmentStorageName $ingestionStorageName -MountPath '/app/data'
Set-ContainerAppWideOpen -AppName $ingestionName

$ingestionFqdn = Invoke-Az -Arguments @(
    'containerapp', 'show', '--name', $ingestionName, '--resource-group', $ResourceGroup,
    '--query', 'properties.configuration.ingress.fqdn', '--output', 'tsv', '--only-show-errors'
)

Write-Host ''
Write-Host '!!! DISPOSABLE DEMO - ANONYMOUS PUBLIC ACCESS - SECRETS EXPOSED BELOW !!!' -ForegroundColor Red
Write-Host 'Do not reuse this deployment for real data. Rotate every credential printed here after use.' -ForegroundColor Red
Write-Host ''
Write-Host 'Azure infrastructure is ready. The web image is deployed; API and ingestion images have not been deployed.' -ForegroundColor Green
Write-Host "Resource group:       $ResourceGroup"
Write-Host "Registry name:        $acrName"
Write-Host "Registry server:      $acrLoginServer"
Write-Host "Frontend URL:         $webUrl"
Write-Host "Static website URL:   $frontendUrl (optional manual publication of web/dist)"
Write-Host "Web image:            $webImage"
Write-Host "API URL:              http://$apiFqdn"
Write-Host "Ingestion URL:        http://$ingestionFqdn"
Write-Host "Ollama URL:           $ollamaUrl"
Write-Host "Qdrant public URL:    $qdrantUrl"
Write-Host "Storage account:      $storageAccountName"
Write-Host "Storage account key:  $storageKey"
Write-Host "Log Analytics key:    $workspaceKey"
Write-Host ''
Write-Host 'Next: follow infra/README.md to build and deploy the API and ingestion images and pull the Ollama models. The web container is already deployed.'
Write-Host 'Azure control-plane and build operations stay authenticated over HTTPS (az login, ACR Tasks). The web frontend uses HTTPS; HTTP remains permitted for public demo endpoints, and App and data endpoints above are anonymous over http:// (not guaranteed to work for every path).'
