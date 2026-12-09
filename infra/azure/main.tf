terraform {
  required_version = ">= 1.6.0"

  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = ">= 4.0.0, < 5.0.0"
    }
  }
}

provider "azurerm" {
  features {}
}

variable "resource_group_name" {
  description = "Existing resource group in which to deploy the Container Apps stack."
  type        = string
}

variable "location" {
  description = "Azure region for the resources."
  type        = string
  default     = "westeurope"
}

variable "name_prefix" {
  description = "Short lowercase prefix used for resource names."
  type        = string
  default     = "buddy-chat"
}

variable "chatbot_image" {
  description = "Prebuilt chatbot image URI."
  type        = string
}

variable "ollama_image" {
  description = "Prebuilt Ollama image URI, including the project entrypoint."
  type        = string
}

variable "ollama_model" {
  description = "Model pulled and served by Ollama."
  type        = string
  default     = "qwen2.5:3b"
}

variable "key_vault_id" {
  description = "Resource ID of an existing RBAC-enabled Key Vault."
  type        = string
}

variable "users_json_secret_uri" {
  description = "Versionless or versioned URI of the Key Vault secret containing users.json."
  type        = string
}

variable "container_registry" {
  description = "Optional existing Azure Container Registry for private images. Leave null for public images."
  type = object({
    resource_id = string
    server      = string
  })
  default = null
}

data "azurerm_resource_group" "target" {
  name = var.resource_group_name
}

data "azurerm_client_config" "current" {}

locals {
  storage_suffix       = substr(sha256("${data.azurerm_client_config.current.subscription_id}/${var.resource_group_name}/${var.name_prefix}"), 0, 8)
  storage_account_name = substr(replace(lower("${var.name_prefix}${local.storage_suffix}"), "-", ""), 0, 24)
  chatbot_app_name     = "${var.name_prefix}-chatbot"
  ollama_app_name      = "${var.name_prefix}-ollama"
}

resource "azurerm_log_analytics_workspace" "main" {
  name                = "${var.name_prefix}-logs"
  location            = var.location
  resource_group_name = data.azurerm_resource_group.target.name
  sku                 = "PerGB2018"
  retention_in_days   = 30
}

resource "azurerm_container_app_environment" "main" {
  name                       = "${var.name_prefix}-env"
  location                   = var.location
  resource_group_name        = data.azurerm_resource_group.target.name
  logs_destination           = "log-analytics"
  log_analytics_workspace_id = azurerm_log_analytics_workspace.main.id
}

resource "azurerm_storage_account" "ollama" {
  name                     = local.storage_account_name
  resource_group_name      = data.azurerm_resource_group.target.name
  location                 = var.location
  account_tier             = "Standard"
  account_replication_type = "LRS"

  allow_nested_items_to_be_public = false
  shared_access_key_enabled       = true
  https_traffic_only_enabled      = true
  min_tls_version                 = "TLS1_2"
}

resource "azurerm_storage_share" "ollama" {
  name               = "ollama-models"
  storage_account_id = azurerm_storage_account.ollama.id
  quota              = 100
}

resource "azurerm_container_app_environment_storage" "ollama" {
  name                         = "ollama-models"
  container_app_environment_id = azurerm_container_app_environment.main.id
  account_name                 = azurerm_storage_account.ollama.name
  share_name                   = azurerm_storage_share.ollama.name
  access_key                   = azurerm_storage_account.ollama.primary_access_key
  access_mode                  = "ReadWrite"
}

resource "azurerm_user_assigned_identity" "chatbot" {
  name                = "${var.name_prefix}-chatbot-id"
  location            = var.location
  resource_group_name = data.azurerm_resource_group.target.name
}

resource "azurerm_user_assigned_identity" "ollama" {
  name                = "${var.name_prefix}-ollama-id"
  location            = var.location
  resource_group_name = data.azurerm_resource_group.target.name
}

