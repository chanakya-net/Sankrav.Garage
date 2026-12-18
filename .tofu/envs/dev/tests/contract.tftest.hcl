mock_provider "azapi" {
  mock_data "azapi_resource_list" {
    defaults = { output = { apps = [] } }
  }
}
mock_provider "azurerm" {
  mock_resource "azurerm_key_vault" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/intellibill-close-ring1/providers/Microsoft.KeyVault/vaults/sankrav-garage-dev-kv", vault_uri = "https://sankrav-garage-dev-kv.vault.azure.net/" }
  }
  mock_resource "azurerm_user_assigned_identity" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/intellibill-close-ring1/providers/Microsoft.ManagedIdentity/userAssignedIdentities/test", principal_id = "00000000-0000-0000-0000-000000000003", client_id = "00000000-0000-0000-0000-000000000004" }
  }
  mock_resource "azurerm_container_app" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/intellibill-close-ring1/providers/Microsoft.App/containerApps/test" }
  }
  mock_resource "azurerm_container_app_job" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/intellibill-close-ring1/providers/Microsoft.App/jobs/test" }
  }
}
mock_provider "time" {}

variables {
  subscription_id            = "00000000-0000-0000-0000-000000000001"
  resource_group_name        = "intellibill-close-ring1"
  postgres_server_name       = "intellibill-close-ring1-pg-hyd"
  container_app_env_name     = "intelibill-dev-env"
  key_vault_name             = "sankrav-garage-dev-kv"
  photo_storage_account_name = "sankravgaragedevphotos"
  bootstrap_image            = "ghcr.io/chanakya-net/sankrav.garage/web@sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
}

override_data {
  target = data.azurerm_resource_group.main
  values = {
    id       = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/intellibill-close-ring1"
    location = "centralindia"
  }
}
override_data {
  target = data.azurerm_client_config.current
  values = { tenant_id = "00000000-0000-0000-0000-000000000002" }
}
override_data {
  target = data.azurerm_postgresql_flexible_server.main
  values = {
    id   = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/intellibill-close-ring1/providers/Microsoft.DBforPostgreSQL/flexibleServers/intellibill-close-ring1-pg-hyd"
    fqdn = "test.postgres.database.azure.com"
  }
}
override_data {
  target = data.azurerm_container_app_environment.main
  values = {
    id             = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/intellibill-close-ring1/providers/Microsoft.App/managedEnvironments/intelibill-dev-env"
    default_domain = "garage.example.test"
  }
}
override_data {
  target = data.azurerm_user_assigned_identity.deploy
  values = { principal_id = "00000000-0000-0000-0000-000000000003" }
}
override_data {
  target = data.azurerm_role_definition.deployer
  values = { id = "/subscriptions/00000000-0000-0000-0000-000000000001/providers/Microsoft.Authorization/roleDefinitions/00000000-0000-0000-0000-000000000004" }
}

run "initial_bootstrap" {
  command = plan
  variables { enable_app_secrets = false }
  assert {
    condition     = length(module.environment_infrastructure.secret_names) == 0 && length(azurerm_role_assignment.smtp) == 0 && module.environment_infrastructure.api_image == var.bootstrap_image
    error_message = "Placeholder deployment must not require secrets."
  }
}
run "preserve_only_ready_garage_images" {
  command = plan
  override_data {
    target = data.azapi_resource_list.dev_apps
    values = { output = { apps = [
      { name = "intelibill-dev-api", latest = "bad", ready = "old", containers = [] },
      { name = "sankrav-garage-dev-api", latest = "a", ready = "a", containers = [{ name = "api", image = "garage-api-live" }] },
      { name = "sankrav-garage-dev-web", latest = "b", ready = "b", containers = [{ name = "web", image = "garage-web-live" }] }
    ] } }
  }
  assert {
    condition     = module.environment_infrastructure.api_image == "garage-api-live" && module.environment_infrastructure.web_image == "garage-web-live" && length(local.deployed_app_images) == 2
    error_message = "Infrastructure must preserve existing Garage images only."
  }
  assert {
    condition     = length(module.environment_infrastructure.secret_names) == 7 && length(azurerm_role_assignment.smtp) == 4 && alltrue([for name, assignment in azurerm_role_assignment.smtp : endswith(assignment.scope, "/intellibill-ring1-dev-kv/secrets/${name}") && assignment.role_definition_name == "Key Vault Secrets User"])
    error_message = "SMTP access must be scoped to four secrets."
  }
  assert {
    condition     = module.environment_infrastructure.api_settings.Database__UseEntraAuth == "true" && module.environment_infrastructure.api_settings.Database__MaxPoolSize == "12" && module.environment_infrastructure.api_settings.Email__PublicAppBaseUrl == "https://sankrav-garage-dev-web.garage.example.test" && join(",", module.environment_infrastructure.deploy_targets) == "api,migrate,web"
    error_message = "Dev runtime or deployment boundary changed."
  }
}
run "unready_revision" {
  command = plan
  override_data {
    target = data.azapi_resource_list.dev_apps
    values = { output = { apps = [{ name = "sankrav-garage-dev-api", latest = "new", ready = "old", containers = [{ name = "api", image = "bad" }] }] } }
  }
  expect_failures = [data.azapi_resource_list.dev_apps]
}
run "firebase_requires_project" {
  command = plan
  variables { enable_push_notifications = true }
  expect_failures = [time_sleep.vault_access]
}

override_resource {
  target = module.photo_storage.azapi_resource.photo_storage
  values = { id = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/intellibill-close-ring1/providers/Microsoft.Storage/storageAccounts/sankravgaragedevphotos" }
}

override_resource {
  target = module.photo_storage.azapi_resource.photo_container
  values = { id = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/intellibill-close-ring1/providers/Microsoft.Storage/storageAccounts/sankravgaragedevphotos/blobServices/default/containers/garage-photos" }
}
