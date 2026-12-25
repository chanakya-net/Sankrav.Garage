output "github_client_ids" {
  description = "Client IDs to store as GitHub variables. They are identifiers, not credentials."
  value       = { for purpose, identity in azurerm_user_assigned_identity.github : purpose => identity.client_id }
}

output "database_logins" {
  description = "PostgreSQL roles and the Azure identity object ID to link to each."
  value = {
    garage_app      = azurerm_user_assigned_identity.app["api"].principal_id
    garage_migrator = azurerm_user_assigned_identity.app["migrator"].principal_id
  }
}

output "cluster_secrets_client_id" {
  description = "For vault.clientId in infra/azure/platform/cluster/products/garage.yaml of Sankrav.Identity."
  value       = azurerm_user_assigned_identity.cluster_secrets.client_id
}
