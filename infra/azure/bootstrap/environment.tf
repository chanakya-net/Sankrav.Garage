resource "azurerm_container_app_environment" "garage" {
  # Without a logs destination Azure only streams console output live. It stores nothing.
  name                = "cae-sankrav-garage-dev"
  resource_group_name = azurerm_resource_group.garage.name
  location            = azurerm_resource_group.garage.location

  # Used only to mount the file share below.
  identity {
    type = "SystemAssigned"
  }

  workload_profile {
    name                  = "Consumption"
    workload_profile_type = "Consumption"
  }

  lifecycle {
    # A new environment has new addresses, which breaks the DNS records and the database firewall.
    prevent_destroy = true
  }
}

# The keys that protect sign-in cookies. Without a lasting copy, every restart would sign everyone out.
# azurerm cannot switch on the sign-in method that replaces account keys for file shares.
resource "azapi_resource" "key_storage" {
  type      = "Microsoft.Storage/storageAccounts@2025-08-01"
  name      = "stsankravgaragekeys"
  parent_id = azurerm_resource_group.garage.id
  location  = azurerm_resource_group.garage.location

  body = {
    sku  = { name = "Standard_LRS" }
    kind = "StorageV2"
    properties = {
      supportsHttpsTrafficOnly = true
      allowBlobPublicAccess    = false
      allowSharedKeyAccess     = false
      minimumTlsVersion        = "TLS1_2"
      azureFilesIdentityBasedAuthentication = {
        directoryServiceOptions = "None"
        smbOAuthSettings        = { isSmbOAuthEnabled = true }
      }
    }
  }

  lifecycle {
    prevent_destroy = true
  }
}

resource "azurerm_storage_share" "keys" {
  name               = "garage-keys"
  storage_account_id = azapi_resource.key_storage.id
  enabled_protocol   = "SMB"
  quota              = 1
}

resource "azurerm_role_assignment" "environment_keys" {
  scope                = azapi_resource.key_storage.id
  role_definition_name = "Storage File Data SMB MI Admin"
  principal_id         = azurerm_container_app_environment.garage.identity[0].principal_id
  principal_type       = "ServicePrincipal"
}

# A preview feature in Azure. Retail already uses it.
resource "azapi_resource" "keys_mount" {
  type                      = "Microsoft.App/managedEnvironments/storages@2026-03-02-preview"
  name                      = "garage-keys"
  parent_id                 = azurerm_container_app_environment.garage.id
  schema_validation_enabled = false # The provider does not know the identity setting yet.

  body = {
    properties = {
      azureFile = {
        accountName = azapi_resource.key_storage.name
        shareName   = azurerm_storage_share.keys.name
        accessMode  = "ReadWrite"
        identity    = "system"
      }
    }
  }

  depends_on = [azurerm_role_assignment.environment_keys]
}
