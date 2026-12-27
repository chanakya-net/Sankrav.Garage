# Garage on Azure Dev

The owner applies each state separately. Review every plan for loss of data or access, especially on the
shared PostgreSQL server. Coordinate outages with every product. For runtime operations see
[Garage on the cluster](../../deploy/k3s/README.md).

## How requests flow

Test both public HTTPS hosts. Only the receiver may accept Identity deliveries. Keep the API private.
Agree production networking with the owner before changing this Dev boundary.

## No stored logins

Keep credentials in Key Vault and values out of OpenTofu. Keep Azure identities out of cluster releases.
For login key recovery use the platform backup. The old file share predates the cluster migration.

## Apply a change

Fill in a private `terraform.tfvars` from the example in the relevant directory. Use Storage Blob Data
Contributor on its backend. For `common/` substitute `Sankrav-dev-Common` and `stsankravdevcommon`
in these commands. Review the plan again before confirming the apply.

```bash
tofu init -backend-config="resource_group_name=Sankrav-dev-Garage" -backend-config="storage_account_name=stsankravgaragedev"
tofu plan
tofu apply
```

## First deployment

These steps create billable resources and change access.

1. **Shared server.** For first creation only, set aside `common/backend.tf`, run `tofu init` and `tofu apply`
   in `common/`, then restore the file. Run `tofu init -migrate-state` with the common backend settings.
   Allow time for Azure permissions to propagate and check server capacity in Hyderabad.
2. **Garage foundation.** Repeat in `bootstrap/` with the Garage backend. Put `cluster_secrets_client_id`
   in Sankrav.Identity's `infra/azure/platform/cluster/products/garage.yaml`.
3. **Vault contents.** Temporarily grant yourself Key Vault Secrets Officer. Run
   `python3 scripts/ops/vault_setup.py generate` and then `python3 scripts/ops/vault_setup.py` privately for SMTP.
   Complete [Connect sign-in](#connect-sign-in) step 2 and [Connect Messages](../../deploy/k3s/README.md#connect-messages)
   through step 4 before release. Check `python3 scripts/ops/vault_setup.py status` and remove temporary access.
   One missing value prevents the whole secret set from syncing.
4. **Database logins.** Temporarily add the administrator's IP to `extra_ip_addresses` in `common/`.
   Use object IDs from `tofu output database_logins` in `bootstrap/`. Run from the repository root as
   database administrator, then remove the IP.

   ```bash
   export PGHOST=psql-sankrav-common-dev.postgres.database.azure.com PGSSLMODE=verify-full PGSSLROOTCERT=system
   PGPASSWORD="$(az account get-access-token --resource-type oss-rdbms --query accessToken -o tsv)" \
     psql -X -w -d postgres -U "<administrator>" -v app_oid="<garage_app>" -v migrator_oid="<garage_migrator>" \
     -f scripts/db/bootstrap-environment-databases.sql
   ```

5. **The apps.** Confirm the three GHCR images are public for anonymous pulls. For an existing Garage,
   restore the platform disk before [release](../../deploy/k3s/README.md#release). A fresh Garage needs
   a first login key. Arrange a reviewed provisioning command before launch. Never bypass the `api.yaml` check.

### Who may reach the database

Allow only `cluster_ip_address` and temporary `extra_ip_addresses` in `common/`.
Update the shared rule before a VM address change or every product loses database access.

### Connect sign-in

1. Verify Identity Admin and Publisher are running and `garage-receiver.sankrav.com` reaches the cluster.
2. Create `garage-publisher-certificate` directly in the vault as one PEM containing the certificate and
   private key. Keep the private key off disk.
3. Restart the API to contact Publisher.
4. Request `garage-api-dev` in Identity Admin. A second operator approves after one minute.
   Publisher must have seen the certificate within five minutes. Check API health if approval fails.
5. Register `garage-web-dev`. Leave **Confirm that access changes were applied?** off because Garage cannot
   send those confirmations. Check sign-in after activation.
6. Schedule renewal before approval expires (at most 30 days) to avoid blocking sign-in.
   Restart the API after certificate rotation.

See also [account operations](../../src/backend/sankrav-garage/identity/garage-account-operations.md).

## Another application on the shared server

1. Add its database to `databases` in `common/`. If it does not run on the cluster, add its addresses to `extra_ip_addresses`.
2. Give it its own logins and connection limits. Its owner must revoke `CONNECT` on its database from `PUBLIC`: Garage's migration
   stops if Garage could open another application's database.
3. Compare the total of all connection limits with the server's `max_connections`, then adjust `connection_alert_threshold`.

A restart, a full disk or a heavy query affects every application on the server. Restoring a backup creates a new server, so one
application's data must be copied back from there.

## Logs and alerts

Verify delivery to `alert_email` for database capacity alarms. Check `insights-logs-auditevent` in
`stsankravgarageaudit` after deployment. Preserve audit evidence before the 90-day expiry.
For application logs see [Checks](../../deploy/k3s/README.md#checks).

## Checks without Azure

```bash
bash .github/scripts/test-infrastructure.sh
bash .github/scripts/test-delivery-contracts.sh
python3 eng/bootstrap-packages.py
docker build -f src/backend/sankrav-garage/Dockerfile.migrate -t garage-migration:test .
bash .github/scripts/test-migration-image.sh garage-migration:test
```

After changing a provider version, refresh the lock file for every platform in use:
`tofu providers lock -platform=linux_amd64 -platform=linux_arm64 -platform=darwin_arm64`.
