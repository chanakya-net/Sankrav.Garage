# Garage on the cluster

Garage Dev runs on the Sankrav k3s cluster, on one VM in Azure at `20.207.103.206`. The cluster itself, its backups and its watch belong
to [Sankrav.Identity](https://github.com/chanakya-net/Sankrav.Identity) (`infra/azure/platform/README.md`). The database, photos and
vault are in Azure: see [Garage on Azure Dev](../../infra/azure/README.md).

"Release" below is the workflow **Release Garage** here. It shows what it will do and then waits for approval (environment `dev-k3s`).

| File | Contents |
|---|---|
| `api.yaml` | The API and its background work, with its settings. Port 8080 is for the site, 8081 only for messages from Identity |
| `web.yaml` | The web app. Only it gets requests from outside, and it passes them on to the API |
| `release.sh` | What Release runs after approval |
| `release-lib.sh` | What the releases of all products have in common. The original is in Sankrav.Identity |
| `prepare-release.sh` | Finds the newest build and shows what will change, before the approval. The original is in Sankrav.Identity |
| `find-images.sh` | Finds the images that the tested build of a commit published |

## Release

1. Open **Actions**, **[Release Garage](https://github.com/chanakya-net/Sankrav.Garage/actions/workflows/release-k3s.yml)**, **Run
   workflow**. **Release newest version** is already chosen.
2. Read what runs now, what will run and what is new. Then approve.

It takes the newest build of main. If that build still runs, it waits. If the build failed, it stops. After the approval it updates the
database first, and does not touch the apps if that fails. Then it starts the new version and asks for Garage's pages. If an app does not
start or does not answer, the versions from before come back.

**To go back,** choose **Roll back to previous version** on the same page. It puts back the images and settings from before the last
release. It goes one version back, and only a new release makes another one possible.

**Every database change must also work with the version that runs when it is released,** because a rollback leaves the database as it is.
Remove a column or table only when the version that runs no longer uses it. If a release updates the database and then fails, only the
version that runs stays saved, because an older one may not fit the database any more.

The Android app for Dev is separate. Start **Native mobile** by hand, or build it with `bun run --cwd src android:dev`.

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

- For the logs, open a shell for the cluster as described in **Use the cluster** in Sankrav.Identity:
  `kubectl logs deployment/api --namespace garage`.
**Watch Platform Dev** in Sankrav.Identity checks Garage's address, certificate, disk and daily backup, and emails when something is wrong.

## Stop and start

- **Stop:** choose **Maintenance - stop everything**. Garage is down until you start it again.
- **Start again:** choose **Maintenance - start again**. It starts the version that ran last.
- Restarting only the API: `kubectl delete pod --selector platform.sankrav.com/app=api --namespace garage`.
- After a restart of the VM, Garage starts by itself.

If Identity does not answer, nobody can sign in, and after 5 minutes Garage also refuses people who are signed in, because it cannot check
their sessions. They stay signed in and can go on when Identity is back.

## Login keys, backup and restore

The login keys protect sign-ins that are under way, every form, and sign-outs that a phone sends later. They are in `/var/garage-keys`, on
the product's own disk on the VM. The API does not start without them, because it would make new ones and break all of that. It makes the
next key itself when the old one is about to end, and looks for new files only once a day.

The platform saves the disk every day at 01:45 in India, encrypted, for 14 days. To restore it, follow **Restore a product's files** in
Sankrav.Identity with the product `garage`. After a restored cluster, release the app `garage/api` as described there.

PostgreSQL has its own backups for 7 days, and deleted photos can be restored for 7 days. See the Azure guide.

## Settings

Settings are in `api.yaml` and `web.yaml`, and reach the cluster with the next release. Secrets are in the vault. The cluster copies only
the names that `cluster/products/garage.yaml` in Sankrav.Identity lists, and the API reads them when it starts.

| Setting | Value and reason |
|---|---|
| `GarageIdentity__Publisher` | `https://identity-publisher.sankrav.com`. The API fetches its sign-in settings there whenever it starts |
| `API_ORIGIN`, `RECEIVER_TARGET` | `http://api:8080` and `http://api:8081`. Only the web app reaches them |
| `TRUSTED_EDGE`, `Proxy__KnownNetworks__0` | `10.42.0.0/24`, the cluster's pods |
| `Proxy__ForwardLimit` | `1`: only the web app is in front of the API |
| `Database__MaxPoolSize` | `6`. During a release two copies overlap, and `garage_app` may open only 15 connections |
| `ANDROID_CERT_SHA256` | Empty, so sign-in cannot return to the Android app by itself. Set the fingerprint of the fixed Dev signing key |

## Connect Messages

Garage sends its WhatsApp messages through Sankrav Messages, which runs on the same cluster. Do these steps in this order. A release before
step 4 fails, and the version from before comes back.

1. In [Messages](https://messages.sankrav.com), the application `sankrav-garage` must be ready, and three templates must be approved and published to
   it: `garage_inrake_car` for the access code, `garage_document_ready` for the link and `new_intake_vehicle` for the job received
   message. The settings `Messaging__TemplateNames__…` in `api.yaml` tell Garage the two IDs that differ from its own names. The API reads
   the templates only when it starts, so restart it after publishing one later.
2. Give your account the "Key Vault Secrets Officer" role on `kv-sankrav-garage-dev` and run
   `python3 scripts/ops/vault_setup.py messages` in your own terminal. It asks for each value by name. Remove the role afterwards.
3. Apply `infra/azure/bootstrap/`. It lets the cluster read the four new names. The plan must only add role assignments.
4. In Sankrav.Identity, add `calls: { broker/rabbitmq: [5671] }` and the four names to `api` in `cluster/products/garage.yaml`, and
   `garage/api: [5671]` to the callers in `cluster/products/broker.yaml`. Then run **Deploy Platform Dev** with `products`. While one of
   the names is missing in the vault, the cluster copies no newer secret for the API.
5. Release Garage. Then check the connection and the three templates, which sends nothing:
   `kubectl exec deployment/api --namespace garage -- dotnet Sankrav.Garage.Api.dll messaging-check`.

Messages go to the customer's own number here, also on Dev. The setting for a test number works only on a developer's computer. Messages
sends one number at most one message a minute on Dev, so the second message of an intake arrives about a minute later.
`Messaging__CaCertificateFile` stays empty, because the certificates are ones that everyone trusts.

To replace the credentials, run step 2 again with the new ones and restart the API once the cluster has copied them.

## Addresses and approval in Identity

- `garage.sankrav.com` and `garage-receiver.sankrav.com` are `A` records for `20.207.103.206`.
- `_acme-challenge.garage` and `_acme-challenge.garage-receiver` are `CNAME` records to `garage.acme.sankrav.com` and
  `garage-receiver.acme.sankrav.com`. The cluster renews its certificates with them, so they stay for good.
- Identity sends events and sign-out notices only to the address that was approved for the server `garage-api-dev`. If the address ever
  changes, request a **change** of that server in Identity's Admin without changing its fields. "Renew" does not work then. A second
  operator approves it, and then `garage-web-dev` is published again. Sign in once when Admin asks for that. Until then the events wait at
  Identity and arrive late, not never.

## GitHub

- The environment `dev-k3s` has a required reviewer and allows only the `main` branch. Its variables `K3S_API_URL` and `K3S_CA_CERT` have
  the same values as in Sankrav.Identity. Set up [private Kubernetes access](#private-kubernetes-access) too. It must never get an Azure identity.
- The repository variable `K3S_RELEASES` must be `on`, or Release does nothing.

## Private Kubernetes access

Use the usual release or rollback from main. The approved job in `dev-k3s` uses peer `10.250.64.12/32`. Keep `K3S_API_URL` public for HTTPS probes and TLS identity. Keep `K3S_CA_CERT` unchanged.
The operator registers the peer first, sets the environment secret `WG_PRIVATE_KEY` and variable `WG_SERVER_PUBLIC_KEY`,
then selects `K3S_PRIVATE_API_URL=https://10.250.64.1:6443` last. Keep both new variables at environment level only. Only Kubernetes traffic takes the tunnel.
Private releases require a main ancestor whose release script, library and token helper match the dispatch revision.
If they differ, review and build a compatible version. Rollback uses main scripts with saved settings and images.
Approve only trusted application commits. Scripts on this sudo-enabled runner could read the active peer key.
Revoke it if exposure is suspected. Check the peer registration and environment settings before approval because a failed release login can mark history as interrupted.

Each approved job checks the private connection and cluster identity before making changes.
If it fails, check the peer mapping, UDP 51820, handshake and certificate. There is no automatic retry over the public route.
Missing private settings stop the job before migrations or deployment. Pause releases and repair the tunnel.
Never rerun a historical workflow. Follow the [platform recovery guide](https://github.com/chanakya-net/Sankrav.Identity/tree/main/infra/azure/platform/wireguard).
