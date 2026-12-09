targetScope = 'resourceGroup'

@description('Azure region for the deployment.')
param location string = 'westeurope'

@description('Short lowercase prefix used for resource names.')
@minLength(3)
@maxLength(16)
param namePrefix string = 'buddy-chat'

@description('Prebuilt chatbot image URI.')
param chatbotImage string

@description('Prebuilt Ollama image URI, including the project entrypoint.')
param ollamaImage string

@description('Ollama model used by both containers.')
param ollamaModel string = 'qwen2.5:3b'

@description('Resource ID of an existing RBAC-enabled Key Vault.')
param keyVaultResourceId string

@description('Versionless or versioned URI of the Key Vault secret containing users.json.')
param usersJsonSecretUri string

@description('Optional existing Azure Container Registry. Leave both properties empty for public images.')
param containerRegistry object = {
  resourceId: ''
  server: ''
}

var chatbotAppName = '${namePrefix}-chatbot'
var ollamaAppName = '${namePrefix}-ollama'
var environmentName = '${namePrefix}-env'
var hasContainerRegistry = !empty(containerRegistry.resourceId) && !empty(containerRegistry.server)
var acrIdParts = split(
  empty(containerRegistry.resourceId)
    ? '/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/unused/providers/Microsoft.ContainerRegistry/registries/unused'
    : containerRegistry.resourceId,
  '/'
)
var acrSubscriptionId = empty(containerRegistry.resourceId) ? subscription().subscriptionId : acrIdParts[2]
var acrResourceGroupName = empty(containerRegistry.resourceId) ? resourceGroup().name : acrIdParts[4]
var acrName = empty(containerRegistry.resourceId) ? 'unused' : last(acrIdParts)
var storageAccountName = 'bc${uniqueString(subscription().id, resourceGroup().id)}'
var keyVaultIdParts = split(keyVaultResourceId, '/')
var acrPullRoleId = subscriptionResourceId(
  'Microsoft.Authorization/roleDefinitions',
  'acdd72a7-3385-48ef-bd42-f606fba81ae7'
)
var keyVaultSecretsUserRoleId = subscriptionResourceId(
  'Microsoft.Authorization/roleDefinitions',
  '4633458b-17de-408a-b874-0445c86b69e6'
)

resource logWorkspace 'Microsoft.OperationalInsights/workspaces@2022-10-01' = {
  name: '${namePrefix}-logs'
  location: location
  properties: {
    retentionInDays: 30
    sku: {
      name: 'PerGB2018'
    }
  }
}

resource storageAccount 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: storageAccountName
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  properties: {
    allowBlobPublicAccess: false
    allowSharedKeyAccess: true
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
  }
}

resource fileService 'Microsoft.Storage/storageAccounts/fileServices@2023-05-01' existing = {
  parent: storageAccount
  name: 'default'
}

resource ollamaShare 'Microsoft.Storage/storageAccounts/fileServices/shares@2023-05-01' = {
  parent: fileService
  name: 'ollama-models'
  properties: {
    shareQuota: 100
  }
}

resource managedEnvironment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: environmentName
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logWorkspace.properties.customerId
        sharedKey: logWorkspace.listKeys().primarySharedKey
      }
    }
  }
}

resource ollamaFileStorage 'Microsoft.App/managedEnvironments/storages@2024-03-01' = {
  parent: managedEnvironment
  name: 'ollama-models'
  properties: {
    azureFile: {
      accountName: storageAccount.name
      accountKey: storageAccount.listKeys().keys[0].value
      shareName: ollamaShare.name
      accessMode: 'ReadWrite'
    }
  }
}

resource chatbotIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${namePrefix}-chatbot-id'
  location: location
}

resource ollamaIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${namePrefix}-ollama-id'
  location: location
}

module chatbotKeyVaultRole 'key-vault-secrets-role-assignment.bicep' = {
  name: 'chatbot-key-vault-role'
  scope: resourceGroup(keyVaultIdParts[2], keyVaultIdParts[4])
  params: {
    keyVaultName: last(keyVaultIdParts)
    principalId: chatbotIdentity.properties.principalId
    roleAssignmentName: guid(keyVaultResourceId, chatbotIdentity.id, keyVaultSecretsUserRoleId)
  }
}

