locals {
  common_server_id = join("/", [
    "/subscriptions/${var.subscription_id}/resourceGroups/Sankrav-dev-Common",
    "providers/Microsoft.DBforPostgreSQL/flexibleServers/psql-sankrav-common-dev",
  ])
}

# From the former release workflow for Container Apps. No workflow signs in with the GitHub identities any more, and releases on the
# cluster use no Azure identity.
resource "azurerm_role_definition" "deployer" {
  name        = "Sankrav Garage Dev Deployer"
  scope       = azurerm_resource_group.garage.id
  description = "Manage the Garage Dev apps, migration job, web certificates and alerts."

  permissions {
    actions = [
      "Microsoft.App/containerApps/*",
      "Microsoft.App/jobs/*",
      "Microsoft.App/managedEnvironments/join/action",
      "Microsoft.App/managedEnvironments/managedCertificates/*",
      "Microsoft.App/managedEnvironments/read",
      "Microsoft.App/managedEnvironments/storages/read",
      "Microsoft.Insights/actionGroups/*",
      "Microsoft.Insights/metricAlerts/*",
      "Microsoft.Resources/subscriptions/resourceGroups/read",
      "Microsoft.Resources/subscriptions/resourceGroups/resources/read",
    ]
  }

  assignable_scopes = [azurerm_resource_group.garage.id]
}

resource "azurerm_role_assignment" "deploy_apps" {
  scope              = azurerm_resource_group.garage.id
  role_definition_id = azurerm_role_definition.deployer.role_definition_resource_id
  principal_id       = azurerm_user_assigned_identity.github["deploy"].principal_id
  principal_type     = "ServicePrincipal"
}

# An app can only be saved by someone allowed to use the identities it runs with.
resource "azurerm_role_assignment" "deploy_app_identities" {
  for_each = azurerm_user_assigned_identity.app

  scope                = each.value.id
  role_definition_name = "Managed Identity Operator"
  principal_id         = azurerm_user_assigned_identity.github["deploy"].principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_role_assignment" "plan_reader" {
  scope                = azurerm_resource_group.garage.id
  role_definition_name = "Reader"
  principal_id         = azurerm_user_assigned_identity.github["plan"].principal_id
  principal_type       = "ServicePrincipal"
}

# A release first checks that the shared server is running.
resource "azurerm_role_assignment" "server_reader" {
  for_each = azurerm_user_assigned_identity.github

  scope                = local.common_server_id
  role_definition_name = "Reader"
  principal_id         = each.value.principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_role_assignment" "state" {
  for_each = {
    plan_reads_state    = { identity = "plan", container = "dev", role = "Storage Blob Data Reader" }
    plan_saves_plans    = { identity = "plan", container = "plans", role = "Storage Blob Data Contributor" }
    deploy_writes_state = { identity = "deploy", container = "dev", role = "Storage Blob Data Contributor" }
    deploy_reads_plans  = { identity = "deploy", container = "plans", role = "Storage Blob Data Reader" }
  }

  scope                = azurerm_storage_container.state[each.value.container].id
  role_definition_name = each.value.role
  principal_id         = azurerm_user_assigned_identity.github[each.value.identity].principal_id
  principal_type       = "ServicePrincipal"
}

# The storage account refuses account keys, and the Owner role alone cannot read or write blobs.
resource "azurerm_role_assignment" "owner_state" {
  scope                = azurerm_storage_account.state.id
  role_definition_name = "Storage Blob Data Contributor"
  principal_id         = var.owner_object_id
  principal_type       = "User"
}
