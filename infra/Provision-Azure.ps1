#requires -Version 7.3

[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $SubscriptionId,

    [Parameter(Mandatory)]
    [ValidatePattern('^(?!.*--)[a-z][a-z0-9-]{1,18}[a-z0-9]$')]
    [string] $NamePrefix,

    [Parameter(Mandatory)]
    [string] $ResourceGroup,

    [string] $Location = 'norwayeast',

    [string] $CpuWorkloadProfileType = 'D8',

    [string] $ChatModel = 'llama3.1:8b',

    [string] $EmbeddingModel = 'bge-m3',

    [string] $QdrantCollection = 'udir-praver',

    [string] $AllowedIngestionHost = 'udir.no',

    [string] $OllamaImage = 'ollama/ollama:latest',

    [string] $QdrantImage = 'qdrant/qdrant:latest',

    [string] $QdrantVmSize = 'Standard_D4s_v5',

    [string] $IngestionOperatorObjectId
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

function Invoke-Az {
    param([Parameter(Mandatory)][string[]] $Arguments)

    $displayArguments = [Collections.Generic.List[string]]::new()
    $redactNext = $false
    foreach ($argument in $Arguments) {
        if ($redactNext) {
            $displayArguments.Add('<redacted>')
            $redactNext = $false
            continue
        }
        $displayArguments.Add($argument)
        $redactNext = $argument -match '(?i)(key|password|secret)$'
    }
    $displayCommand = "az $($displayArguments -join ' ')"
    Write-Verbose $displayCommand
    $output = & az @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Azure CLI failed with exit code $LASTEXITCODE while running: $displayCommand"
    }

    return ($output -join "`n").Trim()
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

function Invoke-GraphPatch {
    param(
        [Parameter(Mandatory)][string] $ObjectId,
        [Parameter(Mandatory)][hashtable] $Body
    )

    $tempFile = Join-Path ([IO.Path]::GetTempPath()) "udir-graph-$([Guid]::NewGuid()).json"
    try {
        $Body | ConvertTo-Json -Depth 20 | Set-Content -Path $tempFile -Encoding utf8
        [void](Invoke-Az -Arguments @(
            'rest', '--method', 'PATCH',
            '--uri', "https://graph.microsoft.com/v1.0/applications/$ObjectId",
            '--headers', 'Content-Type=application/json',
            '--body', "@$tempFile",
            '--output', 'none', '--only-show-errors'
        ))
    }
    finally {
        Remove-Item -Path $tempFile -Force -ErrorAction SilentlyContinue
    }
}

function Get-OrCreateEntraApplication {
    param(
        [Parameter(Mandatory)][string] $DisplayName,
        [Parameter(Mandatory)][string] $ResourceGroupTag
    )

    $taggedAppId = Invoke-Az -Arguments @(
        'group', 'show', '--name', $ResourceGroup,
        '--query', "tags.$ResourceGroupTag", '--output', 'tsv', '--only-show-errors'
    )

    if ($taggedAppId) {
        $taggedMatches = @((Invoke-Az -Arguments @(
            'ad', 'app', 'list', '--app-id', $taggedAppId, '--output', 'json', '--only-show-errors'
        ) | ConvertFrom-Json))
        if ($taggedMatches.Count -eq 1) {
            return $taggedMatches[0]
        }
    }

    $matches = @((Invoke-Az -Arguments @(
        'ad', 'app', 'list', '--display-name', $DisplayName, '--output', 'json', '--only-show-errors'
    ) | ConvertFrom-Json) | Where-Object { $_.displayName -eq $DisplayName })

    if ($matches.Count -gt 0) {
        throw "An untracked Entra application is named '$DisplayName'. Tag the resource group with $ResourceGroupTag=<appId>, rename it, or remove it before rerunning."
    }

    Write-Host "Creating Entra application $DisplayName..."
    $application = Invoke-Az -Arguments @(
        'ad', 'app', 'create', '--display-name', $DisplayName,
        '--sign-in-audience', 'AzureADMyOrg', '--output', 'json', '--only-show-errors'
    ) | ConvertFrom-Json

    [void](Invoke-Az -Arguments @(
        'group', 'update', '--name', $ResourceGroup,
        '--set', "tags.$ResourceGroupTag=$($application.appId)", '--output', 'none', '--only-show-errors'
    ))
    return $application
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
        [switch] $SystemIdentity,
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
            '--transport', 'http', '--cpu', $Cpu.ToString([Globalization.CultureInfo]::InvariantCulture),
            '--memory', $Memory, '--min-replicas', $MinReplicas.ToString(),
            '--max-replicas', $MaxReplicas.ToString(), '--workload-profile-name', $WorkloadProfile,
            '--revisions-mode', 'single', '--output', 'none', '--only-show-errors'
        )
        if ($EnvironmentVariables.Count -gt 0) {
            $arguments += '--env-vars'
            $arguments += $EnvironmentVariables
        }
        if ($SystemIdentity) {
            $arguments += '--system-assigned'
        }
        [void](Invoke-Az -Arguments $arguments)
        return
    }

    $arguments = @(
        'containerapp', 'update', '--name', $AppName, '--resource-group', $ResourceGroup,
        '--container-name', $ContainerName, '--workload-profile-name', $WorkloadProfile,
        '--cpu', $Cpu.ToString([Globalization.CultureInfo]::InvariantCulture), '--memory', $Memory,
        '--min-replicas', $MinReplicas.ToString(), '--max-replicas', $MaxReplicas.ToString(),
        '--output', 'none', '--only-show-errors'
    )
    if (-not $PreserveExistingImage) {
        $arguments += @('--image', $Image)
    }
    if ($EnvironmentVariables.Count -gt 0) {
        $arguments += '--set-env-vars'
        $arguments += $EnvironmentVariables
    }
    [void](Invoke-Az -Arguments $arguments)

    [void](Invoke-Az -Arguments @(
        'containerapp', 'ingress', 'update', '--name', $AppName, '--resource-group', $ResourceGroup,
        '--type', $Ingress, '--target-port', $TargetPort.ToString(), '--transport', 'http',
        '--output', 'none', '--only-show-errors'
    ))

    if ($SystemIdentity) {
        [void](Invoke-Az -Arguments @(
            'containerapp', 'identity', 'assign', '--name', $AppName, '--resource-group', $ResourceGroup,
            '--system-assigned', '--output', 'none', '--only-show-errors'
        ))
    }
}

