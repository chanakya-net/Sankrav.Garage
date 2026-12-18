variable "garage_hostname" {
  description = "Verified public garage hostname. Empty keeps the generated Azure URL."
  type        = string
  default     = ""
  nullable    = false

  validation {
    condition = var.garage_hostname == "" || (
      length(var.garage_hostname) <= 253 &&
      can(regex("^garage([.][a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+[.][a-z]{2,63}$", var.garage_hostname))
    )
    error_message = "Provide a bare lowercase garage subdomain without scheme, port or path."
  }
}

# Import the existing binding only after Azure has issued the managed certificate.
# DNS stays with the registrar. Azure handles renewal and can update both fields.
resource "azurerm_container_app_custom_domain" "garage" {
  count            = var.garage_hostname == "" ? 0 : 1
  name             = var.garage_hostname
  container_app_id = module.environment_infrastructure.web_id

  lifecycle {
    prevent_destroy = true
    ignore_changes  = [certificate_binding_type, container_app_environment_certificate_id]
  }
}
