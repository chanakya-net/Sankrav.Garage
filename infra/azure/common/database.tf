# Shared by every application in Dev. Container Apps is not offered in Hyderabad, so the apps run in Central India.
resource "azurerm_postgresql_flexible_server" "main" {
  name                = "psql-sankrav-common-dev"
  resource_group_name = azurerm_resource_group.common.name
  location            = "indiasouthcentral"
  version             = "17"

  sku_name          = var.server_size
  storage_mb        = 32768
  storage_tier      = "P4"
  auto_grow_enabled = false

  backup_retention_days         = 7
  geo_redundant_backup_enabled  = false
  public_network_access_enabled = true

  authentication {
    active_directory_auth_enabled = true
    password_auth_enabled         = false
    tenant_id                     = data.azurerm_client_config.current.tenant_id
  }

  lifecycle {
    prevent_destroy = true

    # Azure picks the zone. Storage can grow by hand but never shrink.
    ignore_changes = [storage_mb, zone]
  }
}

# With passwords off, losing this administrator would lock everyone out.
resource "azurerm_postgresql_flexible_server_active_directory_administrator" "main" {
  server_name         = azurerm_postgresql_flexible_server.main.name
  resource_group_name = azurerm_resource_group.common.name
  tenant_id           = data.azurerm_client_config.current.tenant_id
  object_id           = var.administrator.object_id
  principal_name      = var.administrator.principal_name
  principal_type      = "User"

  lifecycle {
    # Azure can return a shortened name. The object ID identifies the administrator.
    ignore_changes = [principal_name]
  }
}

resource "azurerm_postgresql_flexible_server_database" "application" {
  for_each = var.databases

  name      = each.value
  server_id = azurerm_postgresql_flexible_server.main.id
  collation = "en_US.utf8"
  charset   = "utf8"

  lifecycle {
    prevent_destroy = true
  }
}

# Without a rule nobody can connect. Two applications can share an address, so each address gets one rule.
resource "azurerm_postgresql_flexible_server_firewall_rule" "application" {
  for_each = setunion([], values(var.application_outbound_ips)...)

  name             = "allow-${replace(each.value, ".", "-")}"
  server_id        = azurerm_postgresql_flexible_server.main.id
  start_ip_address = each.value
  end_ip_address   = each.value
}

resource "azurerm_postgresql_flexible_server_firewall_rule" "all_azure" {
  count = var.allow_all_azure_to_database ? 1 : 0

  # Azure reads 0.0.0.0 as "any address inside Azure", not as the whole internet.
  name             = "allow-all-azure"
  server_id        = azurerm_postgresql_flexible_server.main.id
  start_ip_address = "0.0.0.0"
  end_ip_address   = "0.0.0.0"
}

resource "azurerm_postgresql_flexible_server_configuration" "main" {
  for_each = {
    "connection_throttle.enable" = "on"
    log_connections              = "on"
    log_disconnections           = "on"
    require_secure_transport     = "ON"
    ssl_min_protocol_version     = "TLSv1.2"
  }

  name      = each.key
  server_id = azurerm_postgresql_flexible_server.main.id
  value     = each.value
}
