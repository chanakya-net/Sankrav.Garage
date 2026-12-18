locals {
  # Map application settings to secret names. Only names and versionless URIs enter state.
  smtp_references = [
    { setting = "Email__Host", secret = "dotplus-smtp-host" },
    { setting = "Email__Username", secret = "dotplus-smtp-username" },
    { setting = "Email__Password", secret = "dotplus-smtp-password" },
    { setting = "Email__FromAddress", secret = "dotplus-smtp-from-email" }
  ]
  mail_keys = { for item in local.smtp_references : item.secret => item.setting
    if var.enable_app_secrets && var.enable_mail_delivery
  }
}
resource "azurerm_role_assignment" "smtp" {
  for_each             = local.mail_keys
  scope                = "${data.azurerm_resource_group.main.id}/providers/Microsoft.KeyVault/vaults/intellibill-ring1-dev-kv/secrets/${each.key}"
  role_definition_name = "Key Vault Secrets User"
  principal_id         = module.workload_identities.app.principal_id
  principal_type       = "ServicePrincipal"
}
