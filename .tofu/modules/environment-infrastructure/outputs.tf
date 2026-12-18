output "web_id" { value = azurerm_container_app.web.id }
output "api_image" { value = azurerm_container_app.api.template[0].container[0].image }
output "web_image" { value = azurerm_container_app.web.template[0].container[0].image }
output "deploy_targets" { value = keys(local.deploy_scopes) }
output "api_settings" { value = local.api_environment }
output "secret_names" { value = keys(var.secrets) }
