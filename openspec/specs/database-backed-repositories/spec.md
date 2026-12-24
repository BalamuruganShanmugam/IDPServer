# ST-002 Database-Backed Repositories

Spec format: leaf-v3
Specification ID: ST-002
Domain: database-backed-repositories
Repository: server
Work item: IDP-273473
Status: IMPLEMENTED

Repositories read and write the database directly. The in-memory copy restored from the generic `Entities`
table at startup is removed as a read source.

## Requirements
- Every query runs against the database; no repository keeps the authoritative copy in process memory.
- Two app instances against one database see the same documents, reviews and jobs.
- Each aggregate has its own relational table (indexed, tenant column) per engine (SqlServer, PostgreSql) via EF migrations.
- Repository interfaces (`IDocumentRepository`, `IReviewRepository`, ...) are unchanged.
- Writes are durable on return; no deferred batch flush.
- Pre-release: no data copy from the legacy `Entities` table is required.

## Implementation Log
| Task | Scope | Notes |
|---|---|---|
| T-001 | Documents (`DocumentContext`, `Document`) and Reviews | Own tables (`bold_documents`, `bold_document_records`, `bold_reviews`); part of `InitialCreate`. |
| T-002 | Processing jobs, schema packages, review locks, review audit, document extractions, integration sources and destinations | Own tables; migration `PersistRemainingRepositories`. Locks are single conditional statements; schema-package names are unique via a filtered index and replace is compare-and-swap on a content hash; integration `Version` is the concurrency token; audit `sequence` is a database identity. The `bold_entities` table is no longer written for these. |

| T-003 | Export jobs, delivery records/attempts, export events, export execution lock, review event outbox, failed-event and dead-letter stores, email intake run store; review row-version check | Schema (now part of `InitialCreate`). Review update is a conditional write on `bold_reviews.version` (409 on a stale writer). One export job per document (unique index). Outbox rows are claimed with a lease and processed at least once; export and email-run locks are leases that expire if the holder dies. The unused `bold_review_locks` table and its repository were removed (lock state lives in the review aggregate). |

| T-004 | Processing job queue, duplicate-review guard, review queue/stats queries, schema maintenance time | Schema (now part of `InitialCreate`) (backfills existing review rows). The queue is the job table: a worker claims the next job with one conditional update and a 10-minute lease that each stage update renews; a job whose worker died is claimed again, a finished job never is. The startup re-queue service was removed (the lease replaces it). A filtered unique index on `bold_reviews.active_extraction_id` refuses a second active review for an extraction, even from another server. The review queue filters, sorts and pages in the database and the stats are computed there; `IReviewRepository` gained default (in-memory) implementations so other stores keep working. `LastMaintenance` is stored in `bold_system_state`. |

| T-005 | Storage format: stable stored names, payload version, documents and exports queried in SQL | Schema (now part of `InitialCreate`) (adds `payload_version` to every payload table, `bold_documents.current_stage` with backfill). Reviews, export jobs and delivery records are written under stable names (`extractionId`, `_reasons`), not the compiler's `<X>k__BackingField`; rows written by release 1 are still read and are rewritten with stable names on their next save. Dashboard counts and the recent list use `CountAsync`/`GetRecentAsync`; the export list and monitor use `QueryAsync`/`CountByStatusAsync` (database does filter, sort, page, count). |

| 273473 S-9 (NFR-05) | Identity: users, sign-in sessions, admin audit events | Migration `AddIdentityTables` (both engines). `bold_users` has one column per plain value (name, email, `normalized_email`, status, password hash, invitation and reset token hashes with expiry, deleted flag, timestamps); only the role assignments (a nested list) are JSON (`roles_json`). The normalized email is unique per tenant among non-deleted users (filtered index); token hashes are indexed. `bold_auth_sessions` stores only the token hash (unique), indexed by user. `bold_admin_audit_events` has every event field as a column, a database identity `sequence` for ordering events in the same instant, and an index on tenant + time. With `Database:Provider` InMemory the in-memory stores are kept. The bootstrap administrator is created only when its email is not found, so a restart against the database does not create it again. |

