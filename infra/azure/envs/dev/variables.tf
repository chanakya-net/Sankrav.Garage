variable "subscription_id" {
  description = "Azure subscription that hosts Garage Dev."
  type        = string
}

variable "alert_email" {
  description = "Address that receives alerts. Supplied outside Git."
  type        = string

  validation {
    condition     = can(regex("^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$", var.alert_email))
    error_message = "Use a valid email address."
  }
}
