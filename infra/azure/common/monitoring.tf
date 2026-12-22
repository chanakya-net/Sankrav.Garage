locals {
  # A full disk makes the server read-only for every application on it.
  database_alerts = {
    storage     = { metric = "storage_percent", threshold = 80, description = "Less than 20% of the database disk is free." }
    cpu         = { metric = "cpu_percent", threshold = 85, description = "The database has been busy for 15 minutes." }
    connections = { metric = "active_connections", threshold = var.connection_alert_threshold, description = "Many connections are open. Check the limit of each application." }
  }
}

resource "azurerm_monitor_action_group" "operators" {
  name                = "ag-sankrav-common-dev"
  resource_group_name = azurerm_resource_group.common.name
  short_name          = "common-dev"

  email_receiver {
    name                    = "operators"
    email_address           = var.alert_email
    use_common_alert_schema = true
  }
}

resource "azurerm_monitor_metric_alert" "database" {
  for_each = local.database_alerts

  name                = "common-dev-database-${each.key}"
  resource_group_name = azurerm_resource_group.common.name
  scopes              = [azurerm_postgresql_flexible_server.main.id]
  description         = each.value.description
  severity            = 2
  frequency           = "PT5M"
  window_size         = "PT15M"

  criteria {
    metric_namespace = "Microsoft.DBforPostgreSQL/flexibleServers"
    metric_name      = each.value.metric
    aggregation      = "Average"
    operator         = "GreaterThan"
    threshold        = each.value.threshold
  }

  action {
    action_group_id = azurerm_monitor_action_group.operators.id
  }
}
