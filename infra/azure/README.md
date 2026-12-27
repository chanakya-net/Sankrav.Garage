# Garage on Azure Dev

OpenTofu configuration for what Garage uses in Azure. The apps run on the Sankrav k3s cluster, on a VM in Central India: see
[Garage on the cluster](../../deploy/k3s/README.md). PostgreSQL runs in Hyderabad (India South Central). There is no private network.

| Folder | Contents | Applied by |
| --- | --- | --- |
| `common/` | `Sankrav-dev-Common`: the PostgreSQL server that all products share, with databases, firewall and alerts | The owner, by hand |
| `bootstrap/` | `Sankrav-dev-Garage`: storage, vault, app identities, their trust in the cluster, GitHub identities | The owner, by hand |
| `envs/dev/` | The group that receives alert emails | The owner, by hand |

Each folder has its own state. No workflow plans or applies any of them. Read every plan before you apply it. Resources in all three
folders hold data or access that Garage needs, so a plan that deletes or replaces something must be understood first.

## How requests flow

1. Browsers and phones reach only the web app, at `garage.sankrav.com`. It serves the site and passes API calls on.
2. The API has no public address. Port 8080 serves the web app. Port 8081 accepts only Sankrav Identity's messages.
3. Identity sends those messages to `garage-receiver.sankrav.com`. The web app answers there too, and passes on just the two
   message paths. The API checks the credential and signature of every message.
4. Photos open straight from storage through links that expire after a few minutes.

## No stored logins

- The API and the migration sign in to PostgreSQL and storage with their own Azure identities. Each identity trusts one account of the
  cluster. Password login is off on the server.
- The cluster copies the API's named secrets from the vault with a third identity, which can read nothing else there.
- Releases use no Azure identity. The two GitHub identities in `bootstrap/` are left from the former release workflow.
- The vault holds three random keys, the email login, the certificate for Identity's Publisher and the credentials for Sankrav Messages.
  OpenTofu knows their names but never their values.
- The keys that protect sign-in cookies are on the cluster. The file share in `bootstrap/key-storage.tf` holds the copy from before the
  move to the cluster, and nothing uses it.

## Apply a change

Copy `terraform.tfvars.example` to `terraform.tfvars` in the folder and fill it in. Git ignores that file. Then run there, with the
values of the folder:

```bash
tofu init -backend-config="resource_group_name=Sankrav-dev-Garage" -backend-config="storage_account_name=stsankravgaragedev"
tofu plan
tofu apply
```

For `common/`, the values are `Sankrav-dev-Common` and `stsankravdevcommon`. Your account needs "Storage Blob Data Contributor" on the
state storage, which `bootstrap/` and `common/` give to the owner.

## First deployment

These steps create billable resources and change access.

1. **Shared server.** Fill in the settings in `common/`. The state storage does not exist yet, so move `backend.tf` aside, run `tofu init`
   and `tofu apply`, put the file back, then run `tofu init -migrate-state` with the values above. Azure can take a few minutes to
   activate the owner's access to the state storage. This step also shows whether Hyderabad has capacity for the server size.
2. **Garage foundation.** Do the same in `bootstrap/`. Put its output `cluster_secrets_client_id` into `garage.yaml` in
   `infra/azure/platform/cluster/products/` of Sankrav.Identity.
3. **Vault contents.** Give your account the "Key Vault Secrets Officer" role on the vault, and remove it afterwards. Run
   `python3 scripts/ops/vault_setup.py generate` for the random keys. Then run `python3 scripts/ops/vault_setup.py` in your own
   terminal to paste the email login. The `status` command shows what is missing. Also save the certificate from step 2 of **Connect sign-in**
   now, and the credentials for Messages as in **Connect Messages** in [Garage on the cluster](../../deploy/k3s/README.md): while one name is
   missing, the cluster copies none of the secrets, and the API cannot start.
4. **Database logins.** Add your own address to `extra_ip_addresses` in `common/` for a short time. As the server's administrator, run the
   script below with the object IDs from `tofu output database_logins` in `bootstrap/`, then remove the address again.

   ```bash
   export PGHOST=psql-sankrav-common-dev.postgres.database.azure.com PGSSLMODE=verify-full PGSSLROOTCERT=system
   PGPASSWORD="$(az account get-access-token --resource-type oss-rdbms --query accessToken -o tsv)" \
     psql -X -w -d postgres -U "<administrator>" -v app_oid="<garage_app>" -v migrator_oid="<garage_migrator>" \
     -f scripts/db/bootstrap-environment-databases.sql
   ```

5. **The apps.** Follow **Release** in [Garage on the cluster](../../deploy/k3s/README.md). The three packages on GHCR must be public,
   because the cluster downloads them without a login. The API does not start without a login key on its disk. If Garage ran before,
   restore the disk from the platform's backup first. For a completely new Garage there is no command yet that makes the first key: write
   one then, and never take the check out of `api.yaml`.

### Who may reach the database

Only the cluster's address (`cluster_ip_address` in `common/`) and those in `extra_ip_addresses`. All products on the cluster share that
one rule. If the VM ever gets another address, change it here first, or every product loses its database.

### Connect sign-in

Until this is done Garage runs, but nobody can sign in.

1. Identity's Admin and Publisher must run, and `garage-receiver.sankrav.com` must lead to the cluster.
2. Save Garage's certificate for Publisher in the vault as `garage-publisher-certificate`: one PEM text with the certificate and its
   private key. Create it directly in the vault, so the key never touches a disk.
3. Restart the API. It contacts Publisher (`GarageIdentity__Publisher` in `deploy/k3s/api.yaml`) with that certificate.
4. In Identity's Admin, request the server `garage-api-dev`. After a minute, a second operator approves it. Identity approves a server only if its
   certificate contacted Publisher in the last five minutes. If it reports a certificate problem, check that the API is running.
5. Register `garage-web-dev`. Leave "Confirm that access changes were applied?" off: Garage does not send those confirmations and
   refuses a registration that asks for them. Sign-in opens by itself when Publisher activates the registration.
6. Identity approves a server for at most 30 days at a time. If the approval lapses, sign-in stops, so set a reminder. After
   replacing the certificate, restart the API.

See also [account operations](../../src/backend/sankrav-garage/identity/garage-account-operations.md).

## Another application on the shared server

1. Add its database to `databases` in `common/`. If it does not run on the cluster, add its addresses to `extra_ip_addresses`.
2. Give it its own logins and connection limits. Its owner must revoke `CONNECT` on its database from `PUBLIC`: Garage's migration
   stops if Garage could open another application's database.
3. Compare the total of all connection limits with the server's `max_connections`, then adjust `connection_alert_threshold`.

A restart, a full disk or a heavy query affects every application on the server. Restoring a backup creates a new server, so one
application's data must be copied back from there.

## Logs and alerts

- Azure emails `alert_email` when the database runs short of disk, processor time or connections. The platform in Sankrav.Identity watches
  the VM, Garage's address and its backup.
- The vault's access log is kept for 90 days in `stsankravgarageaudit`. After the first deployment, confirm that the
  `insights-logs-auditevent` container appears there.
- Nothing stores app logs yet. Read them on the cluster: see **Checks** in [Garage on the cluster](../../deploy/k3s/README.md).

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
