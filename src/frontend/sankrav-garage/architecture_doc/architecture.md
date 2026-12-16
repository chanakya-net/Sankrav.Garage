# Sankrav Garage Frontend — Architecture

Scope: `src/frontend/sankrav-garage/`. Commands: [README](README.md). Backend peer: [Backend Architecture](../../backend/sankrav-garage/architecture_doc/architecture.md).

## Boundaries & UI Stack

- Standalone Angular components with `ChangeDetectionStrategy.OnPush`, signals, and zoneless change detection.
- UI primitives come from `@spartan-ng/brain` on `@angular/cdk`, styled with Tailwind CSS v4 (`.postcssrc.json` + `src/styles.css`) and `@lucide/angular` standalone icons.
- Mobile-first phone layout (`360x800`) with `44px` minimum touch targets (`--sg-touch-min`) and safe-area bottom navigation.
- All user-visible strings route through Transloco (`public/assets/i18n/*.json`), guarded by `i18n-coverage.spec.ts` across all 9 locales (`en-IN`, `hi-IN`, `ta-IN`, `te-IN`, `bn-IN`, `ml-IN`, `kn-IN`, `mr-IN`, `gu-IN`).

## Service Worker & Protected API Isolation

`/api` responses are never cached by the service worker through three independent layers:
1. `ngsw-config.json` defines no `dataGroups` and excludes `!/api/**` from `navigationUrls`.
2. `scripts/finalize-service-worker.mjs` wraps Angular's generated worker with `service-worker/protected-api-worker.js`, which intercepts `/api/` fetch events with `event.stopImmediatePropagation()` before Angular's worker runs and deletes any `:data:` caches on activate.
3. `authInterceptor` attaches `ngsw-bypass: true` to every `/api` request.

## Shared-Phone Session Safety

- Access and refresh tokens stay in memory inside `AuthService` (never `localStorage`).
- `AuthService.signOut()` synchronously clears signals and `sessionStorage` and navigates to `/sign-in` before invoking `POST /api/auth/sign-out`.
- Any `401` on a non-auth `/api` endpoint immediately clears local state and redirects to `/sign-in`.
