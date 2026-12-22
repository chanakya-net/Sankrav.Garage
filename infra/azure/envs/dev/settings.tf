locals {
  names = { api = "ca-garage-api-dev", web = "ca-garage-web-dev", migrate = "caj-garage-migrate-dev" }

  environment_domain = data.azurerm_container_app_environment.garage.default_domain
  # Azure's own address works until the real one has its certificate.
  web_origin      = contains(var.active_addresses, "web") ? "https://${var.host_names.web}" : "https://${local.names.web}.${local.environment_domain}"
  receiver_origin = "https://${var.host_names.receiver}"
  photo_origin    = "https://stsankravgaragephotos.blob.core.windows.net"
  vault_secrets   = "https://kv-sankrav-garage-dev.vault.azure.net/secrets"

  # The two ports of the API inside the environment. Neither has a public address.
  api_port      = 8080
  receiver_port = 8081

  # Each PostgreSQL role is linked to the Azure identity that uses it, so none has a password.
  database_settings = {
    Database__Host         = "psql-sankrav-common-dev.postgres.database.azure.com"
    Database__Port         = "5432"
    Database__Database     = "sankrav_garage"
    Database__UseEntraAuth = "true"
  }

  migrate_settings = merge(local.database_settings, {
    AZURE_CLIENT_ID    = data.azurerm_user_assigned_identity.app["migrator"].client_id
    Database__Username = "garage_migrator"
  })

  api_settings = merge(local.database_settings, local.account_settings, {
    ASPNETCORE_ENVIRONMENT = "Production"
    ASPNETCORE_HTTP_PORTS  = "${local.api_port};${local.receiver_port}"
    AZURE_CLIENT_ID        = data.azurerm_user_assigned_identity.app["api"].client_id
    # During a release the old and new copy overlap. Together they must fit garage_app's connection limit.
    Database__MaxPoolSize                  = "6"
    Database__RequireRestrictedRuntimeRole = "true"
    Database__Username                     = "garage_app"
    Email__FromName                        = "Sankrav Garage Dev"
    Email__Port                            = "587"
    Email__PublicAppBaseUrl                = local.web_origin
    Email__UseStartTls                     = "true"
    Jwt__Audience                          = "sankrav-garage-pwa-dev"
    Jwt__Issuer                            = "sankrav-garage-dev"
    PhotoRetention__Enabled                = "false"
    PhotoStorage__BlobServiceUri           = local.photo_origin
    PhotoStorage__ContainerName            = "garage-photos"
    PhotoStorage__ManagedIdentityClientId  = data.azurerm_user_assigned_identity.app["api"].client_id
    PhotoStorage__Provider                 = "AzureBlob"
    # The web app, then Azure's own proxy.
    Proxy__ForwardLimit = "2"
  }, { for index, cidr in var.proxy_cidrs : "Proxy__KnownNetworks__${index}" => cidr })

  api_secret_settings = {
    Documents__AccessCodeHmacKey = "documents-access-code-hmac-key"
    Email__FromAddress           = "dotplus-smtp-from-email"
    Email__Host                  = "dotplus-smtp-host"
    Email__Password              = "dotplus-smtp-password"
    Email__Username              = "dotplus-smtp-username"
    Jwt__SigningKey              = "jwt-signing-key"
    RateLimiting__BucketKey      = "rate-limiting-bucket-key"
  }

  key_directory         = "/var/garage-keys"
  certificate_secret    = "garage-publisher-certificate"
  certificate_directory = "/run/garage-publisher"

  account_client_id = "garage-web-dev"

  # Until publisher_origin is set, Garage starts and runs, but nobody can sign in.
  account_settings = merge({
    GarageIdentity__Channels__android__ReturnLink = "${local.web_origin}/app-return/android"
    GarageIdentity__ClientId                      = local.account_client_id
    # Names only. Identity's library refuses to start unless they match the client ID.
    GarageIdentity__CredentialReferences__Invitations = "identity--product-invitation--${local.account_client_id}"
    GarageIdentity__CredentialReferences__Redemption  = "identity--code-redemption--${local.account_client_id}"
    GarageIdentity__Issuer                            = var.identity_origin
    GarageIdentity__KeyDirectory                      = local.key_directory
    GarageIdentity__PublicOrigin                      = local.web_origin
    GarageIdentity__ReceiverOrigin                    = local.receiver_origin
    GarageIdentity__ReceiverPort                      = tostring(local.receiver_port)
    GarageIdentity__SecretDirectory                   = "/run/garage-identity"
    }, var.publisher_origin == null ? {} : {
    # One PEM file holds both the certificate and its private key.
    GarageIdentity__ClientCertificate = "${local.certificate_directory}/client.pem"
    GarageIdentity__ClientPrivateKey  = "${local.certificate_directory}/client.pem"
    GarageIdentity__Publisher         = var.publisher_origin
    GarageIdentity__Workload          = "garage-api-dev"
  })

  web_settings = merge({
    ANDROID_CERT_SHA256  = var.android_certificate_sha256
    ANDROID_PACKAGE      = "com.sankrav.garage.dev.cloud"
    API_ORIGIN           = "https://${local.names.api}.internal.${local.environment_domain}"
    NODE_ENV             = "production"
    PHOTO_STORAGE_ORIGIN = local.photo_origin
    PORT                 = "4000"
    PUBLIC_ORIGIN        = local.web_origin
    TRUSTED_EDGE         = join(",", var.proxy_cidrs)
    }, !contains(var.active_addresses, "receiver") ? {} : {
    RECEIVER_ORIGIN = local.receiver_origin
    RECEIVER_TARGET = "http://${local.names.api}:${local.receiver_port}"
  })
}
