# Runs offline: the mocked providers never contact Azure.
mock_provider "azurerm" {
  mock_data "azurerm_resource_group" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test", location = "centralindia" }
  }

  mock_data "azurerm_container_app_environment" {
    defaults = {
      id             = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.App/managedEnvironments/test"
      default_domain = "example.centralindia.azurecontainerapps.io"
    }
  }

  mock_data "azurerm_user_assigned_identity" {
    defaults = {
      id        = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.ManagedIdentity/userAssignedIdentities/app"
      client_id = "44444444-4444-4444-4444-444444444444"
    }
  }

  mock_resource "azurerm_container_app" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.App/containerApps/web" }
  }

  mock_resource "azurerm_monitor_action_group" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.Insights/actionGroups/test" }
  }
}

mock_provider "azapi" {
  mock_resource "azapi_resource" {
    defaults = { id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/test/providers/Microsoft.App/containerApps/api" }
  }
}

override_data {
  target = data.azapi_resource_list.apps
  values = { output = { items = [] } }
}

override_data {
  target = data.azapi_resource_list.jobs
  values = { output = { items = [] } }
}

variables {
  subscription_id = "00000000-0000-0000-0000-000000000000"
  alert_email     = "alerts@example.com"
  initial_images = {
    api     = "ghcr.io/chanakya-net/sankrav.garage/api@sha256:${join("", [for _ in range(64) : "a"])}"
    web     = "ghcr.io/chanakya-net/sankrav.garage/web@sha256:${join("", [for _ in range(64) : "b"])}"
    migrate = "ghcr.io/chanakya-net/sankrav.garage/migrate@sha256:${join("", [for _ in range(64) : "c"])}"
  }
}

run "apps_are_absent_until_images_are_supplied" {
  command = plan

  variables {
    initial_images = {}
  }

  assert {
    condition     = length(azapi_resource.api) + length(azurerm_container_app.web) + length(azurerm_container_app_job.migrate) == 0
    error_message = "The environment must be usable before any app exists."
  }
}

run "the_migration_can_run_before_the_apps_exist" {
  command = plan

  variables {
    initial_images = { migrate = "ghcr.io/chanakya-net/sankrav.garage/migrate@sha256:${join("", [for _ in range(64) : "c"])}" }
  }

  assert {
    condition = (
      length(azapi_resource.api) + length(azurerm_container_app.web) == 0
      && azurerm_container_app_job.migrate[0].template[0].container[0].command[0] == "/app/apply-dev-migration.sh"
      && local.migrate_settings.Database__Username == "garage_migrator"
    )
    error_message = "The first migration must run alone, with its own login, and check the API's permissions."
  }
}

run "only_the_web_app_is_public" {
  command = plan

  assert {
    condition = (
      azurerm_container_app.web[0].ingress[0].external_enabled
      && !azapi_resource.api[0].body.properties.configuration.ingress.external
      && !one(azapi_resource.api[0].body.properties.configuration.ingress.additionalPortMappings).external
      && one(azapi_resource.api[0].body.properties.configuration.ingress.additionalPortMappings).targetPort == 8081
    )
    error_message = "Neither port of the API may have a public address."
  }

  assert {
    condition     = local.web_settings.API_ORIGIN == "https://ca-garage-api-dev.internal.example.centralindia.azurecontainerapps.io"
    error_message = "The web app must reach the API over HTTPS inside the environment."
  }
}

run "the_api_runs_once_and_keeps_its_cookie_keys" {
  command = plan

  assert {
    condition = (
      azapi_resource.api[0].body.properties.template.scale == { minReplicas = 1, maxReplicas = 1 }
      && azapi_resource.api[0].body.properties.template.volumes[0].storageName == "garage-keys"
      && azapi_resource.api[0].body.properties.template.containers[0].volumeMounts[0].mountPath == local.api_settings.GarageIdentity__KeyDirectory
    )
    error_message = "A second copy would repeat background work, and lost keys would sign everyone out."
  }
}

run "two_overlapping_api_copies_fit_the_connection_limit" {
  command = plan

  assert {
    condition = 2 * tonumber(local.api_settings.Database__MaxPoolSize) <= tonumber(
      regex("ALTER ROLE garage_app CONNECTION LIMIT (\\d+);", file("${path.root}/../../../../scripts/db/bootstrap-environment-databases.sql"))[0]
    )
    error_message = "A release would run out of database connections."
  }
}

run "no_secret_or_password_is_a_plain_setting" {
  command = plan

  assert {
    condition = (
      length(setintersection(keys(local.api_settings), keys(local.api_secret_settings))) == 0
      && !anytrue([for name in concat(keys(local.api_settings), keys(local.migrate_settings), keys(local.web_settings)) : can(regex("(?i)password|signingkey|hmackey|bucketkey", name))])
      && local.api_settings.Database__UseEntraAuth == "true"
      && local.migrate_settings.Database__UseEntraAuth == "true"
    )
    error_message = "Secrets must come from the vault, and the database must use Azure identities."
  }

  assert {
    condition = alltrue([
      for secret in azapi_resource.api[0].body.properties.configuration.secrets :
      secret.keyVaultUrl == "https://kv-sankrav-garage-dev.vault.azure.net/secrets/${secret.name}" && !can(secret.value)
    ])
    error_message = "Every secret must be a reference to the vault."
  }
}

run "sign_in_stays_off_until_publisher_is_set" {
  command = plan

  assert {
    condition = (
      !can(local.api_settings.GarageIdentity__Publisher)
      && length(azapi_resource.api[0].body.properties.template.volumes) == 1
      && !can(local.web_settings.RECEIVER_ORIGIN)
      && endswith(local.api_settings.GarageIdentity__CredentialReferences__Redemption, "--${local.api_settings.GarageIdentity__ClientId}")
      && endswith(local.api_settings.GarageIdentity__CredentialReferences__Invitations, "--${local.api_settings.GarageIdentity__ClientId}")
    )
    error_message = "The first start must not need anything from Identity."
  }
}

run "publisher_adds_the_certificate_as_a_file" {
  command = plan

  variables {
    publisher_origin = "https://publisher.example.com"
  }

  assert {
    condition = (
      local.api_settings.GarageIdentity__Publisher == "https://publisher.example.com"
      && local.api_settings.GarageIdentity__ClientCertificate == "/run/garage-publisher/client.pem"
      && azapi_resource.api[0].body.properties.template.volumes[1].secrets[0].secretRef == "garage-publisher-certificate"
      && azapi_resource.api[0].body.properties.template.containers[0].volumeMounts[1].mountPath == "/run/garage-publisher"
      && contains([for secret in azapi_resource.api[0].body.properties.configuration.secrets : secret.name], "garage-publisher-certificate")
    )
    error_message = "The API must find its certificate as a mounted file."
  }
}

run "an_address_gets_a_certificate_before_it_is_used" {
  command = plan

  variables {
    connected_addresses = ["web"]
  }

  assert {
    condition = (
      azurerm_container_app_custom_domain.web["web"].name == "garage.sankrav.com"
      && azurerm_container_app_environment_managed_certificate.web["web"].subject_name == "garage.sankrav.com"
      && local.web_settings.PUBLIC_ORIGIN == "https://ca-garage-web-dev.example.centralindia.azurecontainerapps.io"
    )
    error_message = "Connecting the address must not switch Garage to it yet."
  }
}

run "active_addresses_are_used_everywhere" {
  command = plan

  variables {
    connected_addresses = ["web", "receiver"]
    active_addresses    = ["web", "receiver"]
  }

  assert {
    condition = (
      local.web_settings.PUBLIC_ORIGIN == "https://garage.sankrav.com"
      && local.api_settings.GarageIdentity__PublicOrigin == "https://garage.sankrav.com"
      && local.api_settings.GarageIdentity__Channels__android__ReturnLink == "https://garage.sankrav.com/app-return/android"
      && local.api_settings.Email__PublicAppBaseUrl == "https://garage.sankrav.com"
      && local.web_settings.RECEIVER_ORIGIN == local.api_settings.GarageIdentity__ReceiverOrigin
      && local.web_settings.RECEIVER_TARGET == "http://ca-garage-api-dev:8081"
    )
    error_message = "The web app, API, emails and Identity's messages must agree on the addresses."
  }
}

run "an_address_without_a_certificate_cannot_be_active" {
  command = plan

  variables {
    active_addresses = ["web"]
  }

  expect_failures = [var.active_addresses]
}

run "both_apps_trust_only_the_known_proxy_ranges" {
  command = plan

  variables {
    proxy_cidrs = ["100.100.0.0/17", "10.1.0.0/16"]
  }

  assert {
    condition = (
      local.web_settings.TRUSTED_EDGE == "100.100.0.0/17,10.1.0.0/16"
      && local.api_settings.Proxy__KnownNetworks__0 == "100.100.0.0/17"
      && local.api_settings.Proxy__KnownNetworks__1 == "10.1.0.0/16"
    )
    error_message = "The web app and API must trust the same proxies."
  }
}

run "trusting_every_address_is_refused" {
  command = plan

  variables {
    proxy_cidrs = ["0.0.0.0/0"]
  }

  expect_failures = [var.proxy_cidrs]
}

run "live_release_is_kept_over_the_initial_image" {
  command = plan

  override_data {
    target = data.azapi_resource_list.apps
    values = {
      output = { items = [{ name = "ca-garage-api-dev", images = ["ghcr.io/chanakya-net/sankrav.garage/api:released"] }] }
    }
  }

  assert {
    condition     = azapi_resource.api[0].body.properties.template.containers[0].image == "ghcr.io/chanakya-net/sankrav.garage/api:released"
    error_message = "An infrastructure change must not roll a release back."
  }
}

run "unpinned_or_swapped_images_are_refused" {
  command = plan

  variables {
    initial_images = { api = "ghcr.io/chanakya-net/sankrav.garage/web@sha256:${join("", [for _ in range(64) : "b"])}" }
  }

  expect_failures = [var.initial_images]
}