## Migrations
- **Current migrations per engine:** `InitialCreate`, `AddEnvironmentVariablesAndSftp`, `AddIdentityTables`, `AddReviewLockSessions`. The single-migration rule below is no longer followed; add a new migration for a schema change and ask before regenerating.
- **Before the first release there is a single migration per engine, `InitialCreate`** (`Persistence/Migrations/PostgreSql` and `SqlServer`). While the product is unreleased, a schema change is made by regenerating it: delete both folders' migration files and run `scripts/db/ef-migrations.sh add InitialCreate`. Developers then drop their local database.
- **The first release freezes it.** From that release on, `InitialCreate` is never edited or regenerated: every schema change is a new migration (`ef-migrations add <Name>`) that upgrades a database from the previous release, and the release check upgrades a copy of the previous release's database, not only a fresh install.
- The backfill SQL that earlier migrations carried (filling new columns from stored JSON) is not needed for a fresh database and is gone; write it again in the migration that adds a column to an existing table.

| T-007 | Storage model: real columns for every plain value | Reviews, documents, processing jobs, document records, export jobs/records/attempts/events, integration sources/destinations, email runs, audits, failed events, dead letters and extractions (with a child `bold_document_extraction_fields` table) are stored with one column per plain property. JSON remains only for nested parts: a review's field lists, draft and approved data; a document's OCR/extraction/classification results, assignment, review fields and audit trail; an audit entry's metadata; the review event inside a failed event or dead letter; and the whole schema package. EF Core maps the domain classes directly, so the old copy code is gone. Review `version` is an EF concurrency token. A review lock is three columns; an update copies the plain columns one by one (copying the whole object also writes the lock, which fails for a review that was never locked). |

## Column or JSON: the rule
- **A real column** for anything the application filters, sorts, groups, counts, joins on, or must keep unique or non-null: ids, tenant, status, stage, assignee, dates, document and extraction ids, claim leases, unique names, the active-review key. If a feature must search or report on a value, that value gets a column (with a migration that backfills it from the stored JSON).
- **A JSON column** only for a nested part that is a list, a dictionary or a deep structure, read and saved with its parent and never queried inside (a review's field list, a document's results, an audit entry's metadata). **A flat object is never JSON.** A whole-object `payload` is used only for the schema package, whose definition is deep and variable.
- **Only the tables that still hold a whole-object JSON `payload` carry `payload_version`** (`PayloadFormat.Current`): `bold_schema_packages` and `bold_review_event_outbox`. Raise it only together with an upgrade step for older rows. Tables that are all columns need none: a change to them is a migration.

## Rules that keep upgrades safe (checked by `StoredPayloadCompatibilityTests`)
1. **Only add.** Never rename or remove a stored name. A stored name is `type:name` in `Fixtures/Persistence/stored-names.txt`; a name may be added, never dropped.
2. **A renamed C# member keeps its old stored name readable** through an alias in `PersistenceSerializer` (`aliases` argument). The guard test fails if a released name stops being readable.
3. **New fields are optional** (nullable or with a default), so rows written before they existed still load.
4. **Release fixtures:** each release adds its stored payloads under `Fixtures/Persistence/*-legacy-vN.json`; every later build must read them.
5. **Test the upgrade, not only a fresh install:** start the new build against a database written by the previous release.

## Remaining in memory (by design, not persisted)
- Source activity, email polling state and the OAuth sign-in state.
- Users, sessions and admin audit events are stored in the database since 273473 S-9; they stay in memory only when `Database:Provider` is InMemory.
- Connector credentials (`InMemoryConnectorCredentialProvider`): used only by a package's own API mapping. Destinations take secrets from encrypted environment variables (`bold_environment_variables`).
- Per-review lock gates (`ReviewLockService.Gates`) and the review creation gate: they only reduce contention inside one process; correctness across instances comes from the review row version and the unique active-review index.
- Caches and clients that hold no business data (viewer PDF cache, Gmail/Graph clients, worker health counters).

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-14 | TASK-0002 | ADO 273473 | feature | Migrated to leaf-v3 header and added implementation log | Header, Implementation Log |
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | Current migrations, stores that are still files or memory, and connector credentials corrected. Checked against the code at 6f0fd84. Tests NOT RUN | Migrations, Remaining in memory |
| 2026-12-24 | not assigned | not assigned | feature | Email, folder and SFTP sources, mailbox sign-ins and import ledgers are stored in the database (no migration); file storage and `EmailIntake:Storage:*` removed; one poll per source across instances (closes SG-05). Tests NOT RUN | Remaining in memory |
