resource "azurerm_container_app" "api" {
  name                         = "sankrav-garage-dev-api"
  container_app_environment_id = var.environment_id
  resource_group_name          = var.resource_group_name
  revision_mode                = "Single"
  workload_profile_name        = "Consumption"

  identity {
    type         = "UserAssigned"
    identity_ids = [var.app_identity.id]
  }

  dynamic "secret" {
    for_each = var.secrets
    content {
      name                = secret.key
      identity            = var.app_identity.id
      key_vault_secret_id = secret.value.uri
    }
  }

  ingress {
    external_enabled           = false
    allow_insecure_connections = false
    target_port                = 8080
    transport                  = "auto"

    traffic_weight {
      latest_revision = true
      percentage      = 100
    }
  }

  template {
    min_replicas = 1
    max_replicas = 1

    http_scale_rule {
      name                = "http-concurrency"
      concurrent_requests = "50"
    }

    container {
      name   = "api"
      image  = lookup(var.images, "sankrav-garage-dev-api", var.bootstrap_image)
      cpu    = 0.75
      memory = "1.5Gi"

      dynamic "env" {
        for_each = local.api_environment

        content {
          name  = env.key
          value = env.value
        }
      }

      dynamic "env" {
        for_each = var.secrets
        content {
          name        = env.value.setting
          secret_name = env.key
        }
      }

      startup_probe {
        transport               = "HTTP"
        path                    = "/health/live"
        port                    = 8080
        failure_count_threshold = 30
        interval_seconds        = 10
        timeout                 = 5
      }

      liveness_probe {
        transport               = "HTTP"
        path                    = "/health/live"
        port                    = 8080
        failure_count_threshold = 3
        interval_seconds        = 10
        timeout                 = 5
      }

      readiness_probe {
        transport               = "HTTP"
        path                    = "/health/ready"
        port                    = 8080
        failure_count_threshold = 3
        interval_seconds        = 10
        timeout                 = 5
      }
    }
  }

}
