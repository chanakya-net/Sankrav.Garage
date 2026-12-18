locals {
  github_subject_prefix = "repo:chanakya-net@43135504/Sankrav.Garage@1499445644"
  # The GitHub environment subject gates both infrastructure and app deployment.
  environments = toset(["dev"])
  state_layers = local.environments

  oidc_issuer   = "https://token.actions.githubusercontent.com"
  oidc_audience = ["api://AzureADTokenExchange"]
}

# --- Plan: read-only, pull requests -----------------------------------------
# One identity for every PR plan. Fork pull requests must never reach it: a plan
# cannot mutate Azure, but it reads state, and state describes everything.
resource "azurerm_user_assigned_identity" "plan" {
  name                = "id-gha-garage-plan"
  resource_group_name = data.azurerm_resource_group.shared.name
  location            = data.azurerm_resource_group.shared.location
}

resource "azurerm_federated_identity_credential" "plan_immutable" {
  name      = "gha-immutable-plan"
  parent_id = azurerm_user_assigned_identity.plan.id
  audience  = local.oidc_audience
  issuer    = local.oidc_issuer
  subject   = "${local.github_subject_prefix}:pull_request"
}

resource "azurerm_federated_identity_credential" "plan_main_immutable" {
  name      = "gha-immutable-plan-main"
  parent_id = azurerm_user_assigned_identity.plan.id
  audience  = local.oidc_audience
  issuer    = local.oidc_issuer
  subject   = "${local.github_subject_prefix}:ref:refs/heads/main"
}

# The approval job can apply only through the Dev infrastructure environment.
resource "azurerm_user_assigned_identity" "infra_apply" {
  name                = "id-gha-garage-infra-apply"
  resource_group_name = data.azurerm_resource_group.shared.name
  location            = data.azurerm_resource_group.shared.location
}

resource "azurerm_federated_identity_credential" "infra_apply_immutable" {
  for_each  = local.environments
  name      = "gha-immutable-infra-apply-${each.key}"
  parent_id = azurerm_user_assigned_identity.infra_apply.id
  audience  = local.oidc_audience
  issuer    = local.oidc_issuer
  subject   = "${local.github_subject_prefix}:environment:${each.key}-infra"
}

# Application deployment uses resource-scoped grants assigned by the dev root.
resource "azurerm_user_assigned_identity" "deploy" {
  for_each            = local.environments
  name                = "id-gha-garage-deploy-${each.key}"
  resource_group_name = data.azurerm_resource_group.shared.name
  location            = data.azurerm_resource_group.shared.location
}

resource "azurerm_federated_identity_credential" "deploy_immutable" {
  for_each  = local.environments
  name      = "gha-immutable-deploy-${each.key}"
  parent_id = azurerm_user_assigned_identity.deploy[each.key].id
  audience  = local.oidc_audience
  issuer    = local.oidc_issuer
  subject   = "${local.github_subject_prefix}:environment:${each.key}"
}
