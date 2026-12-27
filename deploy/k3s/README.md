# Garage on the cluster

Sankrav.Identity owns the [shared cluster and recovery procedures](https://github.com/chanakya-net/Sankrav.Identity/tree/main/infra/azure/platform).
For first installation see [Garage on Azure Dev](../../infra/azure/README.md#first-deployment).

## Release

Review the target main build and settings in [Release Garage](https://github.com/chanakya-net/Sankrav.Garage/actions/workflows/release-k3s.yml)
before approval. Keep migrations compatible with the running app. **Roll back to previous version** can
restore only the previous images and settings. The database stays migrated. After a failed rollout,
check the saved version against the schema before attempting rollback.

Build Android separately through **Native mobile** or `bun run --cwd src android:dev`.

## Checks

- Sign in on the web and in the Android app. Open a job with photos, and an old document link from an email.
- End a session of yours in the Identity portal. Garage must follow within a minute.
- This must print `200 200 204 204`. The last two are the addresses for Identity's messages:

  ```bash
  ask() { curl -sS --output /dev/null --write-out '%{http_code} ' "$@"; }
  ask https://garage.sankrav.com/
  ask https://garage.sankrav.com/api/identity/bootstrap
  ask --head https://garage-receiver.sankrav.com/internal/identity/events
  ask --head https://garage-receiver.sankrav.com/internal/identity/backchannel-logout
  ```

- Use the platform owner's [cluster access procedure](https://github.com/chanakya-net/Sankrav.Identity/tree/main/infra/azure/platform#use-the-cluster)
  for `kubectl logs deployment/api --namespace garage`. Confirm **Watch Platform Dev** alerts reach the operator.

## Stop and start

Use **Maintenance - stop everything** for downtime and **Maintenance - start again** to resume.
For an API-only restart run `kubectl delete pod --selector platform.sankrav.com/app=api --namespace garage`.

During an Identity outage expect immediate sign-in failures and existing sessions to pause after five minutes.
Restore Identity before asking staff to retry.

## Login keys, backup and restore

Preserve `/var/garage-keys`. Regeneration breaks active sign-ins, submitted forms and delayed phone sign-outs.
Use **Restore a product's files** in Sankrav.Identity with product `garage`. Include `garage/api` when releasing
a restored cluster. Verify the daily encrypted backup at 01:45 IST. Allow 14 days for disk recovery and
seven days for PostgreSQL or deleted photos.

## Settings

Budget database connections for overlapping deployments. Two API copies must fit within the 15-connection
allocation. Set `ANDROID_CERT_SHA256` to the stable Dev signing fingerprint for verified app returns.

## Connect Messages

Complete steps 1–4 before releasing Garage. Missing vault entries block secret synchronization.

1. In [Messages](https://messages.sankrav.com), approve and publish `garage_inrake_car` (access code),
   `garage_document_ready` (link) and `new_intake_vehicle` (job received) to `sankrav-garage`.
   Restart the API after later template changes.
2. Temporarily grant yourself Key Vault Secrets Officer on `kv-sankrav-garage-dev`.
   Run `python3 scripts/ops/vault_setup.py messages` privately, then remove the grant.
3. Apply `infra/azure/bootstrap/` only if the plan adds just the expected role assignments.
4. In Sankrav.Identity, add `calls: { broker/rabbitmq: [5671] }` and the four vault names to the API in
   `cluster/products/garage.yaml`. Add `garage/api: [5671]` to callers in `cluster/products/broker.yaml`.
   Run **Deploy Platform Dev → products**.
5. Release Garage. Check connectivity and templates without sending a message using
   `kubectl exec deployment/api --namespace garage -- dotnet Sankrav.Garage.Api.dll messaging-check`.

**Dev sends to real customer numbers.** Test-number overrides work only locally. Allow a minute between
messages to one number. To rotate credentials, repeat step 2 and restart the API after synchronization.

## Addresses and approval in Identity

Point `garage.sankrav.com` and `garage-receiver.sankrav.com` at the VM's current public IP.
Keep the `_acme-challenge.garage` and `_acme-challenge.garage-receiver` CNAMEs pointing to
`garage.acme.sankrav.com` and `garage-receiver.acme.sankrav.com` respectively for renewals.

After an address change request **change** on `garage-api-dev` in Identity Admin without editing its fields.
Renewal alone is insufficient. Have a second operator approve, republish `garage-web-dev` and sign in if prompted.
Check delivery of queued events.

## GitHub

Restrict `dev-k3s` to main with a required reviewer and no Azure identity. Match `K3S_API_URL`
and `K3S_CA_CERT` to Sankrav.Identity. Configure private access before setting `K3S_RELEASES=on`.

## Private Kubernetes access

Register peer `10.250.64.12/32`. In `dev-k3s` only, set secret `WG_PRIVATE_KEY` and variable
`WG_SERVER_PUBLIC_KEY`, then `K3S_PRIVATE_API_URL=https://10.250.64.1:6443` last.
Keep the public API URL and CA for probes and TLS.

Approve only reviewed main builds with release scripts and token helper compatible with the dispatch revision.
Runner scripts can access the peer key. Revoke it on suspected exposure. Check the peer mapping before approval
because failed logins can mark release history interrupted. Never rerun historical workflows.

On failure pause releases. Check UDP 51820, handshake and certificate. Follow the
[platform recovery guide](https://github.com/chanakya-net/Sankrav.Identity/tree/main/infra/azure/platform/wireguard).
Never fall back to a public Kubernetes endpoint.
