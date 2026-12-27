# Sankrav Garage

Garage is a standalone workshop job book. Keep it independent of Retail and Licensing. Use the source for current behavior and [AGENTS.md](AGENTS.md) for contribution rules.

## Build and test

Run these commands from the repository root. Install Python 3.9+, the pinned .NET SDK and Bun version, Docker with Compose, and JDK 21 plus the Android SDK for Android work.

```sh
python3 eng/bootstrap-packages.py
bun install --cwd src --frozen-lockfile
(cd src/backend && dotnet build Sankrav.Garage.slnx -c Release)
(cd src/backend && dotnet test --solution Sankrav.Garage.slnx -c Release --no-build)
bun run --cwd src lint:frontend
bun run --cwd src build:frontend
bun run --cwd src test:frontend
./src/node_modules/.bin/playwright install chromium
bun run --cwd src test:e2e
bun run --cwd src check:mobile
bun run --cwd src check:android
```

The backend integration suite starts PostgreSQL containers. Android device tests and release verification have additional prerequisites in the [mobile guide](src/mobile/README.md).

## Run Garage

- **Local HTTPS** — Prepare [Sankrav Identity](https://github.com/chanakya-net/Sankrav.Identity) first. Follow [local account setup](src/backend/sankrav-garage/identity/garage-account-local.md) with a fresh database. Keep development secrets and volumes out of hosted environments. See [package recovery](eng/identity-packages.md) and [customer messages](src/backend/sankrav-garage/README.md#customer-messages).
- **Azure Dev** — Start with [Azure setup](infra/azure/README.md), then follow [cluster releases and backups](deploy/k3s/README.md) and [account operations](src/backend/sankrav-garage/identity/garage-account-operations.md). Before approving a release, check registration, event delivery, persistent data-protection keys, migrations and the restricted database role.
- **Android** — Follow the [signing and device guide](src/mobile/README.md). Check App Links against the published signing fingerprint. Set up both ends of Firebase before testing push.

## Identity delivery operations

Use the [verified packages](eng/identity-packages.md) for local testing. Apply the additive SignalAttempts migration before starting updated workers.
Keep the additive schema during application rollback. Older workers may not respect parking. Pause delivery before rollback and verify pending IDs and due times before resuming.

Signal and review submissions can return 429 or 503. Keep the same ID and payload, observe Retry-After and leave protected operations pending. Credential refusals can be transient. Investigate repeated 401 or 403 responses before retrying. Twelve unsuccessful background attempts park the work.

Run `psql -X -f eng/check-identity-retries.sql` each minute against this product database under a monitoring role with read access. Route nonzero exits to the product on-call. Inspect `identity_signals` for `failed AND background_attempts>=12` using a restricted operator connection. Check credentials, product registration and Identity capacity, reconcile any uncertain commit, and respect the last server delay. Record the incident and intended item. After correcting the cause, run `psql -X -v signal_id=UUID -f eng/resume-identity-signal.sql` under the maintenance role. Require a successful exit. The script captures the matching ID internally. Verify a matching committed receipt and no pending duplicates. Never manually mark the work committed.
