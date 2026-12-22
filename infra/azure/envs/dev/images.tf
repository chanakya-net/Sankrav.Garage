locals {
  # Releases change images outside OpenTofu. Reading the live image keeps an infrastructure change from rolling a release back.
  live_images = {
    for item in concat(data.azapi_resource_list.apps.output.items, data.azapi_resource_list.jobs.output.items) :
    lower(item.name) => item.images[0]
  }

  images = {
    api     = lookup(local.live_images, local.names.api, var.initial_images.api)
    web     = lookup(local.live_images, local.names.web, var.initial_images.web)
    migrate = lookup(local.live_images, local.names.migrate, var.initial_images.migrate)
  }
}

data "azapi_resource_list" "apps" {
  type      = "Microsoft.App/containerApps@2025-07-01"
  parent_id = data.azurerm_resource_group.garage.id
  response_export_values = {
    items = "value[].{name:name,images:properties.template.containers[].image}"
  }
}

data "azapi_resource_list" "jobs" {
  type      = "Microsoft.App/jobs@2025-07-01"
  parent_id = data.azurerm_resource_group.garage.id
  response_export_values = {
    items = "value[].{name:name,images:properties.template.containers[].image}"
  }
}
