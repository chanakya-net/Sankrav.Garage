terraform {
  required_providers {
    azurerm = { source = "hashicorp/azurerm", version = "~> 4.0" }
  }
}

provider "azurerm" {
  features {}
  subscription_id                 = var.subscription_id
  resource_provider_registrations = "none"

  # The state account disables shared keys, so every data-plane call
  # (blob availability poll, container ops) must use Entra ID instead.
  storage_use_azuread = true
}


data "azurerm_resource_group" "shared" {
  name = var.resource_group_name
}
# Look up the ARM ID without asking for access keys or connection strings.
data "azurerm_resources" "tfstate" {
  type                = "Microsoft.Storage/storageAccounts"
  name                = var.state_storage_account_name
  resource_group_name = data.azurerm_resource_group.shared.name
}
resource "azurerm_storage_container" "state" {
  for_each              = toset(["bootstrap", "dev"])
  name                  = "tfstate-garage-${each.key}"
  storage_account_id    = one(data.azurerm_resources.tfstate.resources).id
  container_access_type = "private"
  lifecycle { prevent_destroy = true }
}
