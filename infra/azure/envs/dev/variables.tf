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

variable "initial_images" {
  description = "Images used only when an app or job does not exist yet. Leave an image null to skip creating it."
  type = object({
    api     = optional(string)
    web     = optional(string)
    migrate = optional(string)
  })
  default = {}

  validation {
    condition = alltrue([
      for name, image in var.initial_images :
      image == null ? true : can(regex("^ghcr\\.io/chanakya-net/sankrav\\.garage/${name}@sha256:[0-9a-f]{64}$", image))
    ])
    error_message = "Use Garage's own ghcr.io images, each pinned by its sha256 digest."
  }
}

variable "host_names" {
  description = "Garage's own address, and the one where Sankrav Identity delivers its messages. The web app answers both."
  type        = object({ web = string, receiver = string })
  default     = { web = "garage.sankrav.com", receiver = "garage-receiver.sankrav.com" }
}

variable "connected_addresses" {
  description = "Addresses (web, receiver) whose DNS records exist. Azure then issues their certificates."
  type        = set(string)
  default     = []

  validation {
    condition     = length(setsubtract(var.connected_addresses, ["web", "receiver"])) == 0
    error_message = "Use only web and receiver."
  }
}

variable "active_addresses" {
  description = "Connected addresses that Garage uses. Add one only after its certificate is attached."
  type        = set(string)
  default     = []

  validation {
    condition     = length(setsubtract(var.active_addresses, var.connected_addresses)) == 0
    error_message = "Add the address to connected_addresses first."
  }
}

variable "proxy_cidrs" {
  description = "Azure's proxy ranges in front of the apps. Confirm them on the live environment."
  type        = list(string)
  default     = ["100.100.0.0/17"]

  validation {
    condition = length(var.proxy_cidrs) > 0 && alltrue([
      for cidr in var.proxy_cidrs : can(cidrnetmask(cidr)) && !endswith(cidr, "/0")
    ])
    error_message = "Use IPv4 CIDR ranges. Trusting every address would let visitors fake their own."
  }
}

variable "identity_origin" {
  description = "Address of Sankrav Identity, where people sign in."
  type        = string
  default     = "https://identity.sankrav.com"

  validation {
    condition     = can(regex("^https://[a-z0-9.-]+$", var.identity_origin))
    error_message = "Use an https address without a port or path."
  }
}

variable "publisher_origin" {
  description = "Address of Identity's Publisher, which hands Garage its registration. Set it to connect sign-in."
  type        = string
  default     = null

  validation {
    condition     = var.publisher_origin == null ? true : can(regex("^https://[a-z0-9.-]+$", var.publisher_origin))
    error_message = "Use an https address without a port or path."
  }
}

variable "android_certificate_sha256" {
  description = "Fingerprint of the key that signs the Dev app, so sign-in links open it. Empty turns those links off."
  type        = string
  default     = ""

  validation {
    condition     = can(regex("^$|^([A-F0-9]{2}:){31}[A-F0-9]{2}$", var.android_certificate_sha256))
    error_message = "Use 32 uppercase hexadecimal pairs separated by colons."
  }
}
