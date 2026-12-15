# ST-001 Default Tenant Foundation

Spec format: leaf-v3
Specification ID: ST-001
Domain: default-tenant
Repository: server
Work item: IDP-273473
Status: IMPLEMENTED

Until SDK-015 (Multi-Tenant Framework) exists, the platform runs under a single tenant `DefaultTenant.Id` (`11111111-1111-1111-1111-111111111111`).

## Requirements

- **R1** One definition: `DefaultTenant.Id`; no other hardcoded tenant GUIDs or fallback logic.
- **R2** `ITenantProvider` / `DefaultTenantProvider` is the only tenant resolver; incoming tenant values (form, header, claim) are ignored.
- **R3** `TenantGuard.EnsureTenant`: null or `Guid.Empty` resolves to `DefaultTenant.Id`; valid `Guid` is preserved.
- **R4** Upload, processing, review creation, backfill, events, and API work without `X-Tenant-Id`.
- **R5** Reviews are never skipped for a missing tenant; legacy/empty tenant data is repaired to the default tenant.
- **R6** Temporary code carries `// TEMPORARY` / `// Remove when SDK-015 Multi-Tenant Framework is implemented.`
- **Out of scope:** Tenant management, configuration, isolation, UI (SDK-015).

## Acceptance Criteria

- `DefaultTenantProvider.GetTenantId()` returns `DefaultTenant.Id`.
- `TenantGuard.EnsureTenant(null)` and `TenantGuard.EnsureTenant(Guid.Empty)` return `DefaultTenant.Id`.
- API requests without `X-Tenant-Id` succeed.

## Open Questions

- `src/BoldIdp.Application/Exports/CreateExportJobHandler.cs` currently defines `DefaultTenantId = new("00000000-0000-0000-0000-000000000001")` instead of `DefaultTenant.Id` (`11111111-1111-1111-1111-111111111111`). Should `CreateExportJobHandler` be updated to use `DefaultTenant.Id`?

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-14 | TASK-0002 | ADO 273473 | feature | Migrated to leaf-v3, added acceptance criteria and open question on CreateExportJobHandler | All |
