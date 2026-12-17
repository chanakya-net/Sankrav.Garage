# Sankrav Garage Backend — Architecture

Scope: `src/backend/sankrav-garage/`. Commands and local setup: [README](README.md). Frontend peer: [Frontend Architecture](../../frontend/sankrav-garage/architecture_doc/architecture.md).

## Dependency Boundaries

- `Sankrav.Garage.Domain` references only `ErrorOr` (no ASP.NET, EF Core, or outer-layer references).
- `Sankrav.Garage.Application` references only `Domain` and holds commands, queries, validators, and the single permission map (`GarageAction` / `RolePermissions`).
- No Garage assembly references any Retail, Merchant, or Licensing assembly (`BoundaryAndEndpointPolicyTests`).

## Required Host Wiring

1. `ExceptionHandlingMiddleware` + `SafeErrorFactory` + `SafeDiagnosticWriter` convert all failures to `application/problem+json` without leaking exception text or stack traces (`499` on caller disconnect; aborts if response started).
2. `WriteToRedactedSinks` wraps every Serilog sink (host and DI `ILogEventSink`) behind `LogEventRedactor`.
3. `SafeSpanProcessor` strips SQL text, query parameters, and exception messages/stack traces from OpenTelemetry spans before export.
4. `DatabaseLockTimeouts`, `BcryptPasswordHashing`, and `OpaqueTokenPrimitives` are registered as singletons. `Proxy:ForwardLimit` defaults to `1` (loopback only) for local/single-proxy runs; in Container Apps Dev/Prod deployments behind ingress + Node proxy (two hops), configure `Proxy__ForwardLimit=2` alongside `Proxy__KnownNetworks` or `Proxy__TrustPrivateNetworks=true` so real client IPs reach rate limiting.
5. `JwtBearerEvents.OnTokenValidated` verifies every authenticated request live against PostgreSQL (`LiveSessionAuthority`) in a single query.
6. Verification and password-reset emails are dispatched asynchronously on Wolverine's local `auth-emails` queue so public auth endpoints never wait on SMTP and cannot leak account existence via mail-server latency.

## Persistence, RLS, and Lock Ordering

- **Connection pool budget**: `EnforcePoolBudget` caps PostgreSQL pools at `12` connections per API replica.
- **Singleton row-lock interceptor**: Always register `RowLockCommandInterceptor.Instance` (never `new` per `DbContext`) so EF Core caches its internal service provider and enforces active-transaction + leading-tag validation.
- **Row-Level Security**: `workshops`, `workshop_members`, `staff_invitations`, `staff_sessions`, and every job-book table (`customers`, `vehicles`, `jobs`, `job_intakes`, `job_notes`, `job_photos`, `job_events`, `job_number_counters`, `request_keys`) enforce `ENABLE` + `FORCE ROW LEVEL SECURITY`. Every transaction applies `set_config(..., true)` locally (`PostgresSessionSettings`), never leaving tenant settings on pooled connections.
- **Table & SQL manifests**: `TenantPolicyManifest` must classify every EF-mapped table (`TenantPolicyAndSchemaTests`). Business logic stays in C#; `SqlLogicPolicy_HasZeroUserDefinedTriggersOrFunctions` blocks unapproved triggers/functions.
- **Canonical lock orders** (deadlock-free):
  - Auth mutations: `staff_users` → `auth_verification_codes` / `staff_sessions`.
  - Member role change / removal (last-owner guard): `workshops` (`FOR UPDATE`) → `workshop_members` (`FOR UPDATE`) → set-based `staff_sessions` revocation.
  - Invitation acceptance: `staff_invitations` (`FOR UPDATE`) → `staff_users` → `workshop_members` → `staff_sessions`.
  - Open job: `request_keys` (claim insert) → `job_number_counters` (upsert, held to commit) → insert `jobs` / `job_intakes` / `job_events`.
  - Revisioned job change (intake, status, assignment): `jobs` (`FOR NO KEY UPDATE`) → revision check → `job_intakes` → insert `job_events`.
  - Notes never lock `jobs`; their foreign key takes only a key-share lock, which `FOR NO KEY UPDATE` does not block.
- **Cross-workshop foreign keys**: job-book child rows reference parents through `(workshop_id, id)` alternate keys, because foreign-key checks bypass RLS.
- **Refresh reuse revocation**: Presenting a consumed refresh token revokes the entire `FamilyId` using `CancellationToken.None` so client disconnects cannot abort revocation.

## Job Book (Stage 2)

