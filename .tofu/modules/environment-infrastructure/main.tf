locals {
  database = {
    Database__Host         = var.database_host
    Database__Port         = "5432"
    Database__Database     = var.database_name
    Database__UseEntraAuth = "true"
    Database__MaxPoolSize  = "12"
  }
  migration_environment = merge(local.database, {
    AZURE_CLIENT_ID    = var.migrator_identity.client_id
    Database__Username = var.migrator_identity.name
  })
  api_environment = merge(local.database, {
    AZURE_CLIENT_ID                        = var.app_identity.client_id
    Database__Username                     = var.app_identity.name
    Database__RequireRestrictedRuntimeRole = "true"
    ASPNETCORE_ENVIRONMENT                 = "Production"
    ASPNETCORE_HTTP_PORTS                  = "8080"
    PORT                                   = "8080" # Static web placeholder during first bootstrap
    Proxy__ForwardLimit                    = "2"
    Proxy__TrustPrivateNetworks            = "true"
    Jwt__Issuer                            = "sankrav-garage-dev"
    Jwt__Audience                          = "sankrav-garage-pwa-dev"
    Email__Port                            = "587"
    Email__UseStartTls                     = "true"
    Email__FromName                        = "Sankrav Garage Dev"
    Email__PublicAppBaseUrl                = var.public_url
    PhotoStorage__Provider                 = "AzureBlob"
    PhotoStorage__BlobServiceUri           = var.blob_uri
    PhotoStorage__ContainerName            = "garage-photos"
    PhotoStorage__ManagedIdentityClientId  = var.app_identity.client_id
    PhotoRetention__Enabled                = "false"
  }, var.firebase_project_id == "" ? {} : { Push__Firebase__ProjectId = var.firebase_project_id })
  web_environment = {
    NODE_ENV             = "production"
    PORT                 = "4000"
    API_ORIGIN           = var.api_origin
    PHOTO_STORAGE_ORIGIN = var.blob_uri
  }
}
