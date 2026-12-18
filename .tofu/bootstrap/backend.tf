terraform {
  backend "azurerm" {
    container_name   = "tfstate-garage-bootstrap"
    key              = "bootstrap.tfstate"
    use_azuread_auth = true
  }
}
