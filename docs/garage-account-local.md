# Local Garage with Sankrav Account

## Prepare a fresh development stack

Use Docker Compose 2.24.4 or later. Use an isolated database and a dedicated development certificate authority.
Never bind the development secrets or the Docker data volumes into a hosted environment.

In the matching Sankrav.Identity checkout with Garage support, run the following commands. When reusing
a local Identity stack, retain any other overlays it needs. The example assumes an unused project and ports.

```sh
bash scripts/dev/setup-local-https.sh
docker compose -p identity-local -f docker-compose.yml -f docker-compose.garage.yml --profile https up --build -d
python3 scripts/dev/prepare-garage.py identity-local "$HOME/.local/share/garage-private/identity"
```

The handoff directory must be new and its parent private. It holds the CA certificate, the Garage TLS
leaf and key, plus five Garage API credentials. Code exchange and invitation registration belong to
`garage-web-local`. Status queries, product signals and event delivery belong to `garage`. The Identity CA
private key stays in the Identity checkout. Do not commit or print any credential.

For manual browser use, map `garage.sankrav.test` and `accounts.sankrav.test` to 127.0.0.1 and trust the
development CA only in a test profile. The automated test below uses process-local DNS mappings and
certificate pins. It requires no changes to system DNS or trust.

In Garage, start the local stack with the overlay. Use a fresh project name and container prefix when
another Garage stack exists. The host needs free ports 443, 5432, 10010, 1026 and 8026. See
`docker-compose.yml` for the database, Azurite and Mailpit port overrides.

```sh
export GARAGE_CONTAINER_PREFIX=garage_account
export GARAGE_IDENTITY_DIR="$HOME/.local/share/garage-private/identity"
export IDENTITY_CLIENTS_NETWORK=identity-local_clients
docker compose -p garage-account -f docker-compose.yml -f docker-compose.identity.yml --profile full up --build -d
curl --cacert "$GARAGE_IDENTITY_DIR/ca.pem" --resolve garage.sankrav.test:443:127.0.0.1 https://garage.sankrav.test/health
```

Open `https://garage.sankrav.test`. Use synthetic accounts at `@sankrav.test`. Registration, invitations
and staff verification mail arrive in Identity Mailpit on port 8125. Garage Mailpit on port 8026 receives
customer mail. The local standalone web port has no HTTPS identity flow.

For Android App Links, set `ANDROID_PACKAGE` and `ANDROID_CERT_SHA256` before starting the web container.
Use the matching APK's SHA-256 signing certificate fingerprint, including colon separators. The local
HTTPS development variant uses `com.sankrav.garage.dev.cloud`. Run `./gradlew :app:signingReport` in
`src/mobile/android` for the debug fingerprint. The web server returns 404 for
`/.well-known/assetlinks.json` until both values are valid. Physical verification requires publicly
resolvable HTTPS and a trusted certificate. The local CA alone cannot prove App Links.

## Traffic and trust

- The public Caddy edge listens on loopback 443 and passes only web traffic to Express. Neither the API
  nor Express publishes a host port. The web proxy validates the incoming edge and host, strips supplied
  forwarding headers and sets the exact public host and HTTPS scheme. Both edges suppress request logs.
- The second Caddy container has no published port. It answers only the two signed delivery routes on
  `https://garage-receiver.sankrav.test` and forwards them to the API's private port 8081. The Identity
  worker resolves that name over the private clients network. The public edge rejects `/internal/*`.
- The API stays off the shared Identity network. A fixed TCP relay forwards only the issuer's TLS traffic.
  The API validates the issuer certificate using the development CA. It cannot receive a direct connection
  from another product's client container. Signed delivery validation still applies on the private receiver.
- Garage trusts only its two immediate proxy addresses. The local subnet is `172.30.76.0/24`, with dynamic
  allocation restricted to the upper half. If changing it, update both fixed addresses and proxy trust
  entries, including `TRUSTED_EDGE`.
- The API mounts only the five credentials and the CA certificate read-only and keeps its Data Protection keys in a separate,
  private named volume. Keep those keys when refreshing containers. Test and production require separate
  origins, keys, certificates and credentials.

