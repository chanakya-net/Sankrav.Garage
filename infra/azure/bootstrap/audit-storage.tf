# Separate from the other storage, and out of the pipeline's reach, so a release cannot alter the record.
resource "azurerm_storage_account" "audit" {
  name                            = "stsankravgarageaudit"
  resource_group_name             = azurerm_resource_group.garage.name
  location                        = azurerm_resource_group.garage.location
  account_tier                    = "Standard"
  account_replication_type        = "LRS"
  min_tls_version                 = "TLS1_2"
  allow_nested_items_to_be_public = false

  # Azure does not document whether it can deliver vault logs to an account that refuses keys, and a failure would be silent.
  shared_access_key_enabled = true

  lifecycle {
    prevent_destroy = true
  }
}

resource "azurerm_storage_management_policy" "audit" {
  storage_account_id = azurerm_storage_account.audit.id

  rule {
    name    = "expire-vault-access-log"
    enabled = true

    filters {
      prefix_match = ["insights-logs-auditevent/"]
      blob_types   = ["appendBlob", "blockBlob"]
    }

    actions {
      base_blob {
        delete_after_days_since_creation_greater_than = 90
      }
    }
  }
}