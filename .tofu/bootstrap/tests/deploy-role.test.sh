#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
python3 - <<'PY'
from pathlib import Path
import re
roles=Path("role-assignments.tf").read_text()
expected={"containerApps/read","containerApps/write","containerApps/revisions/read",
          "containerApps/revisions/activate/action","containerApps/revisions/deactivate/action",
          "jobs/read","jobs/write","jobs/start/action","jobs/executions/read"}
actions=set(re.findall(r'"(Microsoft\..+?)"',roles.split('resource "azurerm_role_definition"')[1]))
assert actions=={"Microsoft.App/"+a for a in expected}
assert "Crypto Officer" not in roles
assert roles.count("azurerm_storage_container.state[each.key].id")==2
ids=Path("identities.tf").read_text()
assert 'environments = toset(["dev"])' in ids
assert ids.count(':environment:')==2 and ids.count(':pull_request')==1
assert ':ref:refs/heads/main' in ids and 'repo:chanakya-net@43135504/Sankrav.Garage@1499445644' in ids
for f in Path('../').rglob('*.tf'):
    if '.terraform' in f.parts: continue
    assert not re.search(r'resource "(azurerm_(resource_group|postgresql_flexible_server|postgresql_flexible_server_firewall_rule|container_app_environment|key_vault_secret|storage_account))"',f.read_text()),f
PY
