resource "azurerm_storage_account" "photos" {
  name                            = "stsankravgaragephotos"
  resource_group_name             = azurerm_resource_group.garage.name
  location                        = azurerm_resource_group.garage.location
  account_tier                    = "Standard"
  account_replication_type        = "LRS"
  min_tls_version                 = "TLS1_2"
  shared_access_key_enabled       = false
  allow_nested_items_to_be_public = false

  # As long as the database backups, so a restored database still finds its photos.
  blob_properties {
    delete_retention_policy {
      days = 7
    }

    container_delete_retention_policy {
      days = 7
    }
  }

  lifecycle {
    prevent_destroy = true
  }
}

resource "azurerm_storage_container" "photos" {
  name                  = "garage-photos"
  storage_account_id    = azurerm_storage_account.photos.id
  container_access_type = "private"

  lifecycle {
    prevent_destroy = true
  }
}

resource "azurerm_role_assignment" "api_photos" {
  for_each = {
    "Storage Blob Data Contributor" = azurerm_storage_container.photos.id
    # Lets the API sign the short-lived links that phones and browsers open.
    "Storage Blob Delegator" = azurerm_storage_account.photos.id
  }

  scope                = each.value
  role_definition_name = each.key
  principal_id         = azurerm_user_assigned_identity.app["api"].principal_id
  principal_type       = "ServicePrincipal"
}
