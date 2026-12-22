terraform {
  required_version = ">= 1.13.10"

  required_providers {
    azurerm = { source = "hashicorp/azurerm", version = "~> 4.81" }
  }
}

provider "azurerm" {
  features {}
  subscription_id                 = var.subscription_id
  resource_provider_registrations = "none"
  storage_use_azuread             = true
}

data "azurerm_client_config" "current" {}

resource "azurerm_resource_group" "common" {
  name     = "Sankrav-dev-Common"
  location = "centralindia"

  lifecycle {
    prevent_destroy = true
  }
}

resource "azurerm_storage_account" "state" {
  name                            = "stsankravdevcommon"
  resource_group_name             = azurerm_resource_group.common.name
  location                        = azurerm_resource_group.common.location
  account_tier                    = "Standard"
  account_replication_type        = "LRS"
  min_tls_version                 = "TLS1_2"
  shared_access_key_enabled       = false
  allow_nested_items_to_be_public = false

  blob_properties {
    versioning_enabled = true

    delete_retention_policy {
      days = 30
    }
  }

  lifecycle {
    prevent_destroy = true
  }
}

resource "azurerm_storage_container" "state" {
  name                  = "tfstate"
  storage_account_id    = azurerm_storage_account.state.id
  container_access_type = "private"
}

# The storage account refuses account keys, and the Owner role alone cannot read or write blobs.
resource "azurerm_role_assignment" "owner_state" {
  scope                = azurerm_storage_account.state.id
  role_definition_name = "Storage Blob Data Contributor"
  principal_id         = var.administrator.object_id
  principal_type       = "User"
}
