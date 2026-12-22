variable "subscription_id" {
  description = "Azure subscription that hosts Dev."
  type        = string
}

variable "administrator" {
  description = "Microsoft Entra user who applies this root and administers PostgreSQL. Supplied outside Git."
  type        = object({ object_id = string, principal_name = string })
}

variable "alert_email" {
  description = "Address that receives alerts. Supplied outside Git."
  type        = string

  validation {
    condition     = can(regex("^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$", var.alert_email))
    error_message = "Use a valid email address."
  }
}

variable "server_size" {
  description = "Size of the shared server. Changing it restarts the server."
  type        = string
  default     = "B_Standard_B2s"
}

variable "databases" {
  description = "One database for each application."
  type        = set(string)
  default     = ["sankrav_garage"]
}

variable "application_outbound_ips" {
  description = "For each application, the outbound IPv4 addresses that Azure reports for its apps and jobs."
  type        = map(set(string))
  default     = {}

  validation {
    condition = alltrue([
      for ip in flatten([for addresses in values(var.application_outbound_ips) : tolist(addresses)]) :
      try(cidrhost("${ip}/32", 0) == ip, false) && !contains(["0.0.0.0", "255.255.255.255"], ip) && !strcontains(ip, ":")
    ])
    error_message = "List exact IPv4 addresses. Ranges and the open 0.0.0.0 rule are not allowed."
  }
}

variable "allow_all_azure_to_database" {
  description = "Temporary: lets every Azure address, including other customers', reach the server until application_outbound_ips is complete. Then remove it."
  type        = bool
  default     = false
}

variable "connection_alert_threshold" {
  description = "Open connections that trigger an alert. Keep it well below the server's max_connections."
  type        = number
  default     = 100
}
