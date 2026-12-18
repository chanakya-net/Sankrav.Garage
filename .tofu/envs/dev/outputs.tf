output "app_dev_oid" { value = module.workload_identities.app.principal_id }
output "mig_dev_oid" { value = module.workload_identities.migrator.principal_id }
output "postgres_host" { value = data.azurerm_postgresql_flexible_server.main.fqdn }
output "garage_hostname" { value = local.public_host }
output "photo_origin" { value = module.photo_storage.uri }
