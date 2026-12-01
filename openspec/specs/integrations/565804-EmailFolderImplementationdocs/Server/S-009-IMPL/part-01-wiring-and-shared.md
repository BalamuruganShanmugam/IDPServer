# S-009-IMPL Client (bold-idp) — Part 1 of 6: Wiring edits, shared styles and the Integrations page

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

Part 1 changes existing files (routes, API routes, styles, Deliveries header, spec index) and adds the shared breadcrumb and the updated Integrations page. The edits import modules created in later parts, so type-check will fail until all parts are done. That is expected: do not run checks between parts.

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `src/services/apiRoutes.ts` | EDIT | - |
| 2 | `src/app/routing/RouteConstants.ts` | EDIT | - |
| 3 | `src/app/routing/routes.tsx` | EDIT | - |
| 4 | `src/styles/global.css` | EDIT | - |
| 5 | `src/modules/integrations/deliveries/DeliveriesPage.tsx` | EDIT | - |
| 6 | `openspec/specs/INDEX.md` | EDIT | - |
| 7 | `src/modules/integrations/IntegrationsBreadcrumb.tsx` | CREATE | 13 |
| 8 | `src/modules/integrations/pages/IntegrationsPage.tsx` | REPLACE | 61 |
| 9 | `src/modules/integrations/pages/IntegrationsPage.test.tsx` | REPLACE | 28 |

---

### 1. EDIT `src/services/apiRoutes.ts`

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it.

**Step 1.** Find this exact text:

~~~~ts
    documentStatus: (documentId: string) => `${API_VERSION_PREFIX}/documents/${documentId}/export-status`,
  },
~~~~

Insert these lines directly AFTER it (keep the found line):

~~~~ts
  // S-009C email sources (Microsoft 365 and Gmail intake).
  emailSources: {
    list: `${API_VERSION_PREFIX}/email-sources`,
    detail: (sourceId: string) => `${API_VERSION_PREFIX}/email-sources/${sourceId}`,
    pause: (sourceId: string) => `${API_VERSION_PREFIX}/email-sources/${sourceId}/pause`,
    resume: (sourceId: string) => `${API_VERSION_PREFIX}/email-sources/${sourceId}/resume`,
    reconnect: (sourceId: string) => `${API_VERSION_PREFIX}/email-sources/${sourceId}/reconnect`,
    test: `${API_VERSION_PREFIX}/email-sources/test`,
    folders: `${API_VERSION_PREFIX}/email-sources/folders`,
    activity: `${API_VERSION_PREFIX}/email-sources/activity`,
    settings: `${API_VERSION_PREFIX}/email-sources/settings`,
    signInStart: (provider: string) => `${API_VERSION_PREFIX}/email-sources/oauth/${provider}/start`,
    signInResult: `${API_VERSION_PREFIX}/email-sources/oauth/result`,
  },
  folderSources: {
    list: `${API_VERSION_PREFIX}/folder-sources`,
    detail: (sourceId: string) => `${API_VERSION_PREFIX}/folder-sources/${sourceId}`,
    pause: (sourceId: string) => `${API_VERSION_PREFIX}/folder-sources/${sourceId}/pause`,
    resume: (sourceId: string) => `${API_VERSION_PREFIX}/folder-sources/${sourceId}/resume`,
    checkAgain: (sourceId: string) => `${API_VERSION_PREFIX}/folder-sources/${sourceId}/check-again`,
    test: `${API_VERSION_PREFIX}/folder-sources/test`,
    browse: `${API_VERSION_PREFIX}/folder-sources/browse`,
    settings: `${API_VERSION_PREFIX}/folder-sources/settings`,
  },
  sourceActivity: `${API_VERSION_PREFIX}/source-activity`,
~~~~

### 2. EDIT `src/app/routing/RouteConstants.ts`

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it.

**Step 1.** Find this exact text:

~~~~ts
  integrationsDeliveries: '/integrations/deliveries',
~~~~

Insert these lines directly AFTER it (keep the found line):

~~~~ts
  integrationsEmailSources: '/integrations/email-sources',
  integrationsWatchedFolders: '/integrations/watched-folders',
~~~~

### 3. EDIT `src/app/routing/routes.tsx`

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it.

**Step 1.** Find this exact text:

~~~~tsx
import { EXPORTS_ENABLED } from '@/features/review-workspace/fieldReview/exportsFlag';
~~~~

Insert these lines directly AFTER it (keep the found line):

~~~~tsx
import { EmailSourcesPage } from '@/modules/integrations/email/EmailSourcesPage';
import { EMAIL_SOURCES_ENABLED } from '@/modules/integrations/email/emailSourcesFlag';
import { WatchedFoldersPage } from '@/modules/integrations/folders/WatchedFoldersPage';
import { WATCHED_FOLDERS_ENABLED } from '@/modules/integrations/folders/watchedFoldersFlag';
~~~~

**Step 2.** Find this exact text:

~~~~tsx
            <Route path={AppRoutes.integrationsDeliveries} element={EXPORTS_ENABLED ? <DeliveriesPage /> : <Navigate to={AppRoutes.integrations} replace />} />
