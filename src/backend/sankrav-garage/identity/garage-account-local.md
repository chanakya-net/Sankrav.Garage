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
development CA only in a test profile. Or run `bun scripts/identity/local-garage-window.mjs`, which opens a
temporary browser window that does both and changes nothing on the computer.

In Garage, create a private `.env` from `src/backend/.env.example` if it does not exist, then start the local stack with the overlay. Use a fresh project name and container prefix when
another Garage stack exists. The host needs free ports 443, 5432, 10010, 1026 and 8026. See
`docker-compose.yml` for the database, Azurite and Mailpit port overrides.

```sh
python3 eng/bootstrap-packages.py
export GARAGE_CONTAINER_PREFIX=garage_account
export GARAGE_IDENTITY_DIR="$HOME/.local/share/garage-private/identity"
export IDENTITY_CLIENTS_NETWORK=identity-local_clients
docker compose --env-file .env -p garage-account -f src/backend/docker-compose.yml -f src/backend/docker-compose.identity.yml --profile full up --build -d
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

## Stop the stack

Stop the example Garage containers with the following command. This keeps the development data and keys.

```sh
docker compose --env-file .env -p garage-account -f src/backend/docker-compose.yml -f src/backend/docker-compose.identity.yml --profile full down
```
