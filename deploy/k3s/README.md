# Move Garage from Container Apps to the cluster

"Old" is Azure Container Apps, "new" is the cluster. Both use the same database, photos, vault and addresses, so sessions and links stay
valid on either side. The owner does every step. "Platform" is the workflow **Deploy Platform Dev** in Sankrav.Identity (environment
`dev-platform`), "Release" is **Release Garage on k3s** here (environment `dev-k3s`). Both show what they will do and then wait for
approval.

| Part | Expected interruption |
|---|---|
| Preparation and rehearsal | None |
| Switch: the site and the app | None planned. Both sides answer while DNS changes |
| Switch: events and sign-out notices from Identity | From the DNS change of `garage-receiver` until Garage is published again, about 20 minutes. They wait at Identity and arrive late, not never. Garage itself asks Identity about each session at least every 5 minutes |

**Identity moves first.** Start only when Identity's own switch is finished and stays: the new Garage uses the new Publisher at
`https://identity-publisher.sankrav.com`, and the last part of the switch publishes Garage again.

## What differs from Container Apps

| Setting | Old | New |
|---|---|---|
| `GarageIdentity__Publisher` | Publisher's address in Container Apps | `https://identity-publisher.sankrav.com` |
| `API_ORIGIN`, `RECEIVER_TARGET` | The API's addresses in Container Apps | `http://api:8080` and `http://api:8081`. Only the web app reaches them |
| `TRUSTED_EDGE`, `Proxy__KnownNetworks__0` | `100.100.0.0/17` | `10.42.0.0/24`, the cluster's pods |
| `Proxy__ForwardLimit` | `2`: the web app and Azure's proxy | `1`: the web app |
| `AZURE_AUTHORITY_HOST`, `AZURE_FEDERATED_TOKEN_FILE`, `AZURE_TENANT_ID` | Not needed | Sign-in with the pod's own token |
| Login keys (`/var/garage-keys`) | File share `garage-keys` | The product's own disk on the VM, with a daily backup. The API does not start without them |

Everything else is the same, also what is missing: `ANDROID_CERT_SHA256` is empty, so sign-in cannot return to the Android app by itself,
and there are no settings for Sankrav Messages, so Garage sends no WhatsApp messages. To connect Messages, use its public address:
`Messaging__CaCertificateFile` stays empty, because that address has a certificate that everyone trusts.

## Where both sides could act

| Part | What happens with two | What prevents a problem |
|---|---|---|
| Account work: ended sessions, invitations, events | Only one side works at a time | A lease in the database |
| Expired approvals and document links | Each row is changed once | Row locks. The old and new copy overlap in every release on Container Apps too |
| Clean-up of photos, documents and sign-in records | Both delete the same leftovers. Safe | Only files older than a day without a record are deleted |
| Emails to customers | Sent once, by the side that took the request. They wait in its memory | Stop an app only when DNS has moved for 10 minutes |
| Login keys | Each side could make its own new key. The other one could not read what it protects | `keys.sh` makes both folders equal and says when the next new key can be made. Be finished before that day |
| Database connections | Each API uses up to 6 of the 15 that `garage_app` may open | Do not release twice while the old API runs, because an update starts a second copy |
| Settings from Publisher | Both load the same registration. Safe | Nobody publishes Garage until the switch says so |
| Migrations | Two workflows could change the database | `deploy.yml` is off from the preparation on |
| Old release workflow | It would change the old apps again | The same |
| A restored or restarted VM | It starts Garage again, even after going back | Harmless while DNS leads to the old side. `stop-all` ends it |

## Commands for the old side

Run them in Bash. An error is never proof that something stopped.

```bash
group=Sankrav-dev-Garage
new_address=20.207.103.206
apps="$(az group show --name "$group" --query id --output tsv)/providers/Microsoft.App/containerApps"
old_address=$(az containerapp show --resource-group "$group" --name ca-garage-web-dev --output tsv \
  --query properties.configuration.ingress.fqdn)
echo "${old_address:?}"
old() { az rest --method post --url "$apps/ca-garage-$1-dev/$2?api-version=2026-07-01"; }
state() {
  az containerapp show --resource-group "$group" --name "ca-garage-$1-dev" --query properties.runningStatus --output tsv
  az containerapp revision list --resource-group "$group" --name "ca-garage-$1-dev" --all --query "[].[name, properties.replicas]" \
    --output tsv
}
# Asks one side, whatever DNS says. Must print 200 200 204 204. The last two are the addresses for Identity's messages.
answers() {
  ask() { curl -sS --output /dev/null --write-out '%{http_code} ' --connect-to "$1:443:$2:443" "https://$1$3" "${@:4}"; }
  ask garage.sankrav.com "${1:?}" /
  ask garage.sankrav.com "$1" /api/identity/bootstrap
  ask garage-receiver.sankrav.com "$1" /internal/identity/events --head
  ask garage-receiver.sankrav.com "$1" /internal/identity/backchannel-logout --head
  echo
}
open_runs() {
  gh api --paginate "repos/chanakya-net/Sankrav.Garage/actions/workflows/$1/runs?per_page=100" \
    --jq '.workflow_runs[] | select(.status != "completed") | "\(.id) \(.status)"'
}
old_jobs() {
  az containerapp job execution list --resource-group "$group" --name caj-garage-migrate-dev --output tsv \
    --query "[].[name, properties.status, properties.startTime]"
}
```