~~~~

Insert these lines directly AFTER it (keep the found line):

~~~~tsx
            <Route path={AppRoutes.integrationsEmailSources} element={EMAIL_SOURCES_ENABLED ? <EmailSourcesPage /> : <Navigate to={AppRoutes.integrations} replace />} />
            <Route path={AppRoutes.integrationsWatchedFolders} element={WATCHED_FOLDERS_ENABLED ? <WatchedFoldersPage /> : <Navigate to={AppRoutes.integrations} replace />} />
~~~~

### 4. EDIT `src/styles/global.css`

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it.

**Step 1.** Find this exact text:

~~~~css
.integrations-card__footer { margin: auto 0 0; padding-top: 14px; }
~~~~

Replace it with:

~~~~css
.integrations-card__footer { margin: auto 0 0; padding-top: 16px; display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
.integrations-card__footer .button { white-space: nowrap; }

/* Primary action for .button (links and buttons). */
.button.primary { background: var(--accent, var(--brand)); border-color: var(--accent, var(--brand)); color: var(--accent-fg, #fff); }
.button.primary:hover:not(:disabled) { background: var(--accent-d, var(--brand-strong)); border-color: var(--accent-d, var(--brand-strong)); color: var(--accent-fg, #fff); }
.button.primary:focus-visible, .button.secondary:focus-visible { outline: 2px solid var(--accent, var(--brand)); outline-offset: 2px; }

/* Breadcrumb above a page title: Integrations > Watched folders. */
.page-crumb { display: flex; align-items: center; gap: 6px; margin: 0 0 6px; font-size: .82rem; color: var(--muted); }
.page-crumb a { color: var(--muted); text-decoration: none; font-weight: 500; }
.page-crumb a:hover { color: var(--accent, var(--brand)); text-decoration: underline; }
.page-crumb__sep { opacity: .6; }
.page-crumb [aria-current='page'] { color: var(--fg); font-weight: 500; }
~~~~

### 5. EDIT `src/modules/integrations/deliveries/DeliveriesPage.tsx`

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it.

**Step 1.** Find this exact text:

~~~~tsx
import { Link, useSearchParams } from 'react-router-dom';
import { AppRoutes } from '@/app/routing/RouteConstants';
~~~~

Replace it with:

~~~~tsx
import { useSearchParams } from 'react-router-dom';
import { IntegrationsBreadcrumb } from '../IntegrationsBreadcrumb';
~~~~

**Step 2.** Find this exact text:

~~~~tsx
          <h1>Deliveries</h1>
          <p className="sub">Track documents sent to external systems. <Link to={AppRoutes.integrations}>Back to Integrations</Link></p>
~~~~

Replace it with:

~~~~tsx
          <IntegrationsBreadcrumb current="Deliveries" />
          <h1>Deliveries</h1>
          <p className="sub">Track documents sent to external systems.</p>
~~~~

### 6. EDIT `openspec/specs/INDEX.md`

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it.

**Step 1.** Find this exact text:

~~~~markdown
| integrations | S-009B | `openspec/specs/integrations/S-009B/spec.md` | Client export and delivery: Export column on Documents, Deliveries page, export drawer, retry, review notice. Depends on S-009A (server) and S-009 |
~~~~

Insert these lines directly AFTER it (keep the found line):

~~~~markdown
| integrations | S-009C | `openspec/specs/integrations/S-009C/spec.md` | Email sources: Microsoft 365 and Gmail intake page, add/edit dialog, activity. Server counterpart in bold-idp-server |
| integrations | S-009D | `openspec/specs/integrations/S-009D/spec.md` | Watched folders: local server folder intake page, add/edit dialog with Browse and Test, folder activity. Server counterpart in bold-idp-server |
~~~~

### 7. CREATE `src/modules/integrations/IntegrationsBreadcrumb.tsx`

New file. Write the content below exactly, every line, nothing changed. Expected length: **13 lines**.

~~~~tsx
import { Link } from 'react-router-dom';
import { AppRoutes } from '@/app/routing/RouteConstants';

/** "Integrations › <page>" above the page title of every Integrations sub-page. */
export function IntegrationsBreadcrumb({ current }: { current: string }) {
  return (
    <nav className="page-crumb" aria-label="Breadcrumb">
      <Link to={AppRoutes.integrations}>Integrations</Link>
      <span className="page-crumb__sep" aria-hidden="true">›</span>
      <span aria-current="page">{current}</span>
    </nav>
  );
}
~~~~

### 8. REPLACE `src/modules/integrations/pages/IntegrationsPage.tsx`

This file already exists. Delete its whole content and write the content below instead. Expected length: **61 lines**.

~~~~tsx
import { Link } from 'react-router-dom';
import { AppRoutes } from '@/app/routing/RouteConstants';
import { EXPORTS_ENABLED } from '@/features/review-workspace/fieldReview/exportsFlag';
import { EMAIL_SOURCES_ENABLED } from '@/modules/integrations/email/emailSourcesFlag';
import { WATCHED_FOLDERS_ENABLED } from '@/modules/integrations/folders/watchedFoldersFlag';

const SOURCES = [
  'Upload',
  EMAIL_SOURCES_ENABLED ? 'Email (Microsoft 365, Gmail)' : 'Email (Future)',
  WATCHED_FOLDERS_ENABLED ? 'Watched folder (local)' : 'Watched folder (Future)',
  'SharePoint (Future)',
  'Cloud Storage (Future)',
];
const DELIVERY_ITEMS = ['Export Job Status', 'Retry Failed Deliveries', 'Delivery History'];
const DESTINATIONS = ['REST API', 'Database', 'CSV Export', 'Enterprise Connectors'];

function PlannedCard({ title, description, items }: { title: string; description: string; items: string[] }) {
  return (
    <section className="card integrations-card" aria-labelledby={`integrations-${title}`}>
      <h2 id={`integrations-${title}`}>{title}</h2>
      <p className="muted">{description}</p>
      <ul>{items.map((item) => <li key={item}>{item}</li>)}</ul>
      <p className="integrations-card__footer"><span className="pill p-warn">Coming Soon</span></p>
    </section>
  );
}

export function IntegrationsPage() {
  return (
    <>
      <div className="ph">
        <div>
          <h1>Integrations</h1>
          <p className="sub">Manage document sources, export destinations and delivery operations.</p>
        </div>
      </div>

      <div className="integrations-cards">
        <section className="card integrations-card" aria-labelledby="integrations-Sources">
          <h2 id="integrations-Sources">Sources</h2>
          <p className="muted">Configure how documents enter the platform.</p>
          <ul>{SOURCES.map((item) => <li key={item}>{item}</li>)}</ul>
          <p className="integrations-card__footer">
            {EMAIL_SOURCES_ENABLED ? <Link className="button primary" to={AppRoutes.integrationsEmailSources}>Open Email sources</Link> : null}
            {WATCHED_FOLDERS_ENABLED ? <Link className="button secondary" to={AppRoutes.integrationsWatchedFolders}>Open Watched folders</Link> : null}
            {!EMAIL_SOURCES_ENABLED && !WATCHED_FOLDERS_ENABLED ? <span className="pill p-warn">Coming Soon</span> : null}
          </p>
        </section>
        <PlannedCard title="Destinations" description="Configure where processed results are delivered." items={DESTINATIONS} />
        <section className="card integrations-card" aria-labelledby="integrations-Deliveries">
          <h2 id="integrations-Deliveries">Deliveries</h2>
          <p className="muted">Track export jobs, retries and delivery execution.</p>
          <ul>{DELIVERY_ITEMS.map((item) => <li key={item}>{item}</li>)}</ul>
          <p className="integrations-card__footer">
            {EXPORTS_ENABLED ? <Link className="button primary" to={AppRoutes.integrationsDeliveries}>Open Deliveries</Link> : <span className="pill p-warn">Coming Soon</span>}
          </p>
        </section>
      </div>
    </>
  );
}
~~~~

### 9. REPLACE `src/modules/integrations/pages/IntegrationsPage.test.tsx`

This file already exists. Delete its whole content and write the content below instead. Expected length: **28 lines**.

~~~~tsx
import { render, screen } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { IntegrationsPage } from './IntegrationsPage';

describe('IntegrationsPage', () => {
  it('shows the Sources, Destinations and Deliveries cards only, with a primary Open Deliveries action', () => {
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><IntegrationsPage /></MemoryRouter></QueryClientProvider>);
    expect(screen.getByRole('heading', { level: 1, name: 'Integrations' })).toBeInTheDocument();
    expect(screen.getByText('Manage document sources, export destinations and delivery operations.')).toBeInTheDocument();
    ['Sources', 'Destinations', 'Deliveries'].forEach((name) => expect(screen.getByRole('heading', { level: 2, name })).toBeInTheDocument());
    // S-009C: Sources now opens Email sources; Destinations is still Coming Soon.
    expect(screen.getAllByText('Coming Soon').length).toBeGreaterThanOrEqual(1);
    expect(screen.getByRole('link', { name: 'Open Email sources' })).toHaveAttribute('href', '/integrations/email-sources');
    expect(screen.getByText('Email (Microsoft 365, Gmail)')).toBeInTheDocument();
    // S-009D: Sources also opens Watched folders.
    expect(screen.getByRole('link', { name: 'Open Watched folders' })).toHaveAttribute('href', '/integrations/watched-folders');
    expect(screen.getByText('Watched folder (local)')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open Deliveries' })).toHaveAttribute('href', '/integrations/deliveries');
    expect(screen.getByRole('link', { name: 'Open Deliveries' })).toHaveClass('button', 'primary');
    expect(screen.getAllByRole('heading', { level: 2 })).toHaveLength(3);
    expect(screen.queryByText('Operational Summary')).toBeNull();
    expect(screen.queryByRole('link', { name: 'Open Monitor' })).toBeNull();
    expect(screen.queryByText(/under development/i)).toBeNull();
    expect(screen.queryByText(/Return to dashboard/i)).toBeNull();
  });
});
~~~~

---

When every file above is done, continue with Part 2.
