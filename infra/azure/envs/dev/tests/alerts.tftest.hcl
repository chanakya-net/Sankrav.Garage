# Runs offline: the mocked provider never contacts Azure.
mock_provider "azurerm" {}

variables {
  subscription_id = "00000000-0000-0000-0000-000000000000"
  alert_email     = "alerts@example.com"
}

run "the_action_group_emails_the_owner" {
  command = plan

  assert {
    condition = (
      azurerm_monitor_action_group.operators.name == "ag-sankrav-garage-dev"
      && one(azurerm_monitor_action_group.operators.email_receiver).email_address == var.alert_email
    )
    error_message = "The action group must keep its name and email the configured address."
  }
}

run "an_invalid_address_is_refused" {
  command = plan

  variables {
    alert_email = "nobody"
  }

  expect_failures = [var.alert_email]
}
