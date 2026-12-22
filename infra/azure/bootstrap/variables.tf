variable "subscription_id" {
  description = "Azure subscription that hosts Garage Dev."
  type        = string
}

variable "owner_object_id" {
  description = "Microsoft Entra object ID of the person who applies this root and keeps its state. Supplied outside Git."
  type        = string
}

variable "github_subject_prefix" {
  description = "Immutable GitHub OIDC subject prefix, so a renamed or recreated repository is not trusted."
  type        = string
  default     = "repo:chanakya-net@43135504/Sankrav.Garage@1499445644"

  validation {
    condition     = can(regex("^repo:[A-Za-z0-9-]+@[0-9]+/[A-Za-z0-9._-]+@[0-9]+$", var.github_subject_prefix))
    error_message = "Use repo:OWNER@OWNER_ID/REPOSITORY@REPOSITORY_ID."
  }
}
