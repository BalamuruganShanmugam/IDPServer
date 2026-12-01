# S-009-IMPL Client (bold-idp) — Part 6 of 6: Watched folders tests and behaviour specs

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

Tests for the folders module, then the client S-009C / S-009D behaviour specs. After creating the specs, add an Implementation Log row with your task id to both (see README).

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `src/modules/integrations/folders/watchedFolderRules.test.ts` | CREATE | 43 |
| 2 | `src/modules/integrations/folders/WatchedFoldersPage.test.tsx` | CREATE | 143 |
| 3 | `openspec/specs/integrations/S-009C/spec.md` | CREATE | 67 |
| 4 | `openspec/specs/integrations/S-009D/spec.md` | CREATE | 36 |

---

### 1. CREATE `src/modules/integrations/folders/watchedFolderRules.test.ts`

New file. Write the content below exactly, every line, nothing changed. Expected length: **43 lines**.

~~~~ts
import { describe, expect, it } from 'vitest';
import { afterImportLabel, folderLeaf, newFolderDraft, pathError, toFolderRequest, validateFolderDraft } from './watchedFolderRules';

describe('watched folder rules (S-009D)', () => {
  it('defaults to PDF, JPG and PNG, Move to Processed and a 30 second wait', () => {
    const draft = newFolderDraft();
    expect(draft.fileTypes).toEqual(['PDF', 'JPG', 'PNG']);
    expect(draft.afterImport).toBe('Move');
    expect(draft.processedFolder).toBe('Processed');
    expect(draft.settleSeconds).toBe(30);
  });

  it('rejects network shares, relative paths and ".."', () => {
    expect(pathError('\\\\server\\scans')).toMatch(/Network shares/);
    expect(pathError('Invoices')).toMatch(/full folder path/);
    expect(pathError('D:\\Intake\\..\\Windows')).toMatch(/\.\./);
    expect(pathError('D:\\BoldIdpIntake\\Invoices')).toBeUndefined();
  });

  it('requires a name, a type and distinct single-name subfolders', () => {
    const errors = validateFolderDraft({ ...newFolderDraft(), path: 'D:\\In', fileTypes: [], processedFolder: 'a/b', failedFolder: 'Failed' });
    expect(errors).toMatchObject({ name: 'Enter a name.', fileTypes: 'Choose at least one file type.', processedFolder: 'Enter a folder name (no slashes).' });
    const same = validateFolderDraft({ ...newFolderDraft(), name: 'x', path: 'D:\\In', processedFolder: 'Done', failedFolder: 'done' });
    expect(same.failedFolder).toBe('Use different folders for processed and failed files.');
  });

  it('does not need a processed subfolder when files are deleted', () => {
    const draft = { ...newFolderDraft(), name: 'x', path: 'D:\\In', afterImport: 'Delete' as const, processedFolder: '' };
    expect(validateFolderDraft(draft)).toEqual({});
    expect(toFolderRequest(draft).processedFolder).toBeNull();
    expect(afterImportLabel(draft)).toBe('Delete the file');
  });

  it('sends types in a fixed order and an empty pattern as null', () => {
    const body = toFolderRequest({ ...newFolderDraft(), name: ' Scanner ', path: ' D:\\In ', fileTypes: ['PNG', 'PDF'] });
    expect(body).toMatchObject({ name: 'Scanner', path: 'D:\\In', fileTypes: ['PDF', 'PNG'], namePattern: null });
  });

  it('takes the last folder name as a default name', () => {
    expect(folderLeaf('D:\\BoldIdpIntake\\Invoices')).toBe('Invoices');
    expect(folderLeaf('D:\\')).toBe('');
  });
});
~~~~

### 2. CREATE `src/modules/integrations/folders/WatchedFoldersPage.test.tsx`

New file. Write the content below exactly, every line, nothing changed. Expected length: **143 lines**.

