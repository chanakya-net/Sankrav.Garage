locals {
  # Each GitHub identity is trusted for one subject only. Pull requests get no Azure access.
  github_subjects = {
    plan   = "ref:refs/heads/main"
    deploy = "environment:dev"
  }
}

# Azure manages the credentials of these identities. Nobody holds or renews a password.
# The web app has none, because it needs no Azure access.
resource "azurerm_user_assigned_identity" "app" {
  for_each = toset(["api", "migrator"])

  name                = "id-garage-${each.key}-dev"
  resource_group_name = azurerm_resource_group.garage.name
  location            = azurerm_resource_group.garage.location
}

resource "azurerm_user_assigned_identity" "github" {
  for_each = local.github_subjects

  name                = "id-garage-${each.key}-dev"
  resource_group_name = azurerm_resource_group.garage.name
  location            = azurerm_resource_group.garage.location
}

resource "azurerm_federated_identity_credential" "github" {
  for_each = local.github_subjects

  name                      = "github-${each.key}"
  user_assigned_identity_id = azurerm_user_assigned_identity.github[each.key].id
  audience                  = ["api://AzureADTokenExchange"]
  issuer                    = "https://token.actions.githubusercontent.com"
  subject                   = "${var.github_subject_prefix}:${each.value}"
}
