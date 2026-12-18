resource "azurerm_user_assigned_identity" "garage" {
  for_each            = toset(["app", "migrator"])
  name                = "id-garage-${each.key}-dev"
  resource_group_name = var.resource_group_name
  location            = var.location
}
output "app" { value = azurerm_user_assigned_identity.garage["app"] }
output "migrator" { value = azurerm_user_assigned_identity.garage["migrator"] }