`old web stop` stops an app and `old web start` starts it. An app is stopped when `state web` prints `Stopped` and every revision has 0
replicas.

## Preparation

Garage and Retail share steps 1 to 3 and 5: one run of `products` sets up both, and it stops at the first one that is not ready. So do
these steps for both before the first run. If only one of them is ready, merge only its file in `cluster/products/`.

1. **Azure identities.** Apply `infra/azure/bootstrap/`. The plan must add exactly 12 things: one identity, its permission for each of the 8
   secrets, and 3 trust rules. Do the same for Retail, as its own `deploy/k3s/README.md` says. Put both outputs
   `cluster_secrets_client_id` into `garage.yaml` and `retail.yaml` in `infra/azure/platform/cluster/products/` of Sankrav.Identity, with
   one pull request.
2. **Database.** Both products need the same single firewall rule, and it belongs to this repository. In
   `infra/azure/common/terraform.tfvars`, add `platform = ["20.207.103.206"]` to `application_outbound_ips`, and apply there. The plan must
   add exactly one firewall rule. If the rule already exists, the plan must show no changes.
3. **DNS.** Add these four records. They let the cluster get its certificates before the move, and stay for good:

   | Name | Type | Target |
   |---|---|---|
   | `_acme-challenge.garage` | CNAME | `garage.acme.sankrav.com` |
   | `_acme-challenge.garage-receiver` | CNAME | `garage-receiver.acme.sankrav.com` |
   | `_acme-challenge.retail` | CNAME | `retail.acme.sankrav.com` |
   | `_acme-challenge.retail-receiver` | CNAME | `retail-receiver.acme.sankrav.com` |

   Write down the records of `garage` and `garage-receiver`: type, target, proxy setting and time to live, which must be 300 seconds or
   less. They do not change yet.
4. **GitHub.** Create the environment `dev-k3s` in this repository, with a required reviewer and only the `main` branch allowed. Give it
   the variables `K3S_API_URL` and `K3S_CA_CERT` with the same values as in Sankrav.Identity, but no Azure identity. Set the repository
   variable `K3S_RELEASES` to `on`.
5. **Namespaces.** Platform, `rules`, then `products`. It ends when all addresses of both products have a certificate and the secrets are
   copied.
6. **Old release workflow.** Turn it off with `gh workflow disable deploy.yml`. Cancel the runs that wait for approval, with
   `gh run cancel`, and let one that already changes something finish. Go on when `open_runs deploy.yml` prints nothing and `old_jobs`
   shows none that runs. This also ends the automatic builds of the Android app, see **After the switch**.
7. **Commit.** Choose the newest commit of `main` with a green build. Everything below uses this one commit. Never use `check-database`
   with a commit from before this folder existed: those images do not know the check and would migrate instead.
8. **Database work.** Platform with the product `garage` and the commit: first `check-database`, then `migration`. If the first one fails,
   stop: neither a migration nor a release can work.
9. **Login keys.** See the next section.

### Copy the login keys

They protect sign-ins that are under way, every form, and sign-outs that a phone sends later. `keys.sh` copies every file that the API
reads, keys and also revocations, and compares both folders by their contents. It prints names and dates, never contents.

Give your account the role "Storage File Data Privileged Reader" on `stsankravgaragekeys`. Azure can take a few minutes to activate it.
Open a shell for the cluster as described in **Use the cluster** in Sankrav.Identity, and run this from the main folder of this repository.
`API_IMAGE` is the image with `/api@` that the build of the commit shows:

```bash
export API_IMAGE=ghcr.io/chanakya-net/sankrav.garage/api@sha256:DIGEST
deploy/k3s/keys.sh sync
```

- The first line must say `Cluster: 0 files`. If not, find out where those files come from before you go on.
- At the end it must say that both folders have the same files, and show a key in use.
- Write down the date after **The next new key can be made from**. From then on, each side can make a key that the other one does not have.
  The date must be at least 14 days away. If it is sooner, wait until the old side has made its new key, and run `sync` again.

`deploy/k3s/keys.sh compare` checks both folders again and changes nothing. Both commands start a small pod that never becomes ready, so it
gets no requests while the API runs. Keep the role until you no longer want to go back, then remove
it.

## Rehearsal without public traffic

Both APIs work on the real data from here on, which is safe. Nobody publishes Garage yet.

1. Release, `release`, with the commit. At the end it asks the new side for its pages at the VM's own address. That does not prove that
   sign-in works: only step 3 shows that the API got its settings from the new Publisher.
2. `answers "$old_address"` and `answers "$new_address"` must both print `200 200 204 204`.
3. Add `20.207.103.206 garage.sankrav.com` to `/etc/hosts` on your computer, and restart the browser. You must still be signed in. Sign
   out, and sign in again: that proves the settings from the new Publisher. Open a job with photos, add a photo, make a document as PDF and
   send its access code by email to yourself.
