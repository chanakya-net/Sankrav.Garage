# Runs offline: the mocked providers never contact Azure.
mock_provider "azurerm" {
  mock_data "azurerm_client_config" {
    defaults = { tenant_id = "33333333-3333-3333-3333-333333333333" }
  }

  mock_resource "azurerm_resource_group" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test" }
  }

  mock_resource "azurerm_storage_account" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.Storage/storageAccounts/account" }
  }

  mock_resource "azurerm_storage_container" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.Storage/storageAccounts/account/blobServices/default/containers/c" }
  }

  mock_resource "azurerm_key_vault" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.KeyVault/vaults/kv-test" }
  }

  mock_resource "azurerm_user_assigned_identity" {
    defaults = {
      id           = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.ManagedIdentity/userAssignedIdentities/identity"
      principal_id = "11111111-1111-1111-1111-111111111111"
    }
  }

  mock_resource "azurerm_container_app_environment" {
    defaults = {
      id       = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.App/managedEnvironments/test"
      identity = { principal_id = "22222222-2222-2222-2222-222222222222" }
    }
  }

  mock_resource "azurerm_role_definition" {
    defaults = {
      role_definition_resource_id = "/subscriptions/00000000-0000-0000-0000-000000000000/providers/Microsoft.Authorization/roleDefinitions/22222222-2222-2222-2222-222222222222"
    }
  }
}

mock_provider "azapi" {
  mock_resource "azapi_resource" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.Storage/storageAccounts/keys" }
  }
}

variables {
  subscription_id = "00000000-0000-0000-0000-000000000000"
  owner_object_id = "55555555-5555-5555-5555-555555555555"
}

run "github_trust_is_limited_to_main_and_the_approved_environment" {
  command = plan

  assert {
    condition = { for name, trust in azurerm_federated_identity_credential.github : name => trust.subject } == {
      plan   = "${var.github_subject_prefix}:ref:refs/heads/main"
      deploy = "${var.github_subject_prefix}:environment:dev"
    }
    error_message = "Only main may plan and only the approved dev environment may deploy."
  }
}

run "a_release_cannot_reach_secrets_storage_or_permissions" {
  command = plan

  assert {
    condition = alltrue([
      for action in azurerm_role_definition.deployer.permissions[0].actions : anytrue([
        for allowed in ["Microsoft.App/", "Microsoft.Insights/", "Microsoft.Resources/subscriptions/resourceGroups/"] : startswith(action, allowed)
      ])
    ])
    error_message = "The deployer role must cover only apps, alerts and reading the resource group."
  }

  assert {
    condition = alltrue([
      for action in azurerm_role_definition.deployer.permissions[0].actions :
      !contains(["Microsoft.App/*", "Microsoft.App/managedEnvironments/*", "Microsoft.App/managedEnvironments/write", "Microsoft.Insights/*"], action)
    ])
    error_message = "A release must not change the environment, its file share or the vault's access log."
  }

  assert {
    condition     = toset([for grant in azurerm_role_assignment.deploy_app_identities : grant.role_definition_name]) == toset(["Managed Identity Operator"])
    error_message = "A release may use the app identities but not change them."
  }

  assert {
    condition     = toset([for grant in azurerm_role_assignment.server_reader : grant.role_definition_name]) == toset(["Reader"])
    error_message = "Garage's pipeline may only look at the shared database server."
  }

  assert {
    condition = (
      azurerm_role_assignment.state["plan_reads_state"].role_definition_name == "Storage Blob Data Reader"
      && azurerm_role_assignment.state["deploy_reads_plans"].role_definition_name == "Storage Blob Data Reader"
      && length(azurerm_role_assignment.state) == 4
    )
    error_message = "The pipeline must not touch the bootstrap state or change an approved plan."
  }
}

run "storage_refuses_keys_and_public_access" {
  command = plan

  assert {
    condition = alltrue([
      for account in [azurerm_storage_account.state, azurerm_storage_account.photos] :
      !account.shared_access_key_enabled && !account.allow_nested_items_to_be_public
    ])
    error_message = "State and photo storage must refuse account keys and public access."
  }

  assert {
    condition = (
      !azapi_resource.key_storage.body.properties.allowSharedKeyAccess
      && !azapi_resource.key_storage.body.properties.allowBlobPublicAccess
      && azurerm_storage_container.photos.container_access_type == "private"
    )
    error_message = "Photos and cookie keys must stay private."
  }
}

run "deleted_photos_stay_recoverable_for_a_week" {
  command = plan

  assert {
    condition = (
      azurerm_storage_account.photos.blob_properties[0].delete_retention_policy[0].days == 7
      && azurerm_storage_account.photos.blob_properties[0].container_delete_retention_policy[0].days == 7
    )
    error_message = "Deleted photos must be recoverable for as long as the database backups."
  }
}

run "vault_access_is_per_secret_and_on_record" {
  command = plan

  assert {
    condition = alltrue([
      for name, grant in azurerm_role_assignment.api_secret :
      endswith(grant.scope, "/secrets/${name}") && grant.role_definition_name == "Key Vault Secrets User"
    ])
    error_message = "The API may read only its named secrets."
  }

  assert {
    condition = (
      azurerm_key_vault.garage.purge_protection_enabled
      && one(azurerm_monitor_diagnostic_setting.vault_audit.enabled_log).category == "AuditEvent"
      && !azurerm_storage_account.audit.allow_nested_items_to_be_public
      && azurerm_storage_management_policy.audit.rule[0].actions[0].base_blob[0].delete_after_days_since_creation_greater_than == 90
    )
    error_message = "Reading a secret must leave a private record for 90 days."
  }
}

run "azure_stores_no_app_logs" {
  command = plan

  assert {
    condition     = !can(regex("(?m)^\\s*(logs_destination|log_analytics_workspace_id)\\s*=", file("${path.root}/environment.tf")))
    error_message = "Azure must not store app logs, because that is billed separately."
  }
}

run "the_cluster_uses_each_identity_only_from_its_own_account" {
  command = plan

  assert {
    condition = { for name, trust in azurerm_federated_identity_credential.cluster : name => trust.subject } == {
      api      = "system:serviceaccount:garage:api"
      migrator = "system:serviceaccount:garage-ops:migrate"
      secrets  = "system:serviceaccount:garage:secret-sync"
    }
    error_message = "Only the API, the migration and the secret copy may act as their Azure identities."
  }

  assert {
    condition = (
      toset([for grant in azurerm_role_assignment.cluster_secrets : grant.scope]) == toset([for grant in azurerm_role_assignment.api_secret : grant.scope])
      && alltrue([for grant in azurerm_role_assignment.cluster_secrets : grant.role_definition_name == "Key Vault Secrets User"])
    )
    error_message = "The cluster may read only the API's named secrets."
  }
}
