variable "resource_group_name" {
  type = string
}

variable "location" {
  type = string
}

variable "environment_id" {
  type = string
}

variable "api_origin" {
  type = string
}

variable "public_url" {
  type = string
}

variable "blob_uri" {
  type = string
}

variable "database_host" {
  type = string
}

variable "database_name" {
  type = string
}

variable "app_identity" {
  type = object({ id = string, name = string, client_id = string })
}

variable "migrator_identity" {
  type = object({ id = string, name = string, client_id = string })
}

variable "deploy_principal_id" {
  type = string
}

variable "deploy_role_definition_id" {
  type = string
}

variable "bootstrap_image" {
  type = string
}

variable "images" {
  type = map(string)
}

variable "secrets" {
  type = map(object({ setting = string, uri = string }))
}

variable "firebase_project_id" {
  type = string
}
