resource "azurerm_key_vault" "garage" {
  name                       = var.name
  resource_group_name        = var.resource_group_name
  location                   = var.location
  tenant_id                  = var.tenant_id
  sku_name                   = "standard"
  rbac_authorization_enabled = true
  soft_delete_retention_days = 7
  purge_protection_enabled   = false
  lifecycle { prevent_destroy = true }
}
resource "azurerm_role_assignment" "app" {
  scope                = azurerm_key_vault.garage.id
  principal_id         = var.app_principal
  role_definition_name = "Key Vault Secrets User"
  principal_type       = "ServicePrincipal"
}
resource "azurerm_role_assignment" "officer" {
  for_each             = var.officers
  scope                = azurerm_key_vault.garage.id
  principal_id         = each.key
  role_definition_name = "Key Vault Secrets Officer"
}
output "uri" { value = azurerm_key_vault.garage.vault_uri }
