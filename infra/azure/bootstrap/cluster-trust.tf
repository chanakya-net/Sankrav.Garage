# Lets Garage's apps on the k3s cluster use their existing Azure identities. The owner applies this, because whoever may change
# these rules can act as any app. The release pipelines have no right to it.
locals {
  # Identity => service account, as NAMESPACE:NAME. The web app has no Azure identity.
  cluster_trust = {
    api      = { identity_id = azurerm_user_assigned_identity.app["api"].id, account = "garage:api" }
    migrator = { identity_id = azurerm_user_assigned_identity.app["migrator"].id, account = "garage-ops:migrate" }
    secrets  = { identity_id = azurerm_user_assigned_identity.cluster_secrets.id, account = "garage:secret-sync" }
  }
}

# External Secrets copies the API's named secrets into the cluster with this identity, and can read nothing else in the vault.
resource "azurerm_user_assigned_identity" "cluster_secrets" {
  name                = "id-garage-cluster-secrets-dev"
  resource_group_name = azurerm_resource_group.garage.name
  location            = azurerm_resource_group.garage.location
}

resource "azurerm_role_assignment" "cluster_secrets" {
  for_each = toset(local.api_secrets)

  scope                = "${azurerm_key_vault.garage.id}/secrets/${each.value}"
  role_definition_name = "Key Vault Secrets User"
  principal_id         = azurerm_user_assigned_identity.cluster_secrets.principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_federated_identity_credential" "cluster" {
  for_each = local.cluster_trust

  name                      = "k3s"
  user_assigned_identity_id = each.value.identity_id
  audience                  = ["api://AzureADTokenExchange"]
  issuer                    = "https://stsankravoidcdev.blob.core.windows.net/k3s"
  subject                   = "system:serviceaccount:${each.value.account}"
}
