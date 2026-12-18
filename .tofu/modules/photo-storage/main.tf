terraform {
  required_providers {
    azapi = { source = "Azure/azapi", version = "~> 2.13.0" }
  }
}
locals {
  photo_container_name = "garage-photos"
  photo_blob_uri       = "https://${azapi_resource.photo_storage.name}.blob.core.windows.net"
}

resource "azapi_resource" "photo_storage" {
  type      = "Microsoft.Storage/storageAccounts@2025-08-01"
  name      = var.account
  parent_id = var.group_id
  location  = var.location
  lifecycle { prevent_destroy = true }
  tags = { Environment = "dev", Purpose = "garage-photos" }

  body = {
    sku  = { name = "Standard_LRS" }
    kind = "StorageV2"
    properties = {
      supportsHttpsTrafficOnly = true
      allowBlobPublicAccess    = false
      allowSharedKeyAccess     = false
      minimumTlsVersion        = "TLS1_2"
    }
  }
}

resource "azapi_resource" "photo_container" {
  type      = "Microsoft.Storage/storageAccounts/blobServices/containers@2025-08-01"
  name      = local.photo_container_name
  parent_id = "${azapi_resource.photo_storage.id}/blobServices/default"

  body = {
    properties = {
      publicAccess = "None"
    }
  }
}


resource "azurerm_role_assignment" "blob" {
  for_each = {
    "Storage Blob Data Contributor" = azapi_resource.photo_container.id
    "Storage Blob Delegator"        = azapi_resource.photo_storage.id
  }
  role_definition_name = each.key
  scope                = each.value
  principal_id         = var.principal
  principal_type       = "ServicePrincipal"
}
output "uri" { value = local.photo_blob_uri }
