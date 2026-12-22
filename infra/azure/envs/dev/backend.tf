terraform {
  required_version = ">= 1.13.10"

  required_providers {
    azapi   = { source = "Azure/azapi", version = "~> 2.13" }
    azurerm = { source = "hashicorp/azurerm", version = "~> 4.81" }
  }

  backend "azurerm" {
    container_name   = "tfstate-dev"
    key              = "dev.tfstate"
    use_azuread_auth = true
  }
}

provider "azapi" {
  subscription_id = var.subscription_id
}

provider "azurerm" {
  features {}
  subscription_id                 = var.subscription_id
  resource_provider_registrations = "none"
  storage_use_azuread             = true
}
