# Garage Dev delivery

The operator owns bootstrap and the first deployment. Review [the access model](architecture_doc/architecture.md) before granting permissions on the shared resource group. All commands below start at the repository root and assume Bash, GitHub CLI, Azure CLI, PostgreSQL client tools, jq and OpenTofu 1.13.11.

## Offline checks

```bash
bash .github/scripts/test-delivery-contracts.sh
bash .tofu/scripts/validate.sh
docker build -f src/backend/sankrav-garage/Dockerfile.migrate -t garage-migration:test .
bash .github/scripts/test-migration-image.sh garage-migration:test
```

Use a clean checkout without local state or tfvars. Both roots initialize with locked providers and no backend. The database test runs PostgreSQL 17 without published ports and simulates the two Entra catalog functions. The negative test deliberately grants UPDATE on a frozen table and expects verification to reject it.

## First rollout

1. Keep `RELEASE_DEPLOYMENTS_ENABLED=false`. Check the current subscription and the immutable subject. Confirm that the environment, state storage and server belong to the expected estate.

```bash
group=intellibill-close-ring1
account=intellibillclosering1tf
pg=intellibill-close-ring1-pg-hyd
env_name=intelibill-dev-env
az account show --query '{subscription:id,tenant:tenantId,name:name}'
sub=$(az account show --query id -o tsv)
az group show -n "$group" --query location
az storage account show -g "$group" -n "$account" --query allowSharedKeyAccess
az postgres flexible-server show -g "$group" -n "$pg" --query '{fqdn:fullyQualifiedDomainName,version:version}'
domain=$(az containerapp env show -g "$group" -n "$env_name" --query properties.defaultDomain -o tsv)
gh api repos/chanakya-net/Sankrav.Garage/actions/oidc/customization/sub --jq .sub_claim_prefix
```

   The subject must match `bootstrap/identities.tf`. Check existing RBAC inheritance and the PostgreSQL connection budget. The two Retail pools and one Garage pool allow 36 connections before migration and operator sessions. Keep one API replica.

2. In GitHub, configure the `dev-infra` and `dev` environments with required reviewers and deployment branches limited to `main`. Restrict changes to delivery code through reviewed PRs. Set `GARAGE_DEV_WEB_HOST` to `sankrav-garage-dev-web.$domain` and `TOFU_DEV_PHOTO_STORAGE_ACCOUNT_NAME` to the selected account name for phone builds. Leave `TOFU_DEV_GARAGE_HOSTNAME` unset until the custom domain has a certificate.

3. For an empty bootstrap only, use a private temporary directory. Stop if either state container already exists and inspect the remote state first. The operator needs rights to create identities, a custom role, role assignments and containers, plus blob data access for state migration.

```bash
umask 077
work=$(mktemp -d)
cp .tofu/bootstrap/*.tf .tofu/bootstrap/.terraform.lock.hcl "$work/"
mv "$work/backend.tf" "$work/backend.disabled"
cp .tofu/bootstrap/terraform.tfvars.example "$work/terraform.tfvars"
# Set subscription_id and verify the resource names in this private file.
tofu -chdir="$work" init -lockfile=readonly
tofu -chdir="$work" plan -out=bootstrap.tfplan
tofu -chdir="$work" apply bootstrap.tfplan
mv "$work/backend.disabled" "$work/backend.tf"
backend=(-backend-config="subscription_id=$sub" -backend-config="resource_group_name=$group" -backend-config="storage_account_name=$account")
tofu -chdir="$work" init -migrate-state "${backend[@]}"
tofu -chdir="$work" output
az storage blob show --auth-mode login --account-name "$account" --container-name tfstate-garage-bootstrap -n bootstrap.tfstate --query properties.contentLength
```

   Verify the migrated state and retain it securely before removing the temporary local copies. Later bootstrap runs use `.tofu/bootstrap` directly with `init -reconfigure` and the same backend arguments.

4. Set the repository variables below. Copy the two write-capable client IDs into their respective GitHub environments only.

| Variable | Source |
| --- | --- |
| `AZURE_SUBSCRIPTION_ID`, `AZURE_TENANT_ID` | Checked Azure account |
| `AZURE_RESOURCE_GROUP`, `AZURE_STATE_STORAGE_ACCOUNT_NAME` | `$group` and `$account`. Set the state variable last, once dev state exists, to activate PR plans |
| `AZURE_CLIENT_ID_PLAN` | Bootstrap `plan_client_id` |
| `AZURE_CLIENT_ID_INFRA` | `dev-infra` environment, `infra_client_id` |
| `AZURE_CLIENT_ID_DEPLOY` | `dev` environment, `deploy_client_id` |
| `TOFU_DEV_POSTGRES_SERVER_NAME`, `TOFU_DEV_CONTAINER_APP_ENV_NAME` | `$pg` and `$env_name` |
| `TOFU_DEV_KEY_VAULT_NAME`, `TOFU_DEV_PHOTO_STORAGE_ACCOUNT_NAME` | Globally unique names matching dev tfvars |
| `TOFU_SECRET_OFFICER_OBJECT_IDS` | JSON array of authorized operator object IDs |
| `TOFU_DEV_BOOTSTRAP_IMAGE` | Verified public Garage web digest from step 5 |
| `TOFU_DEV_ENABLE_PUSH`, `TOFU_DEV_FIREBASE_PROJECT_ID` | Optional. Enable together after provisioning the Firebase credential |

