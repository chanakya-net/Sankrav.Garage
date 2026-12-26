# The copy of the login keys from before the move to the cluster. Nothing uses it now: the API keeps its keys on the product's own disk.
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
