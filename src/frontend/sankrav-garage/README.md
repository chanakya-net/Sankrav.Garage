# Sankrav Garage Frontend (PWA)

Installable Angular Progressive Web App built with Spartan UI (`@spartan-ng/brain`), Tailwind CSS v4, Lucide icons, and Transloco (all 9 supported languages).

For the complete HTTPS sign-in stack, use [the local account guide](../../backend/sankrav-garage/identity/garage-account-local.md).
Only the Garage API talks to Sankrav Account. The PWA never needs credentials for the Identity client.
The standalone development server is useful for UI work and tests with simulated API responses.

For service-worker API isolation and shared-phone security invariants, read [architecture_doc/architecture.md](architecture_doc/architecture.md).

### Creating a workshop

Enter the workshop details and press **Create workshop** once. If verification is required, Sankrav
Account opens in the same tab. Set up the authenticator or complete its challenge, save the recovery
codes if offered, then continue to Garage. The workshop opens automatically. Cancelling returns to
the editable form. Sign out to remove saved details from the phone.

## Commands

Run using Bun (never `npm` or `yarn`):

```bash
# Development server
bun run --cwd src/frontend/sankrav-garage start

# Production PWA build (Angular + protected SW wrapper + Node /api proxy server)
bun run --cwd src build:frontend

# Serve built production bundle behind Node proxy
API_ORIGIN=http://localhost:8080 PORT=4000 bun run --cwd src/frontend/sankrav-garage serve

# Unit tests (Vitest)
bun run --cwd src test:frontend

# Lint (ESLint + Stylelint from repo root)
bun run --cwd src lint:frontend

# Phone-width (360x800) Playwright E2E tests
bun run --cwd src test:e2e
```

## Proxy Server Environment Variables (`src/server.ts`)

| Variable | Purpose | Default |
| --- | --- | --- |
| `API_ORIGIN` | Upstream Garage API origin proxied for `/api/**`, the customer pages `/d/**` and `/a/**`, and `/health` | unset (static only) |
| `PHOTO_STORAGE_ORIGIN` | Photo blob storage origin added to CSP `img-src` so short-lived photo links load (for example `https://<account>.blob.core.windows.net`, or `http://localhost:10010` for Azurite). Anything that is not an http(s) origin is ignored. | unset (no photo origin) |
| `PORT` | HTTP listen port | `4000` |
| `WEB_BIND_HOST` | Bind interface | `0.0.0.0` |
| `PUBLIC_ORIGIN` | Exact HTTPS origin for sign-in behind the TLS edge | unset |
| `TRUSTED_EDGE` | Single trusted TLS proxy address for forwarded browser IPs | unset |
| `ANDROID_PACKAGE` | Android application ID for this origin | unset |
| `ANDROID_CERT_SHA256` | Colon-separated certificate fingerprint, or comma-separated list during key rotation | unset |

The public origin must be served over HTTPS at the edge. Restrict access to the web server to the
edge and disable access logging of queries on the callback and app sign-in paths. See the
[local account guide](../../backend/sankrav-garage/identity/garage-account-local.md) for the optional real Identity test.
