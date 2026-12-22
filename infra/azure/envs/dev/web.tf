resource "azurerm_container_app" "web" {
  count = local.images.web == null ? 0 : 1

  name                         = local.names.web
  container_app_environment_id = data.azurerm_container_app_environment.garage.id
  resource_group_name          = data.azurerm_resource_group.garage.name
  revision_mode                = "Single"
  workload_profile_name        = "Consumption"

  ingress {
    external_enabled           = true
    allow_insecure_connections = false
    target_port                = 4000
    transport                  = "auto"

    traffic_weight {
      latest_revision = true
      percentage      = 100
    }
  }

  template {
    min_replicas = 1
    max_replicas = 1

    container {
      name   = "web"
      image  = local.images.web
      cpu    = 0.25
      memory = "0.5Gi"

      dynamic "env" {
        for_each = local.web_settings

        content {
          name  = env.key
          value = env.value
        }
      }

      startup_probe {
        transport               = "HTTP"
        path                    = "/healthz"
        port                    = 4000
        interval_seconds        = 10
        timeout                 = 5
        failure_count_threshold = 30
      }

      liveness_probe {
        transport               = "HTTP"
        path                    = "/healthz"
        port                    = 4000
        interval_seconds        = 10
        timeout                 = 5
        failure_count_threshold = 3
      }

      readiness_probe {
        transport               = "HTTP"
        path                    = "/healthz"
        port                    = 4000
        interval_seconds        = 10
        timeout                 = 5
        failure_count_threshold = 3
      }
    }
  }
}

resource "azurerm_container_app_custom_domain" "web" {
  for_each = local.images.web == null ? toset([]) : var.connected_addresses

  name             = var.host_names[each.value]
  container_app_id = azurerm_container_app.web[0].id

  lifecycle {
    # The certificate is attached by hand after Azure issues it. See the README.
    ignore_changes = [certificate_binding_type, container_app_environment_certificate_id]
  }
}

# Free, and renewed by Azure for as long as the CNAME record points at the web app.
resource "azurerm_container_app_environment_managed_certificate" "web" {
  for_each = azurerm_container_app_custom_domain.web

  name                         = "cert-garage-${each.key}-dev"
  container_app_environment_id = data.azurerm_container_app_environment.garage.id
  subject_name                 = each.value.name
  domain_control_validation    = "CNAME"
}
