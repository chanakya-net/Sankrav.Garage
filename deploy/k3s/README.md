# Garage on the cluster

Garage Dev runs on the Sankrav k3s cluster, on one VM in Azure at `20.207.103.206`. The cluster itself, its backups and its watch belong
to [Sankrav.Identity](https://github.com/chanakya-net/Sankrav.Identity) (`infra/azure/platform/README.md`). The database, photos and
vault are in Azure: see [Garage on Azure Dev](../../infra/azure/README.md).

"Platform" below is the workflow **Deploy Platform Dev** in Sankrav.Identity (environment `dev-platform`). "Release" is **Release Garage
on k3s** here (environment `dev-k3s`). Both show what they will do and then wait for approval.

| File | Contents |
|---|---|
| `api.yaml` | The API and its background work, with its settings. Port 8080 is for the site, 8081 only for messages from Identity |
| `web.yaml` | The web app. Only it gets requests from outside, and it passes them on to the API |
| `release.sh` | What Release runs after approval |
| `find-images.sh` | Finds the images that the tested build of a commit published |

## Release

1. Wait until the main build of the commit is green.
2. Start Platform with `migration`, the product `garage` and the full commit ID. Compare what it shows, then approve. Never use
   `check-database` with a commit from before this folder existed: those images do not know the check and would migrate instead.
3. Start Release with `release` and the same commit. It stops if the migration of that commit has not succeeded.

At the end, Release asks for Garage's pages. If an app does not start or does not answer, the versions from before come back.

**To put an earlier version back,** start only Release, with the commit of that version. The database stays as it is, so every migration
must also work with the previous version of the API.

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

- **Stop:** start Release with `stop-all` and leave the commit empty. Garage is down until the next release.
- **Start again:** start Release with `release` and the commit that ran before.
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

**Messages is not connected yet,** so Garage sends no WhatsApp messages. The settings are listed under **Customer messages** in the
[backend guide](../../src/backend/sankrav-garage/README.md#customer-messages). RabbitMQ and Messages run on the same cluster. RabbitMQ
cannot be reached from outside, so the platform in Sankrav.Identity must first allow `garage/api` to reach `broker/rabbitmq`.
`Messaging__CaCertificateFile` stays empty, because their certificates are ones that everyone trusts.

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
  the same values as in Sankrav.Identity. It must never get an Azure identity.
- The repository variable `K3S_RELEASES` must be `on`, or Release does nothing.