4. Remove the line from `/etc/hosts` and restart the browser. The old side must still work, with the same session.

## Switch

First arrange the second operator for step 5.

1. `deploy/k3s/keys.sh compare` must say that both folders have the same files. If not, run `sync`. If the new side has a file that the old
   one lacks, that needs the role "Storage File Data Privileged Contributor". If it copied something to the cluster, restart the new API
   with `kubectl delete pod --selector platform.sankrav.com/app=api --namespace garage`, because a running API looks only once a day.
2. `answers "$new_address"` must print `200 200 204 204`. At the DNS provider, replace the `CNAME` of `garage` with an `A` record for
   `20.207.103.206`, with 300 seconds and without the proxy.
3. Wait until `dig +short garage.sankrav.com @1.1.1.1` and `@8.8.8.8` show only the new address, and then 10 more minutes. Sign in on the
   web and in the Android app. If something is wrong, go back now: events from Identity still reach the old side.
4. Do the same with `garage-receiver`. **From here on, Identity refuses to send events,** because it sends them only to the address that
   was approved for this server.
5. When `dig` shows only the new address for `garage-receiver` too, open Identity's Admin. Request a **change** of the server
   `garage-api-dev` without changing its fields. "Renew" does not work, because the addresses are different. A second operator approves
   it and compares the address: `20.207.103.206` for both.
6. Publish `garage-web-dev` again in Admin, and sign in to Garage once when it asks for that. Only this step tells Identity's Worker the
   new address. `204` from `answers` proves the way to Garage, not that Identity may use it.
7. Sign out in another product, or end a session of yours in the Identity portal. Garage must follow within a minute. In Admin, no event
   for Garage may be waiting any more. An event that failed several times can wait longer until its next attempt.
8. `old web stop` and `old api stop`, and check both with `state`.

## After the switch

- Sign in on the web and in the Android app, open an old document link from an email, and approve an estimate as a customer.
- In the shell for the cluster, `kubectl logs deployment/api --namespace garage` shows no new kind of warning.
- The next day, `platform.sh check` must still say `OK`. It includes the first backup of the login keys.
- `deploy.yml` stays off for good, because it would change the old apps. It was also what built the Android app for Dev. Until that has its
  own workflow, build it with `bun run --cwd src android:dev`.
- Changes in `infra/azure/envs/dev` need the old apps removed from it first.
- Run `deploy/k3s/keys.sh compare` once more. Its date is the last day on which going back is simple.
- Keep the stopped apps until you no longer want to go back. Then the old Publisher is no longer needed by Garage either.

A normal release from now on: wait for the green build, Platform `migration` with `garage` and the commit, then Release with the same
commit.

## Going back

This works only as long as all of these are true:

- The old Publisher still runs. The old API gets its sign-in settings from there when it starts.
- The database still fits the old version.
- The old side's certificates are valid. They end on 22 June 2027, and are renewed only while DNS leads there.

Leave out the steps for parts that you had not reached. If the VM does not answer, use the next section instead.

1. Cancel the runs of `release-k3s.yml` that wait for approval, and let one that already changes something finish.
2. `deploy/k3s/keys.sh compare`, before the old API starts. If the folders differ, run `sync`, with the role "Storage File Data Privileged
   Contributor". Go on only when both are the same.
3. `old api start` and `old web start`. Go on when `answers "$old_address"` prints `200 200 204 204`.
4. Put the old DNS records of `garage` and `garage-receiver` back as you wrote them down. Wait until `1.1.1.1` and `8.8.8.8` show the old
   target, and then 10 more minutes. Sign in once more.
5. **Identity's Admin.** If the change of `garage-api-dev` still waits for approval, withdraw it. If it was approved, request another change
   with the same fields. The second operator compares it with the old address, the one that `dig` shows now, and approves. Then publish
   `garage-web-dev` again and sign in once. Until then Identity's events wait, as in the switch. Check with a sign-out in another product
   that Garage follows, and that no event for Garage is waiting.
6. Release, `stop-all`. Its job **Release after approval** must have succeeded, not been skipped. Then
   `gh variable set K3S_RELEASES --body off`.
7. `gh workflow enable deploy.yml`.

### Going back when the VM does not answer

Identity runs on the same VM. Without it nobody can sign in, and after 5 minutes Garage also refuses people who are signed in, because it
cannot check their sessions. They stay signed in and can go on when Identity is back. So at the same time, follow **Going back when the
VM does not answer** in `deploy/k3s/README.md` of Sankrav.Identity.

1. At once: steps 3 and 4 above, without the sign-in. They need neither the VM nor Identity, but the old Publisher must run.
2. The keys cannot be compared now. Before the date that you wrote down, both sides have the same ones. After it, the new side may have used
   a key that the old one lacks: a sign-in that was under way must start again, a form must be opened again, and a sign-out that a phone
   sends later may not work.
3. When Identity answers again: sign in, then do step 5 above. Events and sign-outs arrive only after that.
4. When the VM is back, it starts Garage again. That is safe while DNS leads to the old side. Do steps 1, 6 and 7 above, in this order.
   `deploy.yml` stays off until `stop-all` has succeeded.
