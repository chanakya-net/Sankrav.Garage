# Garage on Azure Dev

OpenTofu configuration for the Dev environment. The apps run on Azure Container Apps in Central India. PostgreSQL runs in
Hyderabad (India South Central), because Container Apps is not offered there. There is no private network.

| Folder | Contents | Applied by |
| --- | --- | --- |
| `common/` | `Sankrav-dev-Common`: the PostgreSQL server that Dev applications share, its databases, firewall and alerts | The owner, by hand |
| `bootstrap/` | `Sankrav-dev-Garage`: storage, vault, app identities, app environment, GitHub access | The owner, by hand |
| `envs/dev/` | The web app, API, migration job, web certificates and restart alerts | The deployment workflow, after approval |

Each folder has its own state. A release can change only what is in `envs/dev`. It cannot read the vault, change storage or the
shared server, or give anyone access.

## How requests flow

1. Browsers and phones reach only the web app, at `garage.sankrav.com`. It serves the site and passes API calls on.
2. The API has no public address. Port 8080 serves the web app. Port 8081 accepts only Sankrav Identity's messages.
3. Identity sends those messages to `garage-receiver.sankrav.com`. The web app answers there too, and passes on just the two
   message paths. The API checks the credential and signature of every message.
4. Photos open straight from storage through links that expire after a few minutes.

## No stored logins

- The API and the migration job sign in to PostgreSQL, storage and the vault with their own Azure identities. Password login is off
  on the server.
- GitHub signs in with short-lived tokens. Only `main` can plan, and only the approved `dev` environment can deploy.
- The vault holds three random keys and the email login. OpenTofu knows their names but never their values.
- The keys that protect sign-in cookies are on a small file share, mounted without an account key. This is a preview feature in Azure.

## First deployment

These steps create billable resources and change access. Read every plan before applying it.

1. **Shared server.** Copy `terraform.tfvars.example` to `terraform.tfvars` in `common/` and fill it in. The state storage does not
   exist yet, so move `backend.tf` aside, run `tofu init` and `tofu apply`, put the file back, then run:

   ```bash
   tofu init -migrate-state -backend-config="resource_group_name=Sankrav-dev-Common" \
     -backend-config="storage_account_name=stsankravdevcommon"
   ```

   Azure can take a few minutes to activate the owner's access to the state storage. This step also shows whether Hyderabad has
   capacity for the server size.
2. **Garage foundation.** Do the same in `bootstrap/`, with `Sankrav-dev-Garage` and `stsankravgaragedev`.
3. **Vault contents.** Give your account the "Key Vault Secrets Officer" role on the vault, and remove it afterwards. Run
   `python3 scripts/ops/vault_setup.py generate` for the random keys. Then run `python3 scripts/ops/vault_setup.py` in your own
   terminal to paste the email login. The `status` command shows what is missing.
4. **Database logins.** Add a temporary firewall rule for your own address. As the server's administrator, run the script below
   with the object IDs from `tofu output database_logins`, then remove the rule.

   ```bash
   export PGHOST=psql-sankrav-common-dev.postgres.database.azure.com PGSSLMODE=verify-full PGSSLROOTCERT=system
   PGPASSWORD="$(az account get-access-token --resource-type oss-rdbms --query accessToken -o tsv)" \
     psql -X -w -d postgres -U "<administrator>" -v app_oid="<garage_app>" -v migrator_oid="<garage_migrator>" \
     -f scripts/db/bootstrap-environment-databases.sql
   ```

5. **Migration job.** Take the image addresses from the `image-digests` artifact of the latest `main` build. The three packages on
   GHCR must be public, because Azure downloads them without a login. In `envs/dev/`, copy the example settings, set only
   `initial_images.migrate`, run `tofu init` with the `bootstrap` backend values, and apply.
6. **Database firewall.** Set `allow_all_azure_to_database = true` in `common/terraform.tfvars` and apply there. Start the firewall
   script from the next section in a second terminal. Without waiting for it, start the job:
   `az containerapp job start -g Sankrav-dev-Garage -n caj-garage-migrate-dev`
7. **Apps.** Set the API and web images and apply. When the firewall script has finished, complete the next section.
   Confirm `proxy_cidrs` on the live app: if the range is wrong, the web app refuses every request with status 400.

### Let the apps reach the database

Azure reports about 180 outbound addresses, and OpenTofu needs a minute or more for each rule. The script below adds 20 at once,
directly in Azure, in about 25 minutes. It never removes a rule. The migration and the apps can run meanwhile.

`allow_all_azure_to_database` covers that time. It lets every Azure customer reach the server's login, though only approved
identities can sign in. Do not leave it on, and do not use it for an environment with real customer data.

1. Run `python3 scripts/ops/database_firewall.py`. If it stops, run it again.
2. Put the `application_outbound_ips` line it prints in `common/terraform.tfvars` and apply there. The plan should only import.
   Then delete `common/firewall-import.tf`.
3. Once the apps exist, run the script again, because new apps can bring new addresses. If it adds any, repeat step 2. If not,
   just delete the import file.