~~~~tsx
import { cleanup, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { afterAll, afterEach, beforeAll, describe, expect, it } from 'vitest';
import { WatchedFoldersPage } from './WatchedFoldersPage';

const folder = (over: Record<string, unknown> = {}) => ({
  id: 'f1', name: 'Scanner inbox', path: 'D:\\BoldIdpIntake\\Scanner', includeSubfolders: false, fileTypes: ['PDF', 'JPG', 'PNG'], namePattern: null,
  settleSeconds: 30, afterImport: 'Move', processedFolder: 'Processed', failedFolder: 'Failed', maxRetries: 3, pollIntervalMinutes: 5, enabled: true,
  status: 'Active', connectionError: null, lastCheckedOn: '2026-11-24T09:42:00Z', importedToday: 4, createdOn: '2026-11-20T10:00:00Z', updatedOn: '2026-11-20T10:00:00Z', ...over,
});

let folders = [folder(), folder({ id: 'f2', name: 'AP drop', path: 'D:\\BoldIdpIntake\\AP', status: 'NeedsAttention', connectionError: 'Folder not found. It may have been renamed or removed.' })];
let enabled = true;
let listFails = false;
const calls: Array<{ method: string; path: string; body?: unknown }> = [];

const server = setupServer(
  http.get(/\/api\/v1\/folder-sources\/settings$/, () => HttpResponse.json({ enabled, allowedRoots: enabled ? ['D:\\BoldIdpIntake'] : [], fileTypes: ['PDF', 'JPG', 'PNG'], maxFileSizeMb: 100 })),
  http.get(/\/api\/v1\/folder-sources\/browse/, ({ request }) => {
    const path = new URL(request.url).searchParams.get('path');
    return path
      ? HttpResponse.json({ path, parent: null, folders: [`${path}\\Invoices`] })
      : HttpResponse.json({ path: null, parent: null, folders: ['D:\\BoldIdpIntake'] });
  }),
  http.get(/\/api\/v1\/source-activity/, () => HttpResponse.json({
    items: [
      { id: 'a1', sourceId: 'f1', sourceName: 'Scanner inbox', receivedOn: '2026-11-24T09:40:00Z', from: 'INV-001.pdf', subject: 'Watched folder', attachmentCount: 1, result: 'Imported', detail: 'Moved to Processed.', documentIds: ['d1'], occurredOn: '2026-11-24T09:42:00Z' },
      { id: 'a2', sourceId: 'e1', sourceName: 'Supplier mailbox', receivedOn: '2026-11-24T09:00:00Z', from: 'billing@northwind.example', subject: 'Invoice', attachmentCount: 1, result: 'Imported', detail: 'Email row.', documentIds: [], occurredOn: '2026-11-24T09:00:00Z' },
    ], page: 1, pageSize: 100, total: 2,
  })),
  http.get(/\/api\/v1\/folder-sources$/, () => (listFails ? HttpResponse.json({ title: 'Down' }, { status: 500 }) : HttpResponse.json(folders))),
  http.post(/\/api\/v1\/folder-sources\/test$/, async ({ request }) => {
    calls.push({ method: 'POST', path: 'test', body: await request.json() });
    return HttpResponse.json({ succeeded: true, checks: [{ name: 'Allowed folder', passed: true, detail: null }, { name: 'Files waiting', passed: true, detail: '2 matching files will be imported.' }] });
  }),
  http.post(/\/api\/v1\/folder-sources$/, async ({ request }) => {
    const body = await request.json() as Record<string, unknown>;
    calls.push({ method: 'POST', path: 'create', body });
    return HttpResponse.json(folder({ id: 'f3', ...body }), { status: 201 });
  }),
  http.post(/\/api\/v1\/folder-sources\/([^/]+)\/(pause|resume|check-again)$/, ({ request }) => {
    calls.push({ method: 'POST', path: new URL(request.url).pathname.split('/').slice(-2).join('/') });
    return HttpResponse.json(folder());
  }),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'bypass' }));
