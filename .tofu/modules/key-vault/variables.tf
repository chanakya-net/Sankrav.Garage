variable "resource_group_name" {
  type = string
}

variable "location" {
  type = string
}

variable "name" {
  type = string
}

variable "tenant_id" {
  type = string
}

variable "app_principal" {
  type = string
}

variable "officers" {
  type = set(string)
}
