data "azurerm_resource_group" "main" { name = var.resource_group_name }
data "azurerm_client_config" "current" {}
data "azurerm_postgresql_flexible_server" "main" {
  name                = var.postgres_server_name
  resource_group_name = var.resource_group_name
}
data "azurerm_container_app_environment" "main" {
  name                = var.container_app_env_name
  resource_group_name = var.resource_group_name
}
data "azurerm_user_assigned_identity" "deploy" {
  name                = "id-gha-garage-deploy-dev"
  resource_group_name = var.resource_group_name
}
data "azurerm_role_definition" "deployer" {
  name  = "Sankrav Garage Container App Deployer"
  scope = "/subscriptions/${var.subscription_id}"
}
resource "azurerm_postgresql_flexible_server_database" "garage" {
  name      = "sankrav_garage_dev"
  server_id = data.azurerm_postgresql_flexible_server.main.id
  charset   = "utf8"
  collation = "en_US.utf8"
  lifecycle { prevent_destroy = true }
}

module "workload_identities" {
  source              = "../../modules/workload-identities"
  resource_group_name = var.resource_group_name
  location            = data.azurerm_resource_group.main.location
}
module "key_vault" {
  source              = "../../modules/key-vault"
  resource_group_name = var.resource_group_name
  location            = data.azurerm_resource_group.main.location
  name                = var.key_vault_name
  tenant_id           = data.azurerm_client_config.current.tenant_id
  app_principal       = module.workload_identities.app.principal_id
  officers            = var.secret_officer_object_ids
}
locals {
  domain      = data.azurerm_container_app_environment.main.default_domain
  public_host = coalesce(var.garage_hostname, "sankrav-garage-dev-web.${local.domain}")
  app_keys = var.enable_app_secrets ? {
    jwt-signing-key                = "Jwt__SigningKey"
    documents-access-code-hmac-key = "Documents__AccessCodeHmacKey"
    rate-limiting-bucket-key       = "RateLimiting__BucketKey"
  } : {}
  garage_keys = merge(local.app_keys, local.push_keys)
}
module "environment_infrastructure" {
  source                    = "../../modules/environment-infrastructure"
  resource_group_name       = var.resource_group_name
  location                  = data.azurerm_container_app_environment.main.location
  environment_id            = data.azurerm_container_app_environment.main.id
  api_origin                = "https://sankrav-garage-dev-api.internal.${local.domain}"
  public_url                = "https://${local.public_host}"
  blob_uri                  = module.photo_storage.uri
  database_host             = data.azurerm_postgresql_flexible_server.main.fqdn
  database_name             = azurerm_postgresql_flexible_server_database.garage.name
  app_identity              = module.workload_identities.app
  migrator_identity         = module.workload_identities.migrator
  deploy_principal_id       = data.azurerm_user_assigned_identity.deploy.principal_id
  deploy_role_definition_id = data.azurerm_role_definition.deployer.id
  bootstrap_image           = var.bootstrap_image
  images                    = local.deployed_app_images
  secrets = merge(
    { for alias, setting in local.garage_keys : alias => { setting = setting, uri = "${module.key_vault.uri}secrets/${alias}" } },
    { for alias, setting in local.mail_keys : alias => { setting = setting, uri = "https://intellibill-ring1-dev-kv.vault.azure.net/secrets/${alias}" } }
  )
  firebase_project_id = var.enable_push_notifications ? var.firebase_project_id : ""
  depends_on          = [time_sleep.vault_access]
}

resource "time_sleep" "vault_access" {
  depends_on      = [module.key_vault, azurerm_role_assignment.smtp]
  create_duration = "60s"
  triggers        = { mail = join(",", keys(local.mail_keys)), app = module.workload_identities.app.principal_id }
  lifecycle {
    precondition {
      condition     = !var.enable_push_notifications || (var.enable_app_secrets && trimspace(var.firebase_project_id) != "")
      error_message = "Firebase requires app secrets and a project ID."
    }
  }
}