module chatbotAcrRole 'acr-pull-role-assignment.bicep' = if (hasContainerRegistry) {
  name: 'chatbot-acr-role'
  scope: resourceGroup(acrSubscriptionId, acrResourceGroupName)
  params: {
    registryName: acrName
    principalId: chatbotIdentity.properties.principalId
    roleAssignmentName: guid(containerRegistry.resourceId, chatbotIdentity.id, acrPullRoleId)
  }
}

module ollamaAcrRole 'acr-pull-role-assignment.bicep' = if (hasContainerRegistry) {
  name: 'ollama-acr-role'
  scope: resourceGroup(acrSubscriptionId, acrResourceGroupName)
  params: {
    registryName: acrName
    principalId: ollamaIdentity.properties.principalId
    roleAssignmentName: guid(containerRegistry.resourceId, ollamaIdentity.id, acrPullRoleId)
  }
}

resource ollamaApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: ollamaAppName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${ollamaIdentity.id}': {}
    }
  }
  properties: {
    managedEnvironmentId: managedEnvironment.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: false
        targetPort: 11434
        transport: 'http'
        allowInsecure: false
      }
      registries: hasContainerRegistry ? [
        {
          server: containerRegistry.server
          identity: ollamaIdentity.id
        }
      ] : []
    }
    template: {
      containers: [
        {
          name: 'ollama'
          image: ollamaImage
          env: [
            {
              name: 'OLLAMA_MODEL'
              value: ollamaModel
            }
          ]
          resources: {
            cpu: 4
            memory: '8Gi'
          }
          volumeMounts: [
            {
              volumeName: 'ollama-model-volume'
              mountPath: '/root/.ollama'
            }
          ]
          probes: [
            {
              type: 'Startup'
              httpGet: {
                path: '/api/tags'
                port: 11434
                scheme: 'HTTP'
              }
              initialDelaySeconds: 10
              periodSeconds: 10
              failureThreshold: 30
              timeoutSeconds: 5
            }
          ]
        }
      ]
      scale: {
        minReplicas: 1
        maxReplicas: 1
      }
      volumes: [
        {
          name: 'ollama-model-volume'
          storageType: 'AzureFile'
          storageName: ollamaFileStorage.name
        }
      ]
    }
  }
  dependsOn: hasContainerRegistry ? [
    ollamaAcrRole
  ] : []
}

resource chatbotApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: chatbotAppName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${chatbotIdentity.id}': {}
    }
  }
  properties: {
    managedEnvironmentId: managedEnvironment.id
    configuration: {
      activeRevisionsMode: 'Single'
      secrets: [
        {
          name: 'users-json'
          keyVaultUrl: usersJsonSecretUri
          identity: chatbotIdentity.id
        }
      ]
      ingress: {
        external: true
        targetPort: 8080
        transport: 'http'
        allowInsecure: false
      }
      registries: hasContainerRegistry ? [
        {
          server: containerRegistry.server
          identity: chatbotIdentity.id
        }
      ] : []
    }
    template: {
      containers: [
        {
          name: 'chatbot'
          image: chatbotImage
          env: [
            {
              name: 'Authentication__UsersFile'
              value: '/mnt/secrets/users-json'
            }
            {
              name: 'Ollama__BaseUrl'
              value: 'http://${ollamaAppName}'
            }
            {
              name: 'Ollama__Model'
              value: ollamaModel
            }
          ]
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          volumeMounts: [
            {
              volumeName: 'users-secrets'
              mountPath: '/mnt/secrets'
            }
          ]
          probes: [
            {
              type: 'Readiness'
              httpGet: {
                path: '/'
                port: 8080
                scheme: 'HTTP'
              }
              periodSeconds: 10
              failureThreshold: 3
              timeoutSeconds: 5
            }
          ]
        }
      ]
      scale: {
        minReplicas: 1
        maxReplicas: 1
      }
      volumes: [
        {
          name: 'users-secrets'
          storageType: 'Secret'
        }
      ]
    }
  }
  dependsOn: hasContainerRegistry ? [
    chatbotKeyVaultRole
    chatbotAcrRole
  ] : [
    chatbotKeyVaultRole
  ]
}

output chatbotUrl string = 'https://${chatbotApp.properties.configuration.ingress.fqdn}'
output ollamaInternalAddress string = 'http://${ollamaAppName}'
output storageAccountName string = storageAccount.name
output chatbotManagedIdentityPrincipalId string = chatbotIdentity.properties.principalId
