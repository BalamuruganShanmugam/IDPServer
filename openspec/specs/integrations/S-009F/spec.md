# S-009F Server SFTP Sources

Spec format: leaf-v3
Specification ID: S-009F
Domain: integrations
Repository: server (client counterpart: bold-idp `openspec/specs/integrations/S-009F/spec.md`)
Work item: IDP-565804 (to confirm)
Status: IMPLEMENTED (v1.0). Requirement: SRS "SFTP Source Connector" v1.1; design WP-013 T-206 (SRC-FT01..FT05)
Version: 1.0
Depends on: S-009D server patterns (folder sources, source activity), UploadDocumentCommand

## 1. Scope

A tenant admin configures SFTP sources. A background poller connects to each running source on its interval, downloads stable PDF, JPG and PNG files, submits each through `UploadDocumentCommand` with `SourceSystem = "Sftp"`, then moves, deletes or leaves the file.

### 1.1 In scope

- API under `/api/v1/sftp-sources`: list, get, create, update, delete, pause, resume, poll-now, test, settings. Permissions `Integrations.Read` / `Integrations.Manage` (same policies as folder sources).
- Credential storage: password, private key and passphrase encrypted at rest with ASP.NET Core Data Protection (purpose `BoldIdp.SftpIntake.Secrets.v1`); never returned by any endpoint, never logged.
- Authentication: Password, PrivateKey, PasswordAndKey. Keys: OpenSSH, PEM/PKCS#1, PKCS#8, PuTTY PPK v2/v3 (SSH.NET `PrivateKeyFile`); RSA ≥ 2048, ECDSA, Ed25519; DSA rejected at save.
- Host key: **optional**. When a fingerprint is saved, a mismatch closes the connection before authentication (`HOST_KEY_MISMATCH`) and moves the source to Error. When empty, the connection proceeds and Test connection returns a Warning check "Host key not verified". The presented key is always returned by Test connection.
- Private network: a source on a private address, or on a name that points to one, is refused on save, test and poll (`HostNotAllowed`) unless `name:port` is in `Sftp:AllowedPrivateServers`; loopback, link-local and metadata addresses are always refused. Full rule: `openspec/specs/integrations/spec.md`.
- Discovery: Source folder, optional recursion (depth ≤ 10), extensions `.pdf .jpg .jpeg .png` case-insensitive; skip dot files, `.tmp .part .filepart .partial .crdownload`, zero-byte files, symlinks, and the processed/failed folders.
- Stability: a file is imported only when size and modified time are unchanged for 30 s (`SftpIntake:StabilitySeconds`).
- Validation before submit: size ≤ `SftpIntake:MaxFileSizeMb` (50), magic bytes match the extension, downloaded length equals remote length.
- Ledger: one row per (source, relative path); key = path + size + mtime (whole seconds). Same key → skipped; changed key → new import. Status Seen, Imported, Failed, PostActionPending.
- After import: Move (rename into processed folder, sub-path kept, folders created, `_yyyyMMddTHHmmssZ[_n]` suffix on conflict), Delete, Leave. Import failures → failed folder when set, otherwise left and recorded Failed. Post-action failures keep the ledger row (never re-imported) and are retried each poll.
- Per-cycle limits: 500 files (`MaxFilesPerCycle`); one cycle per source at a time (in-process lock).
- State: Draft (never started), Running, Warning (3–9 consecutive failed cycles), Error (≥ 10 failed cycles or host key mismatch; polling stops), Paused.
- Activity: rows written to the shared source activity log (`GET /source-activity`) with result Imported, Skipped or Failed.
- Error codes: `HOST_UNREACHABLE`, `DNS_FAILED`, `TIMEOUT`, `HOST_KEY_MISMATCH`, `AUTH_FAILED`, `NOT_FOUND`, `PERMISSION_DENIED`, `FILE_TOO_LARGE`, `CONTENT_MISMATCH`, `DOWNLOAD_INCOMPLETE`.
- Storage: the database (`bold_entities`, kinds `sftp-source` and `sftp-ledger`), or memory when `Database:Provider` is `InMemory`.
- A password may be `env:NAME`; it is looked up under both tenant ids.
- Configuration `SftpIntake`: `TestTimeoutSeconds` (10), `LedgerRetentionDays` (90), `PostActionWarningHours` (24), `Enabled` (true), `MaxFileSizeMb` (50), `StabilitySeconds` (30), `MaxFilesPerCycle` (500), `ConnectTimeoutSeconds` (15), `OperationTimeoutSeconds` (30), `SchedulerTickSeconds` (30).

### 1.2 Not in this spec

- Several server instances: the poll lock is shared through the database, but activity is in memory (single instance per tenant in this release).
- Copy-then-delete fallback for cross-device moves.
- Per-source routing to a project or model.

## 2. Acceptance criteria

- AC-SFTP-01 Create, list, update, delete; secrets are never in any response (`hasPassword`, `hasPrivateKey`, `hasPrivateKeyPassphrase` only).
- AC-SFTP-02 Validation: name 3..100, host without scheme, port 1..65535, absolute paths without `..`, three folders distinct, processed folder required for Move, credentials required for the method (kept when omitted on update) → `400` with field errors.
- AC-SFTP-03 Test connection returns each check and the presented host key; a saved fingerprint that differs gives `hostKeyChanged = true` and a failed Host key check; an empty fingerprint gives a Warning check.
- AC-SFTP-04 A file whose size changes between two looks is not imported.
- AC-SFTP-05 An imported file is not imported again while path, size and mtime are unchanged, under every action; a changed file is imported again.
- AC-SFTP-06 Move keeps sub-paths and never overwrites; Delete removes; Leave does not touch the file.
- AC-SFTP-07 Unsupported, oversized or mismatched files never reach `UploadDocumentCommand`; oversized/mismatched go to the failed folder when set.
- AC-SFTP-08 After 3 failed cycles status is Warning, after 10 Error and polling stops; a host key mismatch is Error at once; one good cycle resets.
- AC-SFTP-09 Passwords, keys and passphrases are encrypted at rest and never appear in logs.

# Implementation Log

| Task | Date | Change | Gates |
|---|---|---|---|
| T-001 | 2026-11-29 | v1.0 draft from SRS v1.1 and WP-013 T-206; host key optional by user decision | n/a (no code yet) |
| T-SFTP | 2026-11-29 | S-009F applied (server) | dotnet build and test NOT RUN (no .NET SDK in this environment) |
| SPEC-REVIEW | 2026-12-23 | Docs only: status, storage, env password and three settings, from the code at 6f0fd84 | Tests NOT RUN |
| 0001 | 2026-12-22 | Private addresses refused unless listed in server settings | see `openspec/specs/integrations/spec.md` |
| not assigned | 2026-12-24 | Sources and ledger stored in the database (no migration); file storage removed; shared poll lock | Tests NOT RUN |
