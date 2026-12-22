terraform {
  required_version = ">= 1.13.10"

  required_providers {
    azapi   = { source = "Azure/azapi", version = "~> 2.13" }
    azurerm = { source = "hashicorp/azurerm", version = "~> 4.81" }
  }
}

provider "azapi" {
  subscription_id = var.subscription_id
}

provider "azurerm" {
  features {
    key_vault {
      purge_soft_delete_on_destroy    = false
      recover_soft_deleted_key_vaults = true
    }
  }
  subscription_id                 = var.subscription_id
  resource_provider_registrations = "none"
  storage_use_azuread             = true
}

data "azurerm_client_config" "current" {}

resource "azurerm_resource_group" "garage" {
  name     = "Sankrav-dev-Garage"
  location = "centralindia"

  lifecycle {
    prevent_destroy = true
  }
}

resource "azurerm_storage_account" "state" {
  name                            = "stsankravgaragedev"
  resource_group_name             = azurerm_resource_group.garage.name
  location                        = azurerm_resource_group.garage.location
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

# Separate containers keep the pipeline away from the state that defines its own permissions.
resource "azurerm_storage_container" "state" {
  for_each = {
    bootstrap = "tfstate"
    dev       = "tfstate-dev"
    plans     = "tfplans-dev"
  }

  name                  = each.value
  storage_account_id    = azurerm_storage_account.state.id
  container_access_type = "private"
}

# Saved plans describe every resource and are useless once applied.
resource "azurerm_storage_management_policy" "plans" {
  storage_account_id = azurerm_storage_account.state.id

  rule {
    name    = "expire-saved-plans"
    enabled = true

    filters {
      prefix_match = ["${azurerm_storage_container.state["plans"].name}/"]
      blob_types   = ["blockBlob"]
    }

    actions {
      base_blob {
        delete_after_days_since_creation_greater_than = 30
      }
      version {
        delete_after_days_since_creation = 30
      }
    }
  }
}
