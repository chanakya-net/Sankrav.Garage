locals {
  running_apps = merge(
    { for app in azapi_resource.api : "api" => app.id },
    { for app in azurerm_container_app.web : "web" => app.id },
  )
}

resource "azurerm_monitor_action_group" "operators" {
  name                = "ag-sankrav-garage-dev"
  resource_group_name = data.azurerm_resource_group.garage.name
  short_name          = "garage-dev"

  email_receiver {
    name                    = "operators"
    email_address           = var.alert_email
    use_common_alert_schema = true
  }
}

resource "azurerm_monitor_metric_alert" "restarts" {
  for_each = local.running_apps

  name                = "garage-dev-${each.key}-restarts"
  resource_group_name = data.azurerm_resource_group.garage.name
  scopes              = [each.value]
  description         = "The app restarted. Check its health, memory and startup dependencies."
  severity            = 2
  frequency           = "PT5M"
  window_size         = "PT15M"

  criteria {
    metric_namespace = "Microsoft.App/containerApps"
    metric_name      = "RestartCount"
    aggregation      = "Total"
    operator         = "GreaterThan"
    threshold        = 0
  }

  action {
    action_group_id = azurerm_monitor_action_group.operators.id
  }
}