## Real browser check

Run against disposable local projects only. This creates synthetic users and, with the optional switches,
a workshop and a staff invitation. The test launches a disposable Chromium profile, installs the PWA in
standalone mode and removes it at the end.

```sh
bun install --frozen-lockfile
bun x playwright install chromium
export IDENTITY_CERT_FILE="/absolute/path/to/Sankrav.Identity/.local-certs/accounts.sankrav.test.pem"
GARAGE_TEST_INVITE=1 bun tests/frontend/local-account.mjs
```

The default check verifies registration, guided Owner setup, one workshop create request and app return.
Add `GARAGE_TEST_CANCEL=1` to cancel once and check the typed details before continuing. Add
`GARAGE_TEST_EXISTING=1` to sign in again as the Owner from a separate browser context.

Add `GARAGE_TEST_SHARED_JOIN=1` to the invitation check to use a shared phone for the invitee.
The test must see a second, fresh Account sign-in after membership creation. It checks the resulting
workshop, Mechanic role and tab-only session. The script waits for a new authenticator time step before
each fresh sign-in.

For an isolated Garage edge, set `GARAGE_HTTPS_PORT` to its mapped loopback port. Set `IDENTITY_HTTPS_PORT` or `IDENTITY_MAIL_PORT` when using alternative host mappings for Identity's
8443 and 8125 ports. The issuer remains `https://accounts.sankrav.test:8443`.

Stop the example Garage containers with the following command. This keeps the development data and keys.

```sh
docker compose -p garage-account -f docker-compose.yml -f docker-compose.identity.yml --profile full down
```

## Verification on 21 December 2026

- Bun production build before the change measured 362.97 kB of main JavaScript and 440.62 kB initial
  total. Afterward, main JavaScript was 355.00 kB. The production browser bundle contained no Account
  client ID, local issuer address, credential name or retired credential endpoint.
- Tested on macOS with Chromium 151.0.7922.34, Docker Compose 5.5.0, PostgreSQL 17 and local Identity.
  The empty database ran the migration bundle and restricted-role grants. The API, migration and web
  containers built from their Dockerfiles. Public receiver requests returned 404. The association endpoint
  returned the configured Android package and debug signing fingerprint.
- Installed the desktop PWA and confirmed standalone display. A cross-origin cancellation preserved the
  same tab's storage. Real registration, verification through the local mail sink and authentication returned
  through bootstrap 200, start 200, callback 303, bootstrap 200 and complete 200. A worker-controlled reload
  preserved the session. API, sign-in and return URLs were absent from Cache Storage.
- The Android channel was exercised through the browser and API. Both silent success and a cancelled
  sign-in returned a one-use fragment. An unclaimed automatic navigation returned 204 and left the manual
  return link usable. Its direct destination served the no-app fallback. Exchange succeeded only once and
  replay returned restart. Web sign-out revoked both sessions for
  that central sign-in and the termination queue acknowledged the central request.
- With Identity preview.9, the email code verified the new account and immediately returned to Garage.
  Create workshop opened the authenticator setup page in the same tab. After one authenticator code and
  the recovery page, continuing to Garage opened the Owner job book without another sign-in prompt.
  There was exactly one workshop POST, with a unique request key and verified Owner session.
  Another run cancelled at authenticator setup, verified that all three fields remained editable, then
  retried successfully. A fresh browser context authenticated the returning Owner and opened the job book.
- A new mechanic registered through the invitation email in a second browser context, enrolled an
  authenticator, confirmed the handoff and opened the Owner's workshop from the web choice. The local
  invitation record was marked accepted. The Identity invitation journey requires enrolment even for a
  new non-Owner. Ordinary Garage sign-in requires a second factor only for Owner access.
- Repeated the invitation journey in shared-phone mode using Identity preview.8. The previous central
  session ended before the fresh MFA form opened. The mechanic authenticated again and reached the job
  book with a tab-only session and a string role of `Mechanic`. A separate callback check with a stopped
  upstream produced a static 502 response containing neither the test code nor the state.
- These checks do not verify an installed Android app, Android PWA, physical device links, hosted deployment,
  production vaults or a revocation latency percentile.