afterEach(() => {
  cleanup();
  server.resetHandlers();
  calls.length = 0;
  enabled = true;
  listFails = false;
  folders = [folder(), folder({ id: 'f2', name: 'AP drop', path: 'D:\\BoldIdpIntake\\AP', status: 'NeedsAttention', connectionError: 'Folder not found. It may have been renamed or removed.' })];
});
afterAll(() => server.close());

const open = () => render(
  <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
    <MemoryRouter><WatchedFoldersPage /></MemoryRouter>
  </QueryClientProvider>,
);

describe('Watched folders page (S-009D)', () => {
  it('lists folders with status, imported today and the attention banner', async () => {
    open();
    const table = await screen.findByRole('table', { name: 'Watched folders' });
    expect(within(table).getByText('Scanner inbox')).toBeInTheDocument();
    expect(within(table).getByText('Needs attention')).toBeInTheDocument();
    expect(within(table).getByText('Folder not found. It may have been renamed or removed.')).toBeInTheDocument();
    expect(within(table).getAllByText('Move to Processed')).toHaveLength(2);
    expect(screen.getByText('1 watched folder stopped importing.')).toBeInTheDocument();
  });

  it('checks a folder again', async () => {
    open();
    await userEvent.click(await screen.findByRole('button', { name: 'Check again' }));
    expect(await screen.findByText('AP drop will be checked again within a minute.')).toBeInTheDocument();
    expect(calls).toContainEqual({ method: 'POST', path: 'f2/check-again' });
  });

  it('pauses a folder', async () => {
    open();
    await userEvent.click(await screen.findByRole('button', { name: 'Pause Scanner inbox' }));
    expect(await screen.findByText('Scanner inbox paused. New files stay in the folder.')).toBeInTheDocument();
    expect(calls).toContainEqual({ method: 'POST', path: 'f1/pause' });
  });

  it('shows only folder rows in the activity table', async () => {
    open();
    const table = await screen.findByRole('table', { name: 'Folder activity' });
    expect(within(table).getByText('INV-001.pdf')).toBeInTheDocument();
    expect(within(table).queryByText('Email row.')).toBeNull();
  });

  it('warns when the server has no allowed folders', async () => {
    enabled = false;
    open();
    expect(await screen.findByText(/Watched folders are not configured on this server/)).toBeInTheDocument();
  });

  it('shows an error with Try again when folders fail to load', async () => {
    listFails = true;
    open();
    expect(await screen.findByText('Watched folders unavailable')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  });

  it('blocks saving without a name or folder', async () => {
    open();
    await userEvent.click(await screen.findByRole('button', { name: 'Add watched folder' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add watched folder' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save and start' }));
    expect(within(dialog).getByText('Enter a name.')).toBeInTheDocument();
    expect(within(dialog).getByText('Choose the folder to watch.')).toBeInTheDocument();
    expect(calls.filter((c) => c.path === 'create')).toHaveLength(0);
  });

  it('picks a folder with Browse, tests it and saves it', async () => {
    open();
    await userEvent.click(await screen.findByRole('button', { name: 'Add watched folder' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add watched folder' });
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Browse…' }));
    await userEvent.click(await within(dialog).findByRole('button', { name: 'BoldIdpIntake' }));
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Invoices' }));
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Use this folder' }));
    expect(within(dialog).getByLabelText('Folder on the Bold IDP server *')).toHaveValue('D:\\BoldIdpIntake\\Invoices');
    expect(within(dialog).getByLabelText('Name *')).toHaveValue('Invoices');

    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'PNG' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Test folder' }));
    expect(await within(dialog).findByText('Folder is ready.')).toBeInTheDocument();

    await userEvent.click(within(dialog).getByRole('button', { name: 'Save and start' }));
    await screen.findByRole('table', { name: 'Watched folders' });
    const created = calls.find((c) => c.path === 'create');
    expect(created?.body).toMatchObject({ name: 'Invoices', path: 'D:\\BoldIdpIntake\\Invoices', fileTypes: ['PDF', 'JPG'], afterImport: 'Move', processedFolder: 'Processed' });
  });
});
~~~~

### 3. CREATE `openspec/specs/integrations/S-009C/spec.md`

New file. Write the content below exactly, every line, nothing changed. Expected length: **67 lines**.

~~~~markdown
# S-009C Client Email Sources

Spec format: leaf-v3
Specification ID: S-009C
Domain: integrations
Repository: client (server counterpart: bold-idp-server `openspec/specs/integrations/S-009C/spec.md`)
Work item: IDP-0000 (placeholder, replace with the ADO id before commit)
Status: DRAFT
Version: 1.1
Depends on: S-009C server API, S-009 Integrations

Design source: `Bold IDP - Email integration (updated).html` and `email-source-template.html`.

## 1. Scope
- Route `/integrations/email-sources` (Email sources page), linked from the Integrations Sources card.
- List of sources with connection, watched folder and schedule, after-import action and failure folder, status, last checked and actions (Sign in again, Edit, Pause/Resume, Delete).
- Banner when one or more sources need attention.
- Add/Edit dialog for Microsoft 365 (Outlook) and Gmail / Google Workspace.
- Email activity table (newest first).
- Flag `VITE_BOLD_IDP_EMAIL_SOURCES_ENABLED` (on unless `false`). When off, the route redirects to Integrations and the Sources card shows "Coming Soon".

Out of scope: real OAuth pop-ups (sign-in is simulated against the fake server connectors), activity filters, paging beyond the first 50 activity rows.

## 2. Dialog rules
- Type choice only when adding. Changing type clears the account, mailbox, folder and sets default failure folder (`Failed` / `Bold IDP - Failed`).
- Sign in sets the account (simulated). The folder/label picker is disabled until signed in and is loaded from `GET /email-sources/folders`.
- Mailbox address only for Microsoft 365.
- After Import options follow the server table (S-009C server §3). Options not valid for the unread setting are not rendered, with no warning text. If the current action becomes invalid, the first valid option is selected.
- Imported folder field only when the action moves the email (Microsoft 365 MarkReadAndMove or Move).
- Failure folder/label always required; retry count 1, 3 or 5; ignore inline images toggle. These three are tagged "Proposed".
- Client validation mirrors the server (name, account, mailbox, folders). Server field errors are shown in the dialog.
- Test connection shows each check returned by `POST /email-sources/test`.
- Dialog: `role="dialog"`, `aria-modal`, Esc closes, focus moves into the dialog and returns on close.

## 3. Acceptance criteria
- AC-UI-01 The page lists sources with status pills Active, Paused and Needs attention.
- AC-UI-02 A banner shows when a source needs attention; "Sign in again" calls reconnect.
- AC-UI-03 Gmail with Only unread off offers only Archive and Move to Trash.
- AC-UI-04 Microsoft 365 shows the imported folder field only for move actions.
- AC-UI-05 Saving without a name or account shows an error and sends no request.
- AC-UI-06 Saving a valid source posts it and refreshes the list.
- AC-UI-07 Pause and Resume call the API.
- AC-UI-08 Activity rows show result pills and details.
- AC-UI-09 Load failure shows an error state with Try again.

## 4. Test map
- `src/modules/integrations/email/emailSourceRules.test.ts` (AC-UI-03, AC-UI-04, AC-UI-05)
- `src/modules/integrations/email/EmailSourcesPage.test.tsx` (AC-UI-01, 02, 06, 07, 08, 09)
- `src/modules/integrations/pages/IntegrationsPage.test.tsx` (Sources card link)

# v1.1 Real sign-in

- `GET /email-sources/settings` decides the mode. Fake: page notice "Simulated mode", dialog note "Simulated sign-in", test result "Simulated connection works".
- Live: **Sign in with Microsoft / Google** opens a popup (opened before any request, so it is not blocked), calls `/oauth/{provider}/start`,
  then polls `/oauth/result` every second; a postMessage from the server origin only triggers an early poll. Cancel, timeout (5 minutes),
  blocked popup, failed and expired sign-in show messages. The new `connectionId` is sent on save, test and folder loading.
- Sign in again on the sources page uses the same popup, then `POST /reconnect { connectionId }`.
- Buttons are disabled with a note when the provider is not configured on the server.
- Tests: `emailSignIn.test.ts`, Live and blocked-popup cases in `EmailSourcesPage.test.tsx`.

# Implementation Log

| Task | Date | Change | Gates |
|---|---|---|---|
| IDP-0000 | 2026-11-23 | Email sources page, dialog, API client, route, Integrations card link, tests | New tests run in an isolated copy; full `npm run local-test` NOT RUN |
| IDP-0000 | 2026-11-23 | v1.1: popup sign-in, simulated-mode labels, connectionId on requests | 25 integrations tests pass in an isolated copy; full `npm run local-test` NOT RUN |
| IDP-0000 | 2026-11-24 | Read-only Microsoft 365 (server `readOnlyProviders`): only "Leave in mailbox", own mailbox fixed, failure folder hidden, notice | 41 integrations tests pass in an isolated copy; full `npm run local-test` NOT RUN |
~~~~

### 4. CREATE `openspec/specs/integrations/S-009D/spec.md`

New file. Write the content below exactly, every line, nothing changed. Expected length: **36 lines**.

~~~~markdown
# S-009D Client Watched Folders (local folder)

Spec format: leaf-v3
Specification ID: S-009D
Domain: integrations
Repository: client (server counterpart: bold-idp-server `openspec/specs/integrations/S-009D/spec.md`)
Work item: IDP-0000 (placeholder)
Status: IMPLEMENTED (v1). Mockup: `watched-folder-template.html`
Version: 1.0
Depends on: S-009D server API, S-009C client patterns

## 1. Scope
- Route `/integrations/watched-folders`, linked from the Integrations Sources card ("Open Watched folders").
- List: name and path, file types / pattern / subfolders / schedule, after import and failure folder, status, last checked, files today; actions Check again (Needs attention only), Edit, Pause/Resume, Delete.
- Banner when a folder needs attention. Note when the server has no allowed roots ("Watched folders are not configured on the server").
- **Folder activity** table: the folder rows of the shared Source activity log (`GET /source-activity`).
- Add/Edit dialog per the mockup: Name; Folder path with **Browse…** (allowed roots only); Include subfolders; File types (PDF, JPG, PNG, default all); File name pattern; Wait until unchanged (10/30/60/120 s); After import Move to Processed (default) or Delete; Processed folder (only for Move); Failed folder; Retries (1/3/5); Schedule (1/5/15/60 min); Start importing after saving (add only); Test connection; Save.
- Client validation mirrors the server: name, path inside an allowed root, at least one type, single-name Processed/Failed folders that differ. Server field errors shown in the dialog.
- Flag `VITE_BOLD_IDP_WATCHED_FOLDERS_ENABLED` (on unless `false`).

## 2. Acceptance criteria
- AC-UI-01 List shows status pills and the attention banner; Check again calls the API.
- AC-UI-02 Browse shows only folders under the allowed roots and fills the path.
- AC-UI-03 A path outside the allowed roots shows "This folder is outside the allowed folders." and sends nothing.
- AC-UI-04 Processed folder field shows only for Move.
- AC-UI-05 Saving with no file type selected is blocked.
- AC-UI-06 Test connection lists each check.
- AC-UI-07 Folder activity shows the rows of watched folders only.

# Implementation Log

| Task | Date | Change | Gates |
|---|---|---|---|
| IDP-0000 | 2026-11-24 | Draft spec and mockup for review | n/a (no code) |
| IDP-0000 | 2026-11-24 | v0.2: PDF, JPG, PNG only; no network share option | n/a (no code) |
| IDP-0000 | 2026-11-24 | v1.0: implemented `/integrations/watched-folders` page, add/edit dialog with Browse and Test folder, hooks, API, flag, Integrations card link, tests | Run locally: `npm run lint`, `npm run typecheck`, `npm test` |
~~~~

---

This is the last part. Go to **Verify** in `README.md`.
