locals {
  dev_app_container_names = {
    "sankrav-garage-dev-api" = "api"
    "sankrav-garage-dev-web" = "web"
  }
  deployed_app_images = {
    for app in data.azapi_resource_list.dev_apps.output.apps :
    lower(app.name) => one([
      for container in app.containers : container.image
      if container.name == local.dev_app_container_names[lower(app.name)]
    ]) if contains(keys(local.dev_app_container_names), lower(app.name))
  }
}

# A direct ARM read keeps plans independent of the last stored workload template
# and needs no Container Apps secret-listing permission.
data "azapi_resource_list" "dev_apps" {
  type      = "Microsoft.App/containerApps@2025-07-01"
  parent_id = data.azurerm_resource_group.main.id
  response_export_values = {
    apps = join("", [
      "value[?name=='sankrav-garage-dev-api' || name=='sankrav-garage-dev-web'].{name:name,latest:properties.latestRevisionName,ready:properties.latestReadyRevisionName,",
      "containers:properties.template.containers[].{name:name,image:image}}",
    ])
  }

  lifecycle {
    postcondition {
      condition = alltrue([
        for app in self.output.apps : try(length(app.latest) > 0 && app.latest == app.ready, false)
        if contains(keys(local.dev_app_container_names), lower(app.name))
      ])
      error_message = "The latest revision of each existing Dev application must be ready before planning infrastructure."
    }

    postcondition {
      condition = alltrue([
        for app in self.output.apps : try(trimspace(one([
          for container in app.containers : container.image
          if container.name == local.dev_app_container_names[lower(app.name)]
        ])) != "", false) if contains(keys(local.dev_app_container_names), lower(app.name))
      ])
      error_message = "Each existing Dev application must report one image for its expected container."
    }
  }
}
