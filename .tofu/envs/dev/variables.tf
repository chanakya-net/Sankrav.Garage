variable "subscription_id" {
  type = string
}

variable "resource_group_name" {
  type = string
}

variable "postgres_server_name" {
  type = string
}

variable "container_app_env_name" {
  type = string
}

variable "key_vault_name" {
  type = string
}

variable "photo_storage_account_name" {
  type = string
}

variable "secret_officer_object_ids" {
  type    = set(string)
  default = []
}

variable "enable_app_secrets" {
  type    = bool
  default = true
}

variable "enable_mail_delivery" {
  type    = bool
  default = true
}

variable "enable_push_notifications" {
  type    = bool
  default = false
}

variable "firebase_project_id" {
  type    = string
  default = ""
}

# The verified Garage web image can serve static probe responses on either port during bootstrap.
variable "bootstrap_image" {
  type = string
  validation {
    condition     = can(regex("^ghcr[.]io/chanakya-net/sankrav[.]garage/web@sha256:[a-f0-9]{64}$", var.bootstrap_image))
    error_message = "Provide a published Garage web digest."
  }
}
