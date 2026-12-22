terraform {
  backend "azurerm" {
    container_name   = "tfstate"
    key              = "common.tfstate"
    use_azuread_auth = true
  }
}
