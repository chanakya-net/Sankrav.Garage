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

Keep the public edge on loopback and test that it rejects `/internal/*`. Route only signed deliveries through
`https://garage-receiver.sankrav.test` on the private clients network. Keep API ports unpublished and the API
off the shared network. Preserve the issuer-only TLS relay and certificate validation.

When changing `172.30.76.0/24`, reserve the fixed addresses outside the dynamic range. Update both proxy
addresses and their trust entries, including `TRUSTED_EDGE`. Disable request logging on both edges to
protect callbacks. Keep the private Data Protection volume across restarts and isolate credentials by environment.

## Stop the stack

Stop the example Garage containers with the following command. This keeps the development data and keys.

```sh
docker compose --env-file .env -p garage-account -f src/backend/docker-compose.yml -f src/backend/docker-compose.identity.yml --profile full down
```