function Ensure-AcrPull {
    param([Parameter(Mandatory)][string] $AppName)

    $principalId = Invoke-Az -Arguments @(
        'containerapp', 'identity', 'show', '--name', $AppName, '--resource-group', $ResourceGroup,
        '--query', 'principalId', '--output', 'tsv', '--only-show-errors'
    )
    $assignmentCount = Invoke-Az -Arguments @(
        'role', 'assignment', 'list', '--assignee-object-id', $principalId, '--scope', $acrId,
        '--role', 'AcrPull', '--query', 'length(@)', '--output', 'tsv', '--only-show-errors'
    )
    if ([int]$assignmentCount -eq 0) {
        [void](Invoke-Az -Arguments @(
            'role', 'assignment', 'create', '--assignee-object-id', $principalId,
            '--assignee-principal-type', 'ServicePrincipal', '--role', 'AcrPull', '--scope', $acrId,
            '--output', 'none', '--only-show-errors'
        ))
    }

    [void](Invoke-Az -Arguments @(
        'containerapp', 'registry', 'set', '--name', $AppName, '--resource-group', $ResourceGroup,
        '--server', $acrLoginServer, '--identity', 'system', '--output', 'none', '--only-show-errors'
    ))
}

if (-not (Get-Command az -ErrorAction SilentlyContinue)) {
    throw 'Azure CLI is required. Install it from https://aka.ms/installazurecli and run az login.'
}

[void](Invoke-Az -Arguments @('account', 'show', '--output', 'none', '--only-show-errors'))

[void](Invoke-Az -Arguments @('account', 'set', '--subscription', $SubscriptionId, '--output', 'none', '--only-show-errors'))
$tenantId = Invoke-Az -Arguments @('account', 'show', '--query', 'tenantId', '--output', 'tsv', '--only-show-errors')
if (-not $IngestionOperatorObjectId) {
    $IngestionOperatorObjectId = Invoke-Az -Arguments @(
        'ad', 'signed-in-user', 'show', '--query', 'id', '--output', 'tsv', '--only-show-errors'
    )
}

