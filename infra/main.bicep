param location string = resourceGroup().location
param appName string

@description('Set to false to deploy Ollama on the CPU Consumption profile (4 vCPU / 16Gi) in regions without serverless GPU quota.')
param useGpu bool = true

@allowed([
  'Consumption-GPU-NC8as-T4'
  'Consumption-GPU-NC24-A100'
])
param gpuProfileType string = 'Consumption-GPU-NC8as-T4'

// Serverless GPU sizes per https://learn.microsoft.com/azure/container-apps/gpu-serverless-overview
var gpuResources = gpuProfileType == 'Consumption-GPU-NC24-A100' ? { cpu: 24, memory: '220Gi' } : { cpu: 8, memory: '56Gi' }
var ollamaResources = useGpu ? gpuResources : { cpu: 4, memory: '16Gi' }

resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {
  name: '${appName}-plan'
  location: location
  sku: { name: 'P1v3', tier: 'PremiumV3' }
  kind: 'linux'
  properties: { reserved: true }
}

resource api 'Microsoft.Web/sites@2023-12-01' = {
  name: '${appName}-api'
  location: location
  kind: 'app,linux,container'
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    siteConfig: { linuxFxVersion: 'DOCKER|${appName}-api:latest', alwaysOn: true }
  }
}

resource web 'Microsoft.Web/sites@2023-12-01' = {
  name: '${appName}-web'
  location: location
  kind: 'app,linux'
  properties: { serverFarmId: plan.id, httpsOnly: true }
}

resource vnet 'Microsoft.Network/virtualNetworks@2023-09-01' = {
  name: '${appName}-vnet'
  location: location
  properties: {
    addressSpace: { addressPrefixes: ['10.20.0.0/16'] }
    subnets: [
      { name: 'apps', properties: { addressPrefix: '10.20.1.0/24', delegations: [{ name: 'containerApps', properties: { serviceName: 'Microsoft.App/environments' } }] } }
      { name: 'private-endpoints', properties: { addressPrefix: '10.20.2.0/24', privateEndpointNetworkPolicies: 'Disabled' } }
    ]
  }
}

// Workload profiles are required for serverless GPU. The environment previously had no workloadProfiles;
// switching an existing consumption-only environment to workload profiles may require recreating it.
resource environment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: '${appName}-containers'
  location: location
  properties: {
    vnetConfiguration: { infrastructureSubnetId: vnet.properties.subnets[0].id }
    workloadProfiles: useGpu
      ? [
          { name: 'Consumption', workloadProfileType: 'Consumption' }
          { name: 'gpu', workloadProfileType: gpuProfileType }
        ]
      : [{ name: 'Consumption', workloadProfileType: 'Consumption' }]
  }
}

// Serverless GPU availability varies by region/quota; set useGpu to false to fall back to CPU.
resource ollama 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${appName}-ollama'
  location: location
  properties: {
    managedEnvironmentId: environment.id
    workloadProfileName: useGpu ? 'gpu' : 'Consumption'
    configuration: { ingress: { external: false, targetPort: 11434, transport: 'http' } }
    template: {
      containers: [
        {
          name: 'ollama'
          image: 'ollama/ollama:latest'
          resources: ollamaResources
          env: [
            { name: 'OLLAMA_KEEP_ALIVE', value: '-1' }
            { name: 'OLLAMA_MAX_LOADED_MODELS', value: '2' }
            { name: 'OLLAMA_NUM_PARALLEL', value: '2' }
          ]
        }
      ]
      scale: { minReplicas: useGpu ? 1 : 0 }
    }
  }
}

resource qdrant 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${appName}-qdrant'
  location: location
  properties: {
    managedEnvironmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: { ingress: { external: false, targetPort: 6333, transport: 'http' } }
    template: { containers: [{ name: 'qdrant', image: 'qdrant/qdrant:latest', resources: { cpu: 2, memory: '4Gi' }, volumeMounts: [{ volumeName: 'qdrant-data', mountPath: '/qdrant/storage' }] }], volumes: [{ name: 'qdrant-data', storageType: 'AzureFile', storageName: 'qdrant' }] }
  }
}

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: '${appName}-kv'
  location: location
  properties: { tenantId: subscription().tenantId, sku: { family: 'A', name: 'standard' }, accessPolicies: [], enableRbacAuthorization: true }
}

resource insights 'Microsoft.Insights/components@2020-02-02' = {
  name: '${appName}-insights'
  location: location
  kind: 'web'
  properties: { Application_Type: 'web' }
}
