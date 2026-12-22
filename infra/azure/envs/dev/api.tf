locals {
  api_probes = {
    Startup   = { path = "/health/live", failures = 30 }
    Liveness  = { path = "/health/live", failures = 3 }
    Readiness = { path = "/health/ready", failures = 3 }
  }

  # The certificate is a file, so it is mounted instead of passed as a setting.
  certificate_secrets = var.publisher_origin == null ? [] : [local.certificate_secret]
}

# Uses Azure's API directly, because azurerm cannot open a second port.
resource "azapi_resource" "api" {
  count = local.images.api == null ? 0 : 1

  type      = "Microsoft.App/containerApps@2025-07-01"
  name      = local.names.api
  parent_id = data.azurerm_resource_group.garage.id
  location  = data.azurerm_resource_group.garage.location

  identity {
    type         = "UserAssigned"
    identity_ids = [data.azurerm_user_assigned_identity.app["api"].id]
  }

  body = {
    properties = {
      environmentId       = data.azurerm_container_app_environment.garage.id
      workloadProfileName = "Consumption"

      configuration = {
        activeRevisionsMode = "Single"

        ingress = {
          external      = false
          allowInsecure = false
          targetPort    = local.api_port
          transport     = "Auto" # Azure's own spelling. Any other shows as a change in every plan.
          traffic       = [{ latestRevision = true, weight = 100 }]

          # Identity's messages. The API answers them on this port only.
          additionalPortMappings = [{
            external    = false
            targetPort  = local.receiver_port
            exposedPort = local.receiver_port
          }]
        }

        secrets = [for name in concat(values(local.api_secret_settings), local.certificate_secrets) : {
          name        = name
          identity    = data.azurerm_user_assigned_identity.app["api"].id
          keyVaultUrl = "${local.vault_secrets}/${name}"
        }]
      }

      template = {
        # Exactly one copy, because the API also runs the background work.
        scale = { minReplicas = 1, maxReplicas = 1 }

        containers = [{
          name      = "api"
          image     = local.images.api
          resources = { cpu = 0.75, memory = "1.5Gi" }

          env = concat(
            [for name, value in local.api_settings : { name = name, value = value }],
            [for name, secret in local.api_secret_settings : { name = name, secretRef = secret }],
          )

          probes = [for type, probe in local.api_probes : {
            type             = type
            httpGet          = { path = probe.path, port = local.api_port, scheme = "HTTP" }
            periodSeconds    = 10
            timeoutSeconds   = 5
            failureThreshold = probe.failures
          }]

          volumeMounts = concat(
            [{ volumeName = "keys", mountPath = local.key_directory }],
            [for _ in local.certificate_secrets : { volumeName = "certificate", mountPath = local.certificate_directory }],
          )
        }]

        volumes = concat(
          [{
            name        = "keys"
            storageType = "AzureFile"
            storageName = "garage-keys"
            # The account the API runs as. Nobody else in the container can read the keys.
            mountOptions = "uid=1654,gid=1654,dir_mode=0700,file_mode=0600"
          }],
          [for name in local.certificate_secrets : {
            name        = "certificate"
            storageType = "Secret"
            secrets     = [{ secretRef = name, path = "client.pem" }]
          }],
        )
      }
    }
  }
}
