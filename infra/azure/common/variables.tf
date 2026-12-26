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

variable "cluster_ip_address" {
  description = "Public address of the VM that runs the k3s cluster. Every application there uses this server."
  type        = string
  default     = "20.207.103.206"

  validation {
    condition     = try(cidrhost("${var.cluster_ip_address}/32", 0) == var.cluster_ip_address, false) && var.cluster_ip_address != "0.0.0.0"
    error_message = "Use one exact IPv4 address."
  }
}

variable "extra_ip_addresses" {
  description = "Other exact IPv4 addresses that may connect, such as the owner's for a short time."
  type        = set(string)
  default     = []

  validation {
    condition = alltrue([
      for ip in var.extra_ip_addresses :
      try(cidrhost("${ip}/32", 0) == ip, false) && !contains(["0.0.0.0", "255.255.255.255"], ip) && !strcontains(ip, ":")
    ])
    error_message = "List exact IPv4 addresses. Ranges and the open 0.0.0.0 rule are not allowed."
  }
}

variable "connection_alert_threshold" {
  description = "Open connections that trigger an alert. Keep it well below the server's max_connections."
  type        = number
  default     = 100
}
