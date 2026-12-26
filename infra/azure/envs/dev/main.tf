# The apps run on the k3s cluster. See deploy/k3s/README.md. The bootstrap root owns the resource group.
data "azurerm_resource_group" "garage" {
  name = "Sankrav-dev-Garage"
}
