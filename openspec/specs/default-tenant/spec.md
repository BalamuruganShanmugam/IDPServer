# ST-001 Default Tenant Foundation

Until SDK-015 (Multi-Tenant Framework) exists, the platform runs under a single tenant `DefaultTenant.Id`
(`11111111-1111-1111-1111-111111111111`).

## Requirements
- One definition: `DefaultTenant.Id`; no other hardcoded tenant GUIDs or fallback logic.
- `ITenantProvider`/`DefaultTenantProvider` is the only tenant resolver; incoming tenant values (form, header, claim) are ignored.
- `TenantGuard.EnsureTenant`: null or Guid.Empty -> default tenant; valid Guid preserved.
- Upload, processing, review creation, backfill, events and API work without `X-Tenant-Id`.
- Reviews are never skipped for a missing tenant. Legacy/empty tenant data is repaired to the default tenant.
- Out of scope: tenant management, configuration, isolation, UI (SDK-015).
- Temporary code carries: `// TEMPORARY` / `// Remove when SDK-015 Multi-Tenant Framework is implemented.`
