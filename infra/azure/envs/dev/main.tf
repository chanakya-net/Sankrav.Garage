# The bootstrap root owns everything looked up here. A release can use it but not change it.
data "azurerm_resource_group" "garage" {
  name = "Sankrav-dev-Garage"
}

data "azurerm_container_app_environment" "garage" {
  name                = "cae-sankrav-garage-dev"
  resource_group_name = data.azurerm_resource_group.garage.name
}

data "azurerm_user_assigned_identity" "app" {
  for_each = toset(["api", "migrator"])

  name                = "id-garage-${each.key}-dev"
  resource_group_name = data.azurerm_resource_group.garage.name
}
