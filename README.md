# Sankrav Garage

Sankrav Garage is a mobile-first workshop job book for managing vehicle intake, workshop work, customer approvals and handover. It provides a .NET API, an installable Angular PWA and a native Android app. Garage is a standalone product: it does not reference Sankrav Retail or Licensing assemblies.

## Features

- Workshop setup, staff invitations, roles and permissions, workshop switching and sign-out.
- Customer and vehicle records, job book, guided intake, rough estimates, notes and photos.
- Work lines, labour and parts usage, estimates, customer approvals, work completion, reopening and delivery.
- Intake receipts and customer documents, PDF preview and sharing, access codes, expiry and revocation.
- Alerts, optional Android push notifications, localized interfaces in nine languages and foldable-aware Android layouts.
- Offline queuing for supported notes and photos, with visible retry and recovery; operations requiring live authorization remain online.
- Workshop data isolation with PostgreSQL row-level security, restricted database roles, redacted logs and protected API responses.

See the [backend](src/backend/sankrav-garage/README.md), [PWA](src/frontend/sankrav-garage/README.md), and [Android](src/mobile/README.md) guides for details and limitations.

## Dependencies

- **[Sankrav Identity / Sankrav Account](https://github.com/chanakya-net/Sankrav.Identity)** provides registration, sign-in, invitations, MFA and account lifecycle. Garage has no independent identity provider. Its API uses the pinned Identity SDK packages in `eng/identity` and a confidential Garage registration; the web and Android clients do not receive Identity credentials. Deploy and configure a compatible Identity service before exercising real sign-in.
- **Sankrav Messages** sends WhatsApp messages to customers. Optional and off by default; the API uses the pinned packages in `eng/messaging`. See [Customer messages](src/backend/sankrav-garage/README.md#customer-messages).
- **PostgreSQL** stores application data. The migration identity owns schema changes; the runtime identity has restricted access. Local integration tests use Testcontainers and Docker.
- **Azure Blob Storage** stores job photos; local development can use Azurite. SMTP delivers customer documents and approvals; local development can use Mailpit. Firebase Cloud Messaging is optional for Android push.
- The PWA uses Angular, Bun and Node.js. Android uses Kotlin, Jetpack Compose, JDK 21 and the Android SDK. The .NET SDK version is pinned in [global.json](src/backend/global.json).

## Repository layout

- `src/backend/` — .NET solution, build configuration, API, database migrations, Compose files and backend tests.
- `src/frontend/` — Angular PWA, shared UI, lint configuration and browser tests.
- `src/mobile/` — native Android application and verification documentation.
- `src/contracts/` — shared test contracts; `src/package.json` and `src/bun.lock` define the Bun workspace and install dependencies under `src/node_modules`.
- `eng/identity/`, `eng/messaging/` — pinned Identity and Messages package feeds; `scripts/` — quality, database, identity and mobile tooling.
- `deploy/k3s/`, `infra/azure/`, `scripts/ops/` and `.github/` — cluster setup, Azure setup, the vault script and the delivery workflows; backend Identity guides are in `src/backend/sankrav-garage/identity/`.

## Build and test

Run these commands from the repository root. Install the pinned .NET SDK and Bun version, Docker with Compose, and JDK 21 plus the Android SDK for Android work.

```sh
bash eng/verify-identity.sh
bash eng/verify-messaging.sh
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

## Deploy and run

**Local HTTPS with real Identity:** Follow [Local Garage with Sankrav Account](src/backend/sankrav-garage/identity/garage-account-local.md). Prepare the Identity stack and its private credential handoff first, then run Garage's Compose base and Identity overlay against a fresh development database. The guide covers certificates, network isolation, trusted proxies, account setup and verification. For port overrides, create a private root `.env` from `src/backend/.env.example` before using the documented Compose commands. Do not use local secrets or volumes in hosted environments.

**Azure development environment:** Garage runs on the Sankrav k3s cluster. Follow [Garage on the cluster](deploy/k3s/README.md) for releases, checks, stopping and backups, and [Garage on Azure Dev](infra/azure/README.md) for the database, storage, vault and sign-in. Every release waits for approval. See [account operations](src/backend/sankrav-garage/identity/garage-account-operations.md) for Identity-specific rollout and recovery.

**Android:** Configure the appropriate HTTPS Garage host and signing credentials, then build and verify the APK as described in the [Android guide](src/mobile/README.md). App Links require the published package ID and signing certificate fingerprint. Push requires both the server and Android Firebase settings.

Deployment is not complete until the Identity registration, event receiver, persistent data-protection keys, database migrations and restricted runtime role are configured for the target environment. In Dev, Identity reaches the receiver at a public address through the web app. Never publish the API's receiver port itself.

## Agent instructions

Read [AGENTS.md](AGENTS.md) before changing the repository. `CLAUDE.md` and `GEMINI.md` link to the same guide.
