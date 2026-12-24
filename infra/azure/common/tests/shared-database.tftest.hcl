# Runs offline: the mocked provider never contacts Azure.
mock_provider "azurerm" {
  mock_data "azurerm_client_config" {
    defaults = { tenant_id = "33333333-3333-3333-3333-333333333333" }
  }

  mock_resource "azurerm_storage_account" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.Storage/storageAccounts/state" }
  }

  mock_resource "azurerm_postgresql_flexible_server" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.DBforPostgreSQL/flexibleServers/test" }
  }

  mock_resource "azurerm_monitor_action_group" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.Insights/actionGroups/test" }
  }
}

variables {
  subscription_id = "00000000-0000-0000-0000-000000000000"
  alert_email     = "alerts@example.com"
  administrator   = { object_id = "55555555-5555-5555-5555-555555555555", principal_name = "administrator@example.com" }

  # A local terraform.tfvars would otherwise change what these tests see.
  databases                   = ["sankrav_garage"]
  application_outbound_ips    = {}
  allow_all_azure_to_database = false
}

run "server_has_no_passwords_and_nobody_can_connect_at_first" {
  command = plan

  assert {
    condition = (
      !azurerm_postgresql_flexible_server.main.authentication[0].password_auth_enabled
      && azurerm_postgresql_flexible_server_configuration.main["require_secure_transport"].value == "ON"
      && length(azurerm_postgresql_flexible_server_firewall_rule.application) == 0
      && length(azurerm_postgresql_flexible_server_firewall_rule.all_azure) == 0
    )
    error_message = "The new server must refuse passwords, unencrypted connections and every address."
  }

  assert {
    condition     = keys(azurerm_postgresql_flexible_server_database.application) == ["sankrav_garage"]
    error_message = "Garage needs its own database."
  }

  # Read from the file, because a local terraform.tfvars would hide the default.
  assert {
    condition     = jsondecode(regex("variable \"databases\" \\{[^}]*default\\s*=\\s*(\\[[^\\]]*\\])", file("${path.root}/variables.tf"))[0]) == ["sankrav_garage"]
    error_message = "By default the server must hold only Garage's database."
  }
}

run "each_product_gets_its_own_database" {
  command = plan

  variables {
    databases = ["sankrav_garage", "sankrav_retail"]
  }

  assert {
    condition = { for key, database in azurerm_postgresql_flexible_server_database.application : key => database.name } == {
      sankrav_garage = "sankrav_garage"
      sankrav_retail = "sankrav_retail"
    }
    error_message = "Adding a product must add its database and keep Garage's."
  }

  assert {
    condition     = length(azurerm_postgresql_flexible_server_firewall_rule.application) == 0
    error_message = "A new database must not let any address in."
  }
}

run "applications_may_share_an_address" {
  command = plan

  variables {
    databases                = ["sankrav_garage", "sankrav_retail"]
    application_outbound_ips = { garage = ["20.0.0.9", "4.0.0.1"], retail = ["20.0.0.9", "4.0.0.2"] }
  }

  assert {
    condition = { for rule in azurerm_postgresql_flexible_server_firewall_rule.application : rule.name => "${rule.start_ip_address}-${rule.end_ip_address}" } == {
      "allow-20-0-0-9" = "20.0.0.9-20.0.0.9"
      "allow-4-0-0-1"  = "4.0.0.1-4.0.0.1"
      "allow-4-0-0-2"  = "4.0.0.2-4.0.0.2"
    }
    error_message = "Each address needs exactly one rule for exactly that address."
  }
}

run "all_of_azure_gets_in_only_through_the_temporary_setting" {
  command = plan

  variables {
    allow_all_azure_to_database = true
  }

  assert {
    condition = [for rule in azurerm_postgresql_flexible_server_firewall_rule.all_azure : "${rule.name} ${rule.start_ip_address}-${rule.end_ip_address}"] == [
      "allow-all-azure 0.0.0.0-0.0.0.0"
    ]
    error_message = "The temporary setting must add exactly Azure's own rule, not a wider range."
  }
}

run "the_address_list_cannot_open_the_server_to_all_of_azure" {
  command = plan

  variables {
    application_outbound_ips = { garage = ["0.0.0.0"] }
  }

  expect_failures = [var.application_outbound_ips]
}

run "address_ranges_are_refused" {
  command = plan

  variables {
    application_outbound_ips = { garage = ["20.0.0.0/8"] }
  }

  expect_failures = [var.application_outbound_ips]
}

run "state_storage_uses_identities_only" {
  command = plan

  assert {
    condition     = !azurerm_storage_account.state.shared_access_key_enabled && !azurerm_storage_account.state.allow_nested_items_to_be_public
    error_message = "State storage must refuse account keys and public access."
  }
}
