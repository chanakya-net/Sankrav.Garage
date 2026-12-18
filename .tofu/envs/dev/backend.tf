terraform {
  required_version = ">= 1.13.11"

  required_providers {
    azurerm = { source = "hashicorp/azurerm", version = "~> 4.0" }
    time    = { source = "hashicorp/time", version = "~> 0.11" }
    azapi   = { source = "Azure/azapi", version = "~> 2.13.0" }
  }

  backend "azurerm" {
    container_name   = "tfstate-garage-dev"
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