- **Revision gate**: every change to a job's status, intake, lines or assignment names `expectedRevision`. `JobPersistence.ChangeJobAsync` is the only write path: it locks the row, then checks the revision, then applies the Domain change and writes the `job_events` row in the same transaction. A stale revision answers `409 Job.RevisionConflict` with `current` (the job as it is now). Notes are the only job write without a revision and never raise it. `JobRevisionGatePolicyTests` (reflection) and `EveryJobChangingRoute_RefusesAStaleRevisionAndChangesNothing` (integration) walk the routes to prove it.
- **Status rules**: `Domain/Jobs/JobStatusRules` is the single table of allowed moves and roles. Delivery (stage 5) is not in the table yet.
- **Request keys**: `RequestFingerprint` (Application) hashes the request content; `RequestKeyLedger` (Infrastructure) claims `(workshop_id, scope, key)` with `INSERT … ON CONFLICT DO NOTHING` inside the caller's transaction. A retry with the same content replays the stored result; different content is refused. Later stages reuse both pieces.
- **Visibility**: mechanics see only jobs assigned to them. A job the caller may not see answers `404 Job.NotFound`, exactly like a job that does not exist.
- **Snapshots**: a job keeps the customer name, phone and registration as typed at intake. Editing or moving a customer or vehicle never rewrites an old job.
- **Time**: jobs store instants (`opened_at`) and never expire at midnight. The ageing alert is worked out when the job book loads from `workshops.job_ageing_days` (default 7, pending agreement with the pilot garage), and only Owner/Manager callers get `isAgeing = true`.

## Photos (Stage 3)

- **Storage**: `IPhotoBlobStore` (Application) → `AzureBlobPhotoStore` (Infrastructure), a private Azure Blob container (`PhotoStorage:ContainerName`, default `garage-photos`). Keys are `{workshopId}/{jobId}/{photoId}` and `….preview`. Writes are create-only (`If-None-Match: *`) with the SHA-256 in blob metadata, so a retry or racing upload confirms the first file or is refused, and never overwrites it. In Azure the API uses its managed identity and signs viewing links with a user delegation key. A shared-key connection string is accepted only for the Azurite account `devstoreaccount1` (`PhotoStorageOptionsValidator`), and outside Development and Testing only with `PhotoStorage:AllowEmulator=true`, which only the local Docker stack sets.
- **Upload order**: `PUT /api/jobs/{jobId}/photos/{photoId}` checks the file (`JpegInspector` reads markers only and never decodes pixels; it refuses EXIF/XMP/IPTC blocks), then access, the ID and the per-job limit in a short read-only transaction, then stores the files **with no transaction open**, then inserts the row with `ON CONFLICT (workshop_id, id) DO NOTHING` and the `PhotoAdded` event. The same ID with the same content replays (`200`); with different content it answers `409 Photo.IdTaken`. Photos never lock `jobs` and never raise the revision.
- **Evidence**: `taken_at` (UTC, whole milliseconds) with its source, latitude and longitude (6 places), accuracy and location source are what the phone reported; `uploaded_at` is server time. `PhoneClockLooksWrong` is true when `taken_at` is more than five minutes after `uploaded_at`.
- **Status codes**: `413 Photo.TooLarge`, `503 Photo.StorageUnavailable` (the phone keeps the photo Waiting; also when signing the reply's viewing links fails after the photo was saved, and the retry replays it), `400 Photo.BodyIncomplete` (length or hash mismatch; the phone resends), other `400`s are final.
- **Orphan cleanup**: `OrphanPhotoCleanupWorker` runs every six hours and deletes files older than a day that have no row, reading each workshop's rows inside that workshop's RLS scope. IDs are checked against the database 500 at a time. Every storage failure during the listing is translated to `PhotoStorageUnavailableException`, which the workers log and retry; an untranslated SDK exception would stop the API host. It lists the whole container, which suits the pilot. At scale, switch to blob index tags set at upload and cleared after the row is saved.
- **Limit**: 60 photos per job, checked without a lock, so parallel uploads can pass it by at most the phone's upload concurrency.
- **Storage measure**: every saved photo adds one row's worth to `workshop_storage_days` (workshop, UTC day, photos and bytes added and deleted, photo plus preview bytes) with an upsert in the **same transaction** as the photo row, so the measure cannot drift from the rows. Purges subtract in the same transaction. The table is workshop-scoped under RLS like every other table. Stage 6 prices from it.
- **Retention** (`PhotoRetention`, `PhotoRetentionWorker`): **off by default** (`PhotoRetention:Enabled=false`, `KeepDaysAfterClose=365`). The keep period is a business and legal decision. When enabled, once a day it finds the workshops that have blobs older than the cutoff by listing blob keys, so no query crosses workshops under RLS. For each workshop it then selects photos of jobs closed (`closed_at`) before the cutoff, marks the rows purged **first** (`purged_at` set, latitude, longitude and accuracy cleared, `location_source = None`, measure reduced), then deletes the photo and preview blobs, in batches of 200. If a blob delete fails, orphan cleanup removes the file later, because it treats a purged row as no row. Open jobs are never touched. Purged rows stay for the history and are hidden from the photo list. It is registered only with the `AzureBlob` provider.
