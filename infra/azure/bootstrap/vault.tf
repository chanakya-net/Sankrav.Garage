locals {
  # OpenTofu knows only these names. scripts/ops/vault_setup.py creates the values.
  api_secrets = [
    "jwt-signing-key",
    "documents-access-code-hmac-key",
    "rate-limiting-bucket-key",
    "dotplus-smtp-host",
    "dotplus-smtp-username",
    "dotplus-smtp-password",
    "dotplus-smtp-from-email",
    # Garage's certificate and private key for Identity's Publisher. Added when sign-in is connected.
    "garage-publisher-certificate",
    # From Sankrav Messages, which sends the WhatsApp messages. Added with "vault_setup.py messages".
    "garage-messaging-amqp-uri",
    "garage-messaging-encryption-key",
    "garage-messaging-status-token",
    "garage-messaging-contact-token",
  ]
}

resource "azurerm_key_vault" "garage" {
  name                          = "kv-sankrav-garage-dev"
  resource_group_name           = azurerm_resource_group.garage.name
  location                      = azurerm_resource_group.garage.location
  tenant_id                     = data.azurerm_client_config.current.tenant_id
  sku_name                      = "standard"
  rbac_authorization_enabled    = true
  soft_delete_retention_days    = 90
  purge_protection_enabled      = true
  public_network_access_enabled = true

  lifecycle {
    prevent_destroy = true
  }
}

# One role assignment per secret, so the API can read nothing else in the vault.
resource "azurerm_role_assignment" "api_secret" {
  for_each = toset(local.api_secrets)

  scope                = "${azurerm_key_vault.garage.id}/secrets/${each.value}"
  role_definition_name = "Key Vault Secrets User"
  principal_id         = azurerm_user_assigned_identity.app["api"].principal_id
  principal_type       = "ServicePrincipal"
}

# Shows who read each secret.
resource "azurerm_monitor_diagnostic_setting" "vault_audit" {
  name               = "garage-vault-audit"
  target_resource_id = azurerm_key_vault.garage.id
  storage_account_id = azurerm_storage_account.audit.id

  enabled_log {
    category = "AuditEvent"
  }
}