4. Remove `allow_all_azure_to_database` and apply. The plan should remove only the `allow-all-azure` rule.

If Garage ever loses the database after an Azure change, repeat this: the addresses may have changed.

### Connect a web address

Do this for `web` (`garage.sankrav.com`) first, and for `receiver` (`garage-receiver.sankrav.com`) when sign-in is connected.

1. In DNS, add a `CNAME` record from the name to the web app's Azure address, and a `TXT` record named `asuid.<name>` with the value
   from `az containerapp show -g Sankrav-dev-Garage -n ca-garage-web-dev --query properties.customDomainVerificationId`.
   Do not add an IPv6 record.
2. Add `web` or `receiver` to `connected_addresses` and apply. Azure issues a free certificate, which can take several minutes.
3. Attach the certificate once. OpenTofu cannot do this for certificates that Azure issues:
   `az containerapp hostname bind -g Sankrav-dev-Garage -n ca-garage-web-dev --environment cae-sankrav-garage-dev --hostname <name> --certificate cert-garage-<web or receiver>-dev`
4. Add it to `active_addresses` and apply. Garage then refuses its old Azure address.
5. Update the `AZURE_DEV_TFVARS` secret.

### Connect sign-in

Until this is done Garage runs, but nobody can sign in.

1. Identity's Admin and Publisher must run in Azure. Connect the `receiver` address.
2. Save Garage's certificate for Publisher in the vault as `garage-publisher-certificate`: one PEM text with the certificate and its
   private key. Create it directly in the vault, so the key never touches a disk.
3. Set `publisher_origin` and apply. Garage now contacts Publisher with that certificate.
4. In Identity's Admin, request the server `garage-api-dev`, wait a minute and approve it. Identity approves a server only if its
   certificate contacted Publisher in the last five minutes. If it reports a certificate problem, check that the API is running.
5. Register `garage-web-dev`. Leave "Confirm that access changes were applied?" off: Garage does not send those confirmations and
   refuses a registration that asks for them. Sign-in opens by itself when Publisher activates the registration.
6. Identity approves a server for at most 30 days at a time. If the approval lapses, sign-in stops, so set a reminder. After
   replacing the certificate, restart the API.

See also [account operations](../../src/backend/sankrav-garage/identity/garage-account-operations.md).

## Releases

`.github/workflows/deploy.yml` prepares a release after every tested build of `main`. It plans infrastructure changes and lists the
new images in the run summary. Nothing changes until the reviewer of the `dev` environment approves. It then runs the database
migration, applies the plan, switches the API and the web app, and checks both. A failed migration leaves the apps alone. If an app
fails its check, both go back to their previous images. Last, it builds the Android app.

**To go back,** start the workflow by hand with the number of an earlier `main` build from the last 90 days. That changes only the
images, never the database, so every migration must also work with the previous version of the API.

The workflow stays off until these exist in GitHub. Create them in this order:

1. Environment `dev`, with a required reviewer and only the `main` branch allowed.
2. Secret `AZURE_DEV_TFVARS`: the full text of `envs/dev/terraform.tfvars`. It holds no password, but it does hold personal details.
   Update it whenever the file changes, or the next plan undoes that change.
3. Variables `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` and `AZURE_DEPLOY_CLIENT_ID`. The client IDs come from
   `tofu output github_client_ids` in `bootstrap/`.
4. Variable `AZURE_PLAN_CLIENT_ID`, which switches the workflow on. Set it only after the first deployment is finished.

The optional secret `DEV_APK_KEYSTORE` keeps the Android app's signature the same in every build. Put its fingerprint in
`android_certificate_sha256`, or sign-in cannot return to the app.

Logs are public, so they show only counts and names. The full plan is in the `tfplans-dev` storage container for 30 days.

## Another application on the shared server

1. Add its database to `databases` and its addresses to `application_outbound_ips` in `common/`.
2. Give it its own logins and connection limits. Its owner must revoke `CONNECT` on its database from `PUBLIC`: Garage's migration
   stops if Garage could open another application's database.
3. Compare the total of all connection limits with the server's `max_connections`, then adjust `connection_alert_threshold`.

A restart, a full disk or a heavy query affects every application on the server. Restoring a backup creates a new server, so one
application's data must be copied back from there.

## Logs and alerts

- Azure emails `alert_email` when an app restarts, or when the database runs short of disk, processor time or connections.
- The vault's access log is kept for 90 days in `stsankravgarageaudit`. After the first deployment, confirm that the
  `insights-logs-auditevent` container appears there.
- Nothing stores app logs yet. Watch them live with `az containerapp logs show --follow` or
  `az containerapp job logs show --follow`.

## Checks without Azure

```bash
bash .github/scripts/test-infrastructure.sh
bash .github/scripts/test-delivery-contracts.sh
docker build -f src/backend/sankrav-garage/Dockerfile.migrate -t garage-migration:test .
bash .github/scripts/test-migration-image.sh garage-migration:test
```

After changing a provider version, refresh the lock file for every platform in use:
`tofu providers lock -platform=linux_amd64 -platform=linux_arm64 -platform=darwin_arm64`.
