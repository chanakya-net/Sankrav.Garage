# No alert uses it now: the platform in Sankrav.Identity watches the apps, and infra/azure/common watches the database.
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
