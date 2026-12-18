locals {
  push_keys = var.enable_push_notifications ? { firebase-service-account-json = "Push__Firebase__ServiceAccountJson" } : {}
}
