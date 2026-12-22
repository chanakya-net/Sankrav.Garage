resource "azurerm_container_app_job" "migrate" {
  count = local.images.migrate == null ? 0 : 1

  name                         = local.names.migrate
  container_app_environment_id = data.azurerm_container_app_environment.garage.id
  resource_group_name          = data.azurerm_resource_group.garage.name
  location                     = data.azurerm_resource_group.garage.location
  workload_profile_name        = "Consumption"
  replica_retry_limit          = 0
  replica_timeout_in_seconds   = 1800

  identity {
    type         = "UserAssigned"
    identity_ids = [data.azurerm_user_assigned_identity.app["migrator"].id]
  }

  manual_trigger_config {
    parallelism              = 1
    replica_completion_count = 1
  }

  template {
    container {
      name   = "migrate"
      image  = local.images.migrate
      cpu    = 0.5
      memory = "1Gi"
      # Migrates, then resets and checks what the API's login may do.
      command = ["/app/apply-dev-migration.sh"]

      dynamic "env" {
        for_each = local.migrate_settings

        content {
          name  = env.key
          value = env.value
        }
      }
    }
  }
}
