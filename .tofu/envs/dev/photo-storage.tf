module "photo_storage" {
  source    = "../../modules/photo-storage"
  group_id  = data.azurerm_resource_group.main.id
  location  = data.azurerm_resource_group.main.location
  account   = var.photo_storage_account_name
  principal = module.workload_identities.app.principal_id
}
