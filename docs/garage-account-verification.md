# Garage Account local verification

Measured on 21 December 2026 using the same macOS ARM64 host. Garage started at `2a4f240` and Identity at `73789aa`. Use the [HTTPS walkthrough](garage-account-local.md) for real browser and provider evidence, and [operations guide](garage-account-operations.md) for recovery and retention.

## Guided Owner onboarding

The installed Chromium PWA completed sign-up using an email code in the originating browser. Tapping **Create workshop** sent the owner directly to authenticator setup in the same tab. The browser sent no workshop write before verification. After recovery codes and **Continue to Garage**, the network trace showed one keyed workshop submission and no second password or authenticator prompt. A cancellation run returned to editable fields and succeeded on the next tap. A returning Owner signed in with the configured authenticator. See [the reproducible browser checks](garage-account-local.md).

The incremental migration was applied twice to a private PostgreSQL copy of the existing SSO database. The second pass found nothing pending. Staff, links, memberships, workshops, job and session counts matched the initial copy. The integration suite tests replay of the same creation request, switching between Mechanic and Owner, refused weak proofs and a missing sign-out event. Reconciliation permits creation only after the missing history is verified and the session is still live.

## Before and after

| Measurement | Baseline | With Account |
| --- | ---: | ---: |
| EF commands on GET /api/auth/me | 5 | 5 |
| EF commands on GET /api/workshops/{id} | 4 | 4 |
| EF commands on GET /api/jobs | 5 | 5 |
| Warm integration host RSS in bytes | 519,471,104 | 491,372,544 |
| Same host after 20 concurrent current-user reads | 521,289,728 | 491,962,368 |
| Angular production main bundle | 362.97 kB | 355,001 bytes |
| Unsigned production Android APK in bytes | 8,057,956 | 8,045,099 |

The bundle and APK figures include guided MFA. The database command counts, memory and load samples were taken on the initial SSO implementation. The command counts include EF scope-setting commands and exclude transport-level transaction framing. The memory samples include the in-process test server and test infrastructure. The host measurements are individual observations and cannot establish a production memory saving.

## Load checks

- The returning-user browser test completed 1,000 sign-ins with one status call each. The final Release build with pre-generated handlers took 27.03 ms at the 95th percentile including 20 ms of simulated Account latency. The initial run measured 28.40 ms. This uses a real PostgreSQL database and a synthetic Account client. It reuses a single Owner and workshop while accumulating sessions. The common path spends one browser ticket, reads the account and memberships in one batch and commits in a second batch. The three exchanges are based on the implementation. The test times the completion request and counts provider calls.
- The isolated backlog test processed 10,000 events and 1,000 signals after an equal warm-up wave. The Release test process grew from 299,139,072 to 300,269,568 bytes, a 0.38% increase. The first isolated run measured 182,976,512 bytes before the wave and 124,305,408 after it. An earlier mixed run grew from 337,412,096 to 574,504,960 bytes while the sign-in benchmark ran concurrently and the host warmed up. Use the isolated test for steady state. It exercises unlinked profile events and simulated signal receipts. It measures start and end RSS, not peak usage.
- Ten simultaneous aged requests share a status call. The suite exercises fifty Owner rotations across simulated days, provider outage and recovery, shared sign-out, invitation retries, event reordering, quarantine, cross-replica proof consumption, and a lost callback. The migration test also deliberately grants a forbidden update to verify rejection.

Run the load checks independently from the repository root. To reproduce the Release measurements, run the Wolverine generation step in the backend build workflow and add `-c Release` with `GARAGE_PREGENERATED_HANDLERS=1` and `Serilog__MinimumLevel__Default=Warning` to the test runs.

```sh
project=tests/backend/sankrav-garage/integration/Sankrav.Garage.Integration.Tests
dotnet test --project "$project" --filter-class '*IdentityBudgetTests' --output Detailed
GARAGE_SSO_LOAD=1 dotnet test --project "$project" --filter-method '*ReturningSignInUsesOneStatusCall' --output Detailed
Serilog__MinimumLevel__Default=Warning GARAGE_SSO_LOAD=1 dotnet test --project "$project" --filter-method '*BoundedEventAndSignalBacklog' --output Detailed
```

## Release checks still required

Exercise signed Android App Links on at least two makes and OS versions, including a silent login and a genuine process death. Confirm the installed Android PWA and release signing association. Measure real portal revocation over 100 runs and the full service memory budget with representative users, workshops and events. Rehearse an outage, backup, reconciliation and rollback in test before activation. Provision hosted credentials and confirm private routing before enabling each hosted registration.