Write-Host 'Installing or updating the Azure Container Apps CLI extension...'
[void](Invoke-Az -Arguments @('extension', 'add', '--name', 'containerapp', '--upgrade', '--output', 'none', '--only-show-errors'))

foreach ($provider in @('Microsoft.App', 'Microsoft.Compute', 'Microsoft.ContainerRegistry', 'Microsoft.Network', 'Microsoft.OperationalInsights', 'Microsoft.Storage')) {
    Wait-ProviderRegistration -Namespace $provider
}

$supportedProfiles = @((Invoke-Az -Arguments @(
    'containerapp', 'env', 'workload-profile', 'list-supported', '--location', $Location,
    '--output', 'json', '--only-show-errors'
) | ConvertFrom-Json) | ForEach-Object { $_.name })
if ($CpuWorkloadProfileType -notin $supportedProfiles) {
    throw "Workload profile '$CpuWorkloadProfileType' is not offered in '$Location'. Supported profiles: $($supportedProfiles -join ', ')."
}

$suffix = Get-StableSuffix -Value "$SubscriptionId/$NamePrefix"
$compactPrefix = $NamePrefix.Replace('-', '')
$environmentName = "$NamePrefix-env"
$workspaceName = "$NamePrefix-logs"
$acrName = "$compactPrefix${suffix}acr"
$storageAccountName = "$compactPrefix${suffix}st"
$apiName = "$NamePrefix-api"
$ingestionName = "$NamePrefix-ingestion"
$ollamaName = "$NamePrefix-ollama"
$qdrantName = "$NamePrefix-qdrant"
$vnetName = "$NamePrefix-vnet"
$qdrantNsgName = "$NamePrefix-qdrant-nsg"
$natGatewayName = "$NamePrefix-nat"
$natPublicIpName = "$NamePrefix-nat-pip"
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
        '--location', $Location, '--sku', 'Basic', '--admin-enabled', 'false',
        '--role-assignment-mode', 'rbac',
        '--output', 'none', '--only-show-errors'
    ))
}
$acrId = Invoke-Az -Arguments @(
    'acr', 'show', '--name', $acrName, '--resource-group', $ResourceGroup,
    '--query', 'id', '--output', 'tsv', '--only-show-errors'
)
$acrLoginServer = Invoke-Az -Arguments @(
    'acr', 'show', '--name', $acrName, '--resource-group', $ResourceGroup,
    '--query', 'loginServer', '--output', 'tsv', '--only-show-errors'
)
$acrRoleMode = Invoke-Az -Arguments @(
    'acr', 'show', '--name', $acrName, '--resource-group', $ResourceGroup,
    '--query', 'roleAssignmentMode', '--output', 'tsv', '--only-show-errors'
)
if ($acrRoleMode -and $acrRoleMode -ne 'rbac') {
    throw "Existing registry '$acrName' uses '$acrRoleMode' authorization. This script requires RBAC mode for the AcrPull role."
}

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
        '--kind', 'StorageV2', '--sku', 'Standard_LRS', '--https-only', 'true',
        '--min-tls-version', 'TLS1_2', '--allow-blob-public-access', 'false',
        '--output', 'none', '--only-show-errors'
    ))
}
$storageKey = Invoke-Az -Arguments @(
    'storage', 'account', 'keys', 'list', '--account-name', $storageAccountName,
    '--resource-group', $ResourceGroup, '--query', '[0].value', '--output', 'tsv', '--only-show-errors'
)
[void](Invoke-Az -Arguments @(
    'storage', 'blob', 'service-properties', 'update', '--account-name', $storageAccountName,
    '--account-key', $storageKey, '--static-website', '--index-document', 'index.html',
    '--404-document', 'index.html', '--output', 'none', '--only-show-errors'
))
$frontendUrl = (Invoke-Az -Arguments @(
    'storage', 'account', 'show', '--name', $storageAccountName, '--resource-group', $ResourceGroup,
    '--query', 'primaryEndpoints.web', '--output', 'tsv', '--only-show-errors'
)).TrimEnd('/')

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
$containerAppsSubnetExists = Test-AzItem -Arguments @(
    'network', 'vnet', 'subnet', 'list', '--vnet-name', $vnetName, '--resource-group', $ResourceGroup
) -Query "[?name=='container-apps'] | length(@)"
if (-not $containerAppsSubnetExists) {
    [void](Invoke-Az -Arguments @(
        'network', 'vnet', 'subnet', 'create', '--name', 'container-apps',
        '--vnet-name', $vnetName, '--resource-group', $ResourceGroup,
        '--address-prefixes', '10.20.0.0/23', '--delegations', 'Microsoft.App/environments',
        '--output', 'none', '--only-show-errors'
    ))
}
else {
    [void](Invoke-Az -Arguments @(
        'network', 'vnet', 'subnet', 'update', '--name', 'container-apps',
        '--vnet-name', $vnetName, '--resource-group', $ResourceGroup,
        '--delegations', 'Microsoft.App/environments', '--output', 'none', '--only-show-errors'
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
$containerAppsSubnetId = Invoke-Az -Arguments @(
    'network', 'vnet', 'subnet', 'show', '--name', 'container-apps',
    '--vnet-name', $vnetName, '--resource-group', $ResourceGroup,
    '--query', 'id', '--output', 'tsv', '--only-show-errors'
)

$natPublicIpExists = Test-AzItem -Arguments @('network', 'public-ip', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$natPublicIpName'] | length(@)"
if (-not $natPublicIpExists) {
    [void](Invoke-Az -Arguments @(
        'network', 'public-ip', 'create', '--name', $natPublicIpName, '--resource-group', $ResourceGroup,
        '--location', $Location, '--sku', 'Standard', '--allocation-method', 'Static',
        '--output', 'none', '--only-show-errors'
    ))
}
$natGatewayExists = Test-AzItem -Arguments @('network', 'nat', 'gateway', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$natGatewayName'] | length(@)"
if (-not $natGatewayExists) {
    [void](Invoke-Az -Arguments @(
        'network', 'nat', 'gateway', 'create', '--name', $natGatewayName,
        '--resource-group', $ResourceGroup, '--location', $Location,
        '--public-ip-addresses', $natPublicIpName, '--idle-timeout', '10',
        '--output', 'none', '--only-show-errors'
    ))
}
[void](Invoke-Az -Arguments @(
    'network', 'vnet', 'subnet', 'update', '--name', 'qdrant', '--vnet-name', $vnetName,
    '--resource-group', $ResourceGroup, '--nat-gateway', $natGatewayName,
    '--output', 'none', '--only-show-errors'
))

$nsgExists = Test-AzItem -Arguments @('network', 'nsg', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$qdrantNsgName'] | length(@)"
if (-not $nsgExists) {
    [void](Invoke-Az -Arguments @(
        'network', 'nsg', 'create', '--name', $qdrantNsgName, '--resource-group', $ResourceGroup,
        '--location', $Location, '--output', 'none', '--only-show-errors'
    ))
}
$qdrantRuleExists = Test-AzItem -Arguments @(
    'network', 'nsg', 'rule', 'list', '--nsg-name', $qdrantNsgName, '--resource-group', $ResourceGroup
) -Query "[?name=='AllowQdrantFromVnet'] | length(@)"
if (-not $qdrantRuleExists) {
    [void](Invoke-Az -Arguments @(
        'network', 'nsg', 'rule', 'create', '--name', 'AllowQdrantFromVnet',
        '--nsg-name', $qdrantNsgName, '--resource-group', $ResourceGroup,
        '--priority', '100', '--access', 'Allow', '--protocol', 'Tcp', '--direction', 'Inbound',
        '--source-address-prefixes', 'VirtualNetwork', '--source-port-ranges', '*',
        '--destination-address-prefixes', '*', '--destination-port-ranges', '6333',
        '--output', 'none', '--only-show-errors'
    ))
}
$qdrantDenyRuleExists = Test-AzItem -Arguments @(
    'network', 'nsg', 'rule', 'list', '--nsg-name', $qdrantNsgName, '--resource-group', $ResourceGroup
) -Query "[?name=='DenyOtherVnetInbound'] | length(@)"
if (-not $qdrantDenyRuleExists) {
    [void](Invoke-Az -Arguments @(
        'network', 'nsg', 'rule', 'create', '--name', 'DenyOtherVnetInbound',
        '--nsg-name', $qdrantNsgName, '--resource-group', $ResourceGroup,
        '--priority', '110', '--access', 'Deny', '--protocol', '*', '--direction', 'Inbound',
        '--source-address-prefixes', 'VirtualNetwork', '--source-port-ranges', '*',
        '--destination-address-prefixes', '*', '--destination-port-ranges', '*',
        '--output', 'none', '--only-show-errors'
    ))
}

if ($QdrantImage -notmatch '^[a-zA-Z0-9._/:@-]+$') {
    throw 'QdrantImage contains characters that cannot safely be placed in cloud-init.'
}
$qdrantVmExists = Test-AzItem -Arguments @('vm', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$qdrantName'] | length(@)"
if (-not $qdrantVmExists) {
    Write-Host "Creating Qdrant VM $qdrantName with managed-disk storage..."
    $noPublicIpValue = if ($IsWindows) { '""' } else { '' }
    [void](Invoke-Az -Arguments @(
        'vm', 'create', '--name', $qdrantName, '--resource-group', $ResourceGroup,
        '--location', $Location, '--image', 'Ubuntu2204', '--size', $QdrantVmSize,
        '--vnet-name', $vnetName, '--subnet', 'qdrant', '--nsg', $qdrantNsgName,
        '--nsg-rule', 'NONE', '--public-ip-address', $noPublicIpValue, '--admin-username', 'azureuser',
        '--generate-ssh-keys', '--os-disk-size-gb', '128', '--storage-sku', 'Premium_LRS',
        '--output', 'none', '--only-show-errors'
    ))
}
Write-Host 'Installing or refreshing Qdrant on its private VM...'
$qdrantBootstrap = "set -eu; export DEBIAN_FRONTEND=noninteractive; if ! command -v docker >/dev/null 2>&1; then apt-get update; apt-get install -y docker.io; fi; systemctl enable --now docker; mkdir -p /var/lib/qdrant; docker pull '$QdrantImage'; docker rm -f qdrant >/dev/null 2>&1 || true; docker run --detach --name qdrant --restart unless-stopped --publish 6333:6333 --volume /var/lib/qdrant:/qdrant/storage '$QdrantImage'; for i in `$(seq 1 30); do curl --fail --silent http://localhost:6333/readyz >/dev/null && exit 0; sleep 2; done; docker logs qdrant; exit 1"
[void](Invoke-Az -Arguments @(
    'vm', 'run-command', 'invoke', '--name', $qdrantName, '--resource-group', $ResourceGroup,
    '--command-id', 'RunShellScript', '--scripts', $qdrantBootstrap,
    '--output', 'none', '--only-show-errors'
))
$qdrantPrivateIp = Invoke-Az -Arguments @(
    'vm', 'list-ip-addresses', '--name', $qdrantName, '--resource-group', $ResourceGroup,
    '--query', '[0].virtualMachine.network.privateIpAddresses[0]', '--output', 'tsv', '--only-show-errors'
)

$environmentExists = Test-AzItem -Arguments @('containerapp', 'env', 'list', '--resource-group', $ResourceGroup) `
    -Query "[?name=='$environmentName'] | length(@)"
if (-not $environmentExists) {
    Write-Host "Creating Container Apps environment $environmentName..."
    [void](Invoke-Az -Arguments @(
        'containerapp', 'env', 'create', '--name', $environmentName,
        '--resource-group', $ResourceGroup, '--location', $Location,
        '--infrastructure-subnet-resource-id', $containerAppsSubnetId,
        '--enable-workload-profiles', 'true', '--logs-destination', 'log-analytics',
        '--logs-workspace-id', $workspaceCustomerId, '--logs-workspace-key', $workspaceKey,
        '--output', 'none', '--only-show-errors'
    ))
}
else {
    $existingSubnetId = Invoke-Az -Arguments @(
        'containerapp', 'env', 'show', '--name', $environmentName, '--resource-group', $ResourceGroup,
        '--query', 'properties.vnetConfiguration.infrastructureSubnetId', '--output', 'tsv', '--only-show-errors'
    )
    if ($existingSubnetId -ne $containerAppsSubnetId) {
        throw "Existing Container Apps environment '$environmentName' is not attached to the expected subnet. It cannot reach the private Qdrant VM."
    }
}

$cpuProfiles = @((Invoke-Az -Arguments @(
    'containerapp', 'env', 'workload-profile', 'list', '--name', $environmentName,
    '--resource-group', $ResourceGroup, '--output', 'json', '--only-show-errors'
) | ConvertFrom-Json) | Where-Object { $_.name -eq 'cpu' })
if ($cpuProfiles.Count -eq 0) {
    Write-Host "Adding $CpuWorkloadProfileType CPU workload profile (one always-on node)..."
    [void](Invoke-Az -Arguments @(
        'containerapp', 'env', 'workload-profile', 'add', '--name', $environmentName,
        '--resource-group', $ResourceGroup, '--workload-profile-name', 'cpu',
        '--workload-profile-type', $CpuWorkloadProfileType, '--min-nodes', '1', '--max-nodes', '1',
        '--output', 'none', '--only-show-errors'
    ))
}
else {
    if ($cpuProfiles.Count -ne 1 -or $cpuProfiles[0].workloadProfileType -ne $CpuWorkloadProfileType) {
        throw "Existing 'cpu' workload profile type does not match '$CpuWorkloadProfileType'. Workload profile types cannot be changed in place."
    }
    [void](Invoke-Az -Arguments @(
        'containerapp', 'env', 'workload-profile', 'update', '--name', $environmentName,
        '--resource-group', $ResourceGroup, '--workload-profile-name', 'cpu',
        '--min-nodes', '1', '--max-nodes', '1', '--output', 'none', '--only-show-errors'
    ))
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

$apiApplication = Get-OrCreateEntraApplication -DisplayName "$NamePrefix API" -ResourceGroupTag 'UdirApiAppId'
$spaApplication = Get-OrCreateEntraApplication -DisplayName "$NamePrefix SPA" -ResourceGroupTag 'UdirSpaAppId'

$existingScopes = @((Invoke-Az -Arguments @(
    'ad', 'app', 'show', '--id', $apiApplication.appId,
    '--query', 'api.oauth2PermissionScopes', '--output', 'json', '--only-show-errors'
) | ConvertFrom-Json))
$scope = @($existingScopes | Where-Object { $_.value -eq 'access_as_user' })
if ($scope.Count -gt 1) {
    throw "The API Entra application has duplicate access_as_user scopes."
}
if ($scope.Count -eq 0) {
    $scope = @([pscustomobject]@{
        adminConsentDescription = 'Access the Udir chatbot API as the signed-in user.'
        adminConsentDisplayName = 'Access Udir chatbot'
        id = [Guid]::NewGuid().ToString()
        isEnabled = $true
        type = 'User'
        userConsentDescription = 'Access the Udir chatbot API on your behalf.'
        userConsentDisplayName = 'Access Udir chatbot'
        value = 'access_as_user'
    })
    $existingScopes += $scope[0]
}
else {
    $scope[0].isEnabled = $true
}
$scopeId = $scope[0].id.ToString()

Invoke-GraphPatch -ObjectId $apiApplication.id -Body @{
    identifierUris = @("api://$($apiApplication.appId)")
    api = @{
        requestedAccessTokenVersion = 2
        oauth2PermissionScopes = @($existingScopes)
        preAuthorizedApplications = @(
            @{
                appId = $spaApplication.appId
                delegatedPermissionIds = @($scopeId)
            }
        )
    }
}
Invoke-GraphPatch -ObjectId $spaApplication.id -Body @{
    spa = @{ redirectUris = @($frontendUrl) }
    requiredResourceAccess = @(
        @{
            resourceAppId = $apiApplication.appId
            resourceAccess = @(@{ id = $scopeId; type = 'Scope' })
        }
    )
}

$apiServicePrincipalExists = Invoke-Az -Arguments @(
    'ad', 'sp', 'list', '--filter', "appId eq '$($apiApplication.appId)'",
    '--query', 'length(@)', '--output', 'tsv', '--only-show-errors'
)
if ([int]$apiServicePrincipalExists -eq 0) {
    [void](Invoke-Az -Arguments @(
        'ad', 'sp', 'create', '--id', $apiApplication.appId, '--output', 'none', '--only-show-errors'
    ))
}
$spaServicePrincipalExists = Invoke-Az -Arguments @(
    'ad', 'sp', 'list', '--filter', "appId eq '$($spaApplication.appId)'",
    '--query', 'length(@)', '--output', 'tsv', '--only-show-errors'
)
if ([int]$spaServicePrincipalExists -eq 0) {
    [void](Invoke-Az -Arguments @(
        'ad', 'sp', 'create', '--id', $spaApplication.appId, '--output', 'none', '--only-show-errors'
    ))
}

$internalOllamaUrl = "http://$ollamaName"
$internalQdrantUrl = "http://${qdrantPrivateIp}:6333"
Ensure-ContainerApp -AppName $ollamaName -ContainerName 'ollama' -Image $OllamaImage `
    -Ingress internal -TargetPort 11434 -Cpu 4 -Memory '16Gi' -MinReplicas 1 -MaxReplicas 1 `
    -WorkloadProfile 'cpu' -EnvironmentVariables @(
        'OLLAMA_KEEP_ALIVE=-1',
        'OLLAMA_MAX_LOADED_MODELS=2',
        'OLLAMA_NUM_PARALLEL=2'
    )
Set-ContainerAppVolume -AppName $ollamaName -ContainerName 'ollama' -VolumeName 'ollama-volume' `
    -EnvironmentStorageName $ollamaStorageName -MountPath '/root/.ollama'

Ensure-ContainerApp -AppName $apiName -ContainerName 'api' -Image $placeholderImage `
    -Ingress external -TargetPort 8080 -Cpu 1 -Memory '2Gi' -MinReplicas 1 -MaxReplicas 1 `
    -WorkloadProfile 'Consumption' -SystemIdentity -PreserveExistingImage -EnvironmentVariables @(
        'ASPNETCORE_ENVIRONMENT=Production',
        'Auth__Disabled=false',
        "Authentication__JwtBearer__Authority=https://login.microsoftonline.com/$tenantId/v2.0",
        "Authentication__JwtBearer__Audience=$($apiApplication.appId)",
        "Cors__Origins__0=$frontendUrl",
        "Ollama__BaseUrl=$internalOllamaUrl",
        "Ollama__ChatModel=$ChatModel",
        "Ollama__EmbeddingModel=$EmbeddingModel",
        "Qdrant__Url=$internalQdrantUrl",
        "Qdrant__Collection=$QdrantCollection",
        'Errors__IncludeDiagnostics=false'
    )

Ensure-ContainerApp -AppName $ingestionName -ContainerName 'ingestion' -Image $placeholderImage `
    -Ingress external -TargetPort 8080 -Cpu 1 -Memory '2Gi' -MinReplicas 1 -MaxReplicas 1 `
    -WorkloadProfile 'Consumption' -SystemIdentity -PreserveExistingImage -EnvironmentVariables @(
        'ASPNETCORE_ENVIRONMENT=Production',
        "Ollama__BaseUrl=$internalOllamaUrl",
        "Ollama__ChatModel=$ChatModel",
        "Ollama__EmbeddingModel=$EmbeddingModel",
        "Qdrant__Url=$internalQdrantUrl",
        "Qdrant__Collection=$QdrantCollection",
        'ConnectionStrings__Ingestion=Data Source=data/ingestion.db',
        'Ingestion__UploadPath=data/uploads',
        "Ingestion__AllowedHost=$AllowedIngestionHost",
        'Ingestion__PullMissing=false'
    )
Set-ContainerAppVolume -AppName $ingestionName -ContainerName 'ingestion' -VolumeName 'ingestion-volume' `
    -EnvironmentStorageName $ingestionStorageName -MountPath '/app/data'

Ensure-AcrPull -AppName $apiName
Ensure-AcrPull -AppName $ingestionName

$apiFqdn = Invoke-Az -Arguments @(
    'containerapp', 'show', '--name', $apiName, '--resource-group', $ResourceGroup,
    '--query', 'properties.configuration.ingress.fqdn', '--output', 'tsv', '--only-show-errors'
)
$ingestionFqdn = Invoke-Az -Arguments @(
    'containerapp', 'show', '--name', $ingestionName, '--resource-group', $ResourceGroup,
    '--query', 'properties.configuration.ingress.fqdn', '--output', 'tsv', '--only-show-errors'
)
$ingestionUrl = "https://$ingestionFqdn"
$ingestionApplication = Get-OrCreateEntraApplication -DisplayName "$NamePrefix Ingestion" -ResourceGroupTag 'UdirIngestionAppId'
Invoke-GraphPatch -ObjectId $ingestionApplication.id -Body @{
    web = @{
        redirectUris = @("$ingestionUrl/.auth/login/aad/callback")
        implicitGrantSettings = @{
            enableAccessTokenIssuance = $false
            enableIdTokenIssuance = $true
        }
    }
}
$ingestionServicePrincipalExists = Invoke-Az -Arguments @(
    'ad', 'sp', 'list', '--filter', "appId eq '$($ingestionApplication.appId)'",
    '--query', 'length(@)', '--output', 'tsv', '--only-show-errors'
)
if ([int]$ingestionServicePrincipalExists -eq 0) {
    [void](Invoke-Az -Arguments @(
        'ad', 'sp', 'create', '--id', $ingestionApplication.appId, '--output', 'none', '--only-show-errors'
    ))
}
$ingestionServicePrincipal = Invoke-Az -Arguments @(
    'ad', 'sp', 'list', '--filter', "appId eq '$($ingestionApplication.appId)'",
    '--query', '[0].id', '--output', 'tsv', '--only-show-errors'
)
[void](Invoke-Az -Arguments @(
    'ad', 'sp', 'update', '--id', $ingestionServicePrincipal,
    '--set', 'appRoleAssignmentRequired=true', '--output', 'none', '--only-show-errors'
))
$operatorAssignmentCount = Invoke-Az -Arguments @(
    'rest', '--method', 'GET',
    '--uri', "https://graph.microsoft.com/v1.0/servicePrincipals/$ingestionServicePrincipal/appRoleAssignedTo?`$filter=principalId%20eq%20$IngestionOperatorObjectId",
    '--query', 'value | length(@)', '--output', 'tsv', '--only-show-errors'
)
if ([int]$operatorAssignmentCount -eq 0) {
    $assignmentBody = @{
        principalId = $IngestionOperatorObjectId
        resourceId = $ingestionServicePrincipal
        appRoleId = '00000000-0000-0000-0000-000000000000'
    } | ConvertTo-Json -Compress
    [void](Invoke-Az -Arguments @(
        'rest', '--method', 'POST',
        '--uri', "https://graph.microsoft.com/v1.0/servicePrincipals/$ingestionServicePrincipal/appRoleAssignedTo",
        '--headers', 'Content-Type=application/json', '--body', $assignmentBody,
        '--output', 'none', '--only-show-errors'
    ))
}
[void](Invoke-Az -Arguments @(
    'containerapp', 'auth', 'microsoft', 'update', '--name', $ingestionName,
    '--resource-group', $ResourceGroup, '--client-id', $ingestionApplication.appId,
    '--issuer', "https://login.microsoftonline.com/$tenantId/v2.0",
    '--yes', '--output', 'none', '--only-show-errors'
))
[void](Invoke-Az -Arguments @(
    'containerapp', 'auth', 'update', '--name', $ingestionName, '--resource-group', $ResourceGroup,
    '--enabled', 'true', '--unauthenticated-client-action', 'RedirectToLoginPage',
    '--redirect-provider', 'AzureActiveDirectory', '--require-https', 'true',
    '--token-store', 'false', '--yes', '--output', 'none', '--only-show-errors'
))

Write-Host ''
Write-Host 'Azure infrastructure is ready. Application artifacts have not been deployed.' -ForegroundColor Green
Write-Host "Resource group:       $ResourceGroup"
Write-Host "Registry name:        $acrName"
Write-Host "Registry server:      $acrLoginServer"
Write-Host "Frontend URL:         $frontendUrl"
Write-Host "API shell URL:        https://$apiFqdn"
Write-Host "Ingestion shell URL:  $ingestionUrl"
Write-Host "Tenant ID:            $tenantId"
Write-Host "SPA client ID:        $($spaApplication.appId)"
Write-Host "API client ID:        $($apiApplication.appId)"
Write-Host "Ingestion client ID:  $($ingestionApplication.appId)"
Write-Host "Ingestion operator:   $IngestionOperatorObjectId"
Write-Host "API scope:            api://$($apiApplication.appId)/access_as_user"
Write-Host "Storage account:      $storageAccountName"
Write-Host ''
Write-Host 'Next: follow infra/README.md to build the two images, pull the Ollama models, and publish web/dist.'
Write-Host 'The public ingestion endpoint requires Entra sign-in and assignment to its Enterprise Application.'
