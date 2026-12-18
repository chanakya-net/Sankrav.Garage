output "plan_client_id" { value = azurerm_user_assigned_identity.plan.client_id }
output "infra_client_id" { value = azurerm_user_assigned_identity.infra_apply.client_id }
output "deploy_client_id" { value = azurerm_user_assigned_identity.deploy["dev"].client_id }
