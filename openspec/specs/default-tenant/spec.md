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

## Current state

R1 and R2 are not met by the integrations code:

- A second id, `00000000-0000-0000-0000-000000000001`, is hardcoded for destinations, environment variables, `/integrations/sources` and exports: `CreateExportJobHandler`, `ExportExecutor`, `SchemaChangeService`, `IntegrationDestinationsController`, `IntegrationSourcesController`, `EnvironmentVariablesController`, `EmailSourceConfig`, `SftpSourceService`, `SimpleIntegrationTrialService`.
- `IntegrationDestinationsController.ResolveTenantId` and `EnvironmentVariablesController` accept `X-Tenant-Id`.
- Mixing the two ids causes SG-02 and SG-03 (`openspec/architecture/Server-Known-Gaps.md`).

## Open Questions

- Should the integrations data move to `DefaultTenant.Id`? Stored destinations and variables carry the other id, so a change needs a data migration. Changing one class alone, such as `CreateExportJobHandler`, would stop exports finding their destinations.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-14 | TASK-0002 | ADO 273473 | feature | Migrated to leaf-v3, added acceptance criteria and open question on CreateExportJobHandler | All |
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | Listed every place that uses the second tenant id; open question widened. Checked against the code at 6f0fd84. Tests NOT RUN | Current state, Open Questions |