resource "azurerm_role_assignment" "chatbot_key_vault" {
  scope                = var.key_vault_id
  role_definition_name = "Key Vault Secrets User"
  principal_id         = azurerm_user_assigned_identity.chatbot.principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_role_assignment" "chatbot_acr_pull" {
  count = var.container_registry == null ? 0 : 1

  scope                = var.container_registry.resource_id
  role_definition_name = "AcrPull"
  principal_id         = azurerm_user_assigned_identity.chatbot.principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_role_assignment" "ollama_acr_pull" {
  count = var.container_registry == null ? 0 : 1

  scope                = var.container_registry.resource_id
  role_definition_name = "AcrPull"
  principal_id         = azurerm_user_assigned_identity.ollama.principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_container_app" "ollama" {
  name                         = local.ollama_app_name
  container_app_environment_id = azurerm_container_app_environment.main.id
  resource_group_name          = data.azurerm_resource_group.target.name
  revision_mode                = "Single"
  depends_on                   = [azurerm_role_assignment.ollama_acr_pull]

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.ollama.id]
  }

  dynamic "registry" {
    for_each = var.container_registry == null ? [] : [var.container_registry]

    content {
      server   = registry.value.server
      identity = azurerm_user_assigned_identity.ollama.id
    }
  }

  ingress {
    external_enabled = false
    target_port      = 11434
    transport        = "http"

    traffic_weight {
      percentage      = 100
      latest_revision = true
    }
  }

  template {
    min_replicas = 1
    max_replicas = 1

    volume {
      name         = "ollama-model-volume"
      storage_name = azurerm_container_app_environment_storage.ollama.name
      storage_type = "AzureFile"
    }

    container {
      name   = "ollama"
      image  = var.ollama_image
      cpu    = 4
      memory = "8Gi"

      env {
        name  = "OLLAMA_MODEL"
        value = var.ollama_model
      }

      volume_mounts {
        name = "ollama-model-volume"
        path = "/root/.ollama"
      }

      startup_probe {
        transport               = "HTTP"
        port                    = 11434
        path                    = "/api/tags"
        initial_delay           = 10
        interval_seconds        = 10
        failure_count_threshold = 30
        timeout                 = 5
      }
    }
  }
}

resource "azurerm_container_app" "chatbot" {
  name                         = local.chatbot_app_name
  container_app_environment_id = azurerm_container_app_environment.main.id
  resource_group_name          = data.azurerm_resource_group.target.name
  revision_mode                = "Single"

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.chatbot.id]
  }

  secret {
    name                = "users-json"
    identity            = azurerm_user_assigned_identity.chatbot.id
    key_vault_secret_id = var.users_json_secret_uri
  }

  dynamic "registry" {
    for_each = var.container_registry == null ? [] : [var.container_registry]

    content {
      server   = registry.value.server
      identity = azurerm_user_assigned_identity.chatbot.id
    }
  }

  ingress {
    external_enabled           = true
    allow_insecure_connections = false
    target_port                = 8080
    transport                  = "http"

    traffic_weight {
      percentage      = 100
      latest_revision = true
    }
  }

  template {
    min_replicas = 1
    max_replicas = 1

    volume {
      name         = "users-secrets"
      storage_type = "Secret"
    }

    container {
      name   = "chatbot"
      image  = var.chatbot_image
      cpu    = 0.5
      memory = "1Gi"

      env {
        name  = "Authentication__UsersFile"
        value = "/mnt/secrets/users-json"
      }

      env {
        name  = "Ollama__BaseUrl"
        value = "http://${local.ollama_app_name}"
      }

      env {
        name  = "Ollama__Model"
        value = var.ollama_model
      }

      volume_mounts {
        name = "users-secrets"
        path = "/mnt/secrets"
      }

      readiness_probe {
        transport        = "HTTP"
        port             = 8080
        path             = "/"
        interval_seconds = 10
        timeout          = 5
      }
    }
  }

  depends_on = [
    azurerm_role_assignment.chatbot_key_vault,
    azurerm_role_assignment.chatbot_acr_pull
  ]
}

output "chatbot_url" {
  description = "Public HTTPS URL for the chatbot."
  value       = "https://${azurerm_container_app.chatbot.ingress[0].fqdn}"
}

output "ollama_internal_fqdn" {
  description = "Internal Ollama address used by the chatbot."
  value       = azurerm_container_app.ollama.ingress[0].fqdn
}

output "chatbot_managed_identity_principal_id" {
  description = "Managed identity principal authorized to read the users.json Key Vault secret."
  value       = azurerm_user_assigned_identity.chatbot.principal_id
}
