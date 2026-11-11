param location string = resourceGroup().location
param appName string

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

resource environment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: '${appName}-containers'
  location: location
  properties: { vnetConfiguration: { infrastructureSubnetId: vnet.properties.subnets[0].id } }
}

// GPU-enabled Container Apps availability varies by region/quota; use a private GPU VM when unavailable.
resource ollama 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${appName}-ollama'
  location: location
  properties: {
    managedEnvironmentId: environment.id
    configuration: { ingress: { external: false, targetPort: 11434, transport: 'http' } }
    template: { containers: [{ name: 'ollama', image: 'ollama/ollama:latest', resources: { cpu: 4, memory: '16Gi' } }] }
  }
}

resource qdrant 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${appName}-qdrant'
  location: location
  properties: {
    managedEnvironmentId: environment.id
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