5. After merge, run the full **Build** workflow on main. Verify all three scanned digests in the same successful attempt and make all three GHCR packages public. Confirm anonymous linux/amd64 pulls before setting `GHCR_PUBLIC=true`. Use the exact web digest for `bootstrap_image` and `TOFU_DEV_BOOTSTRAP_IMAGE`. A temporary web server serves static probe responses on port 8080 for the internal API. The deployment smoke check requires the API's JSON response and will reject that placeholder.

6. Copy `.tofu/envs/dev/terraform.tfvars.example` to the ignored `terraform.tfvars` beside it. Fill in the subscription, operator IDs and bootstrap digest, retaining both false switches. Grant the operator blob access to Garage dev state. Inspect every plan before applying.

```bash
dev=.tofu/envs/dev
tofu -chdir="$dev" init -lockfile=readonly "${backend[@]}"
tofu -chdir="$dev" plan -out=first.tfplan
tofu -chdir="$dev" apply first.tfplan
tofu -chdir="$dev" output
bash .tofu/scripts/check-container-app-egress.sh "$group" "$pg" "$env_name"
```

7. Generate independent keys out of band in the Garage vault. Use at least 32 random bytes encoded as base64 for `jwt-signing-key` and `documents-access-code-hmac-key`, and exactly 32 random bytes encoded as base64 for `rate-limiting-bucket-key`. Use a private file and `az keyvault secret set --file ... -o none` with no trailing newline. Never put values into tfvars, workflow variables, command history or logs. Optionally add `firebase-service-account-json`. Confirm the four `dotplus-smtp-*` names in `mail.tf` exist in the Retail vault. Set both `enable_app_secrets` and `enable_mail_delivery` true, plan again and apply the reviewed file. Allow time for RBAC propagation. Check `garage_hostname` against the Android host.

8. Run the SQL bootstrap from an approved network as the shared server's Entra administrator. Coordinate any temporary IP rule with the Retail operator and remove it immediately afterward. Use a subshell to discard the token.

```bash
(
  set -eu
  export PGHOST="$(tofu -chdir="$dev" output -raw postgres_host)"
  export PGSSLMODE=verify-full PGSSLROOTCERT=system
  export PGPASSWORD="$(az account get-access-token --resource https://ossrdbms-aad.database.windows.net --query accessToken -o tsv)"
  psql -X -w -d postgres -U "${PGUSER:?Set the Entra admin role}" \
    -v app_dev_oid="$(tofu -chdir="$dev" output -raw app_dev_oid)" \
    -v mig_dev_oid="$(tofu -chdir="$dev" output -raw mig_dev_oid)" \
    -f scripts/db/bootstrap-environment-databases.sql
)
```

9. Set the state variable, run **Dev OIDC smoke test** and review the results. Enable `RELEASE_DEPLOYMENTS_ENABLED=true`. Dispatch **Infra and App Deployment** with `deploy-dev-all` on the same main commit as the full build. Approve `dev-infra` if there are changes and `dev` after reviewing the digest table. The migration job checks effective runtime privileges before the app update. From a controlled session with the runtime identity, run `psql -X -w -d sankrav_garage_dev -U id-garage-app-dev -f scripts/db/verify-dev-runtime-isolation.sql` with a fresh token and verified TLS. Test public `/health`, verification email delivery, sign-in, photo upload and signed preview, PDF receipts, and the installed Android APK. Check forwarded addresses against known ingress networks before enabling additional CIDRs.

## Routine operations

Use `deploy-dev-apps` for selected components and `apply-dev-infrastructure` for infrastructure alone. API selection always includes migration. A full deployment needs one current manifest. Trigger Build manually if the most recent commit produced a partial or expired manifest. A failed smoke test restores touched images in reverse order. Review revision status and job executions if rollback fails. Migrations are forward-only, so use backward-compatible changes. For a plan mismatch, restart the review and inspect a private local plan. Disable deployments with the switch before performing recovery. DNS cutover, production, signed store releases and telemetry export remain separate.
