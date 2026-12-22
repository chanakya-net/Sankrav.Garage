output "postgres_fqdn" {
  description = "Server hostname."
  value       = azurerm_postgresql_flexible_server.main.fqdn
}
