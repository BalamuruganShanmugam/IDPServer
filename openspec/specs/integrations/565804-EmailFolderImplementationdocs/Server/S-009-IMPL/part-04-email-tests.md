# S-009-IMPL Client (bold-idp) — Part 4 of 6: Email sources: tests

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

Vitest + MSW tests for rules, sign-in and the page.

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `src/modules/integrations/email/emailSourceRules.test.ts` | CREATE | 61 |
| 2 | `src/modules/integrations/email/emailSignIn.test.ts` | CREATE | 49 |
| 3 | `src/modules/integrations/email/EmailSourcesPage.test.tsx` | CREATE | 205 |

---

### 1. CREATE `src/modules/integrations/email/emailSourceRules.test.ts`

New file. Write the content below exactly, every line, nothing changed. Expected length: **61 lines**.

~~~~ts
import { describe, expect, it } from 'vitest';
import { allowedActions, changeType, newDraft, normalize, parseSenders, requiresImportedFolder, toRequest, validateDraft } from './emailSourceRules';

describe('email source rules (S-009C)', () => {
  it('offers only valid after-import actions for each type and unread setting (AC-UI-03)', () => {
    expect(allowedActions('Gmail', true)).toEqual(['MarkReadAndArchive', 'MarkRead', 'Archive', 'MoveToTrash']);
    expect(allowedActions('Gmail', false)).toEqual(['Archive', 'MoveToTrash']);
    expect(allowedActions('Microsoft365', true)).toEqual(['MarkReadAndMove', 'MarkRead', 'Move', 'MoveToDeletedItems']);
    expect(allowedActions('Microsoft365', false)).toEqual(['Move', 'MoveToDeletedItems']);
  });

  it('switches to the first valid action when unread is turned off', () => {
    const draft = normalize({ ...newDraft('Gmail'), onlyUnread: false });
    expect(draft.afterImport).toBe('Archive');
    const kept = normalize({ ...newDraft('Microsoft365'), afterImport: 'MoveToDeletedItems', onlyUnread: false });
    expect(kept.afterImport).toBe('MoveToDeletedItems');
  });

  it('needs the imported folder only for move actions (AC-UI-04)', () => {
    expect(requiresImportedFolder('MarkReadAndMove')).toBe(true);
    expect(requiresImportedFolder('Move')).toBe(true);
    expect(requiresImportedFolder('MarkRead')).toBe(false);
    expect(requiresImportedFolder('Archive')).toBe(false);
    expect(toRequest({ ...newDraft('Microsoft365'), afterImport: 'MarkRead' }).importedFolder).toBeNull();
  });

  it('requires a name and a signed-in account (AC-UI-05)', () => {
    const errors = validateDraft(newDraft('Gmail'));
    expect(errors.name).toBe('Enter a name.');
    expect(errors.account).toBe('Sign in first.');
    expect(errors.mailboxAddress).toBeUndefined();
  });

  it('requires a Microsoft 365 mailbox and distinct failure folder', () => {
    const errors = validateDraft({ ...newDraft('Microsoft365'), name: 'AP', account: 'ap@contoso.com', mailboxAddress: 'nope', failedFolder: 'processed' });
    expect(errors.mailboxAddress).toBeDefined();
    expect(errors.failedFolder).toBe('Use different folders for imported and failed emails.');
    expect(validateDraft({ ...newDraft('Gmail'), name: 'PO', account: 'po@example.com', failedFolder: '' }).failedFolder).toBe('Enter the label for emails that fail.');
  });

  it('accepts a complete source', () => {
    expect(validateDraft({ ...newDraft('Microsoft365'), name: 'AP', account: 'ap@contoso.com', mailboxAddress: 'invoices@contoso.com' })).toEqual({});
  });

  it('changing type resets provider fields but keeps name and filters', () => {
    const changed = changeType({ ...newDraft('Microsoft365'), name: 'AP', account: 'ap@contoso.com', subjectContains: 'Invoice' }, 'Gmail');
    expect(changed).toMatchObject({ type: 'Gmail', name: 'AP', subjectContains: 'Invoice', account: '', failedFolder: 'Bold IDP - Failed', afterImport: 'MarkReadAndArchive' });
  });

  it('splits sender lists and drops duplicates', () => {
    expect(parseSenders(' *@a.com, b@c.com ,, B@C.com')).toEqual(['*@a.com', 'b@c.com']);
  });

  it('allows only Leave in mailbox for read-only Microsoft 365 and keeps the own mailbox', () => {
    expect(allowedActions('Microsoft365', true, true)).toEqual(['LeaveInMailbox']);
    expect(allowedActions('Gmail', true, true)).toEqual(['MarkReadAndArchive', 'MarkRead', 'Archive', 'MoveToTrash']);
    const draft = normalize({ ...newDraft('Microsoft365'), name: 'x', account: 'me@contoso.example', mailboxAddress: 'shared@contoso.example' }, true);
    expect(draft).toMatchObject({ afterImport: 'LeaveInMailbox', mailboxAddress: 'me@contoso.example' });
    expect(validateDraft({ ...draft, failedFolder: '' }, true)).toEqual({});
  });
});
~~~~

### 2. CREATE `src/modules/integrations/email/emailSignIn.test.ts`

New file. Write the content below exactly, every line, nothing changed. Expected length: **49 lines**.

~~~~ts
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { SignInError, signInWithPopup } from './emailSignIn';

let result: () => Response = () => HttpResponse.json({ status: 'Pending' });
const server = setupServer(
  http.post(/\/api\/v1\/email-sources\/oauth\/(google|microsoft)\/start$/, () => HttpResponse.json({ authorizationUrl: 'https://login.example/authorize', state: 's1' })),
  http.get(/\/api\/v1\/email-sources\/oauth\/result/, () => result()),
);
beforeAll(() => server.listen({ onUnhandledRequest: 'bypass' }));
afterEach(() => { server.resetHandlers(); result = () => HttpResponse.json({ status: 'Pending' }); });
afterAll(() => server.close());

const fakePopup = () => ({ location: { href: '' }, closed: false, close: vi.fn() });

describe('popup sign-in (S-009C v1.1)', () => {
  it('opens the window first, then sends it to the provider and resolves from polling', async () => {
    const popup = fakePopup();
    const openWindow = vi.fn().mockReturnValue(popup);
    result = () => HttpResponse.json({ status: 'Completed', connectionId: 'c9', account: 'ap@contoso.com' });
    await expect(signInWithPopup('Microsoft365', { openWindow, pollMs: 10 })).resolves.toEqual({ connectionId: 'c9', account: 'ap@contoso.com' });
    expect(openWindow.mock.calls[0][0]).toBe('about:blank');
    expect(popup.location.href).toBe('https://login.example/authorize');
    expect(popup.close).toHaveBeenCalled();
  });

  it('reports a failed sign-in from the server', async () => {
    result = () => HttpResponse.json({ status: 'Failed', error: 'Access was not granted.' });
    await expect(signInWithPopup('Gmail', { openWindow: () => fakePopup() as unknown as Window, pollMs: 10 })).rejects.toThrow('Access was not granted.');
  });

  it('reports an expired sign-in', async () => {
    result = () => HttpResponse.json({ title: 'SignInNotFound' }, { status: 404 });
    await expect(signInWithPopup('Gmail', { openWindow: () => fakePopup() as unknown as Window, pollMs: 10 })).rejects.toThrow('The sign-in did not finish on the server.');
  });

  it('is cancelled by the caller and times out', async () => {
    const controller = new AbortController();
    const pending = signInWithPopup('Gmail', { openWindow: () => fakePopup() as unknown as Window, pollMs: 10, signal: controller.signal });
    controller.abort();
    await expect(pending).rejects.toMatchObject({ cancelled: true });
    await expect(signInWithPopup('Gmail', { openWindow: () => fakePopup() as unknown as Window, pollMs: 10, timeoutMs: 30 })).rejects.toThrow('Sign-in took too long. Try again.');
  });

  it('fails clearly when the popup is blocked', async () => {
    await expect(signInWithPopup('Gmail', { openWindow: () => null })).rejects.toBeInstanceOf(SignInError);
  });
});
~~~~

### 3. CREATE `src/modules/integrations/email/EmailSourcesPage.test.tsx`

New file. Write the content below exactly, every line, nothing changed. Expected length: **205 lines**.

~~~~tsx
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { EmailSourcesPage } from './EmailSourcesPage';
import { POPUP_BLOCKED_MESSAGE, serverOrigin } from './emailSignIn';

const source = (over: Record<string, unknown> = {}) => ({
  id: 's1', name: 'Supplier invoices', type: 'Microsoft365', account: 'ap@contoso.example', mailboxAddress: 'ap@contoso.example', folder: 'Inbox/Invoices',
  allowedSenders: [], subjectContains: 'Invoice', onlyUnread: true, ignoreInlineImages: true, afterImport: 'MarkReadAndMove', importedFolder: 'Processed',
  failedFolder: 'Failed', maxRetries: 3, pollIntervalMinutes: 5, enabled: true, status: 'Active', connectionError: null,
  lastCheckedOn: '2026-11-23T09:42:00Z', createdOn: '2026-11-20T10:00:00Z', updatedOn: '2026-11-20T10:00:00Z', ...over,
});

let sources = [source(), source({ id: 's2', name: 'Finance shared mailbox', status: 'NeedsAttention', connectionError: 'Sign-in expired.' })];
let listFails = false;
let mode = 'Fake';
let readOnly = false;
const calls: Array<{ method: string; path: string; body?: unknown }> = [];

const server = setupServer(
  http.get(/\/api\/v1\/email-sources\/settings$/, () => HttpResponse.json({ connectorMode: mode, providers: { Microsoft365: mode === 'Live', Gmail: mode === 'Live' }, readOnlyProviders: readOnly ? ['Microsoft365'] : [] })),
  http.post(/\/api\/v1\/email-sources\/oauth\/(google|microsoft)\/start$/, async ({ request }) => {
    calls.push({ method: 'POST', path: 'start', body: await request.json() });
    return HttpResponse.json({ authorizationUrl: 'https://accounts.example/auth?state=st1', state: 'st1' });
  }),
  http.get(/\/api\/v1\/email-sources\/oauth\/result/, () => HttpResponse.json({ status: 'Completed', connectionId: 'c1', account: 'po@example.com' })),
  http.get(/\/api\/v1\/email-sources\/activity/, () => HttpResponse.json({
    items: [
      { id: 'a1', sourceId: 's1', sourceName: 'Supplier invoices', receivedOn: '2026-11-23T09:42:00Z', from: 'billing@northwind.example', subject: 'Invoice INV-2024', attachmentCount: 1, result: 'Imported', detail: '1 file imported.', documentIds: ['d1'], occurredOn: '2026-11-23T09:42:00Z' },
      { id: 'a2', sourceId: 's1', sourceName: 'Supplier invoices', receivedOn: '2026-11-23T08:40:00Z', from: 'sales@unknown.example', subject: 'Offer', attachmentCount: 1, result: 'Skipped', detail: 'Sender is not on the allowed list.', documentIds: [], occurredOn: '2026-11-23T08:40:00Z' },
    ], page: 1, pageSize: 50, total: 2,
  })),
  http.get(/\/api\/v1\/email-sources\/folders/, () => HttpResponse.json(['Inbox', 'Invoices', 'Purchase Orders', 'Archive', 'Trash'])),
  http.get(/\/api\/v1\/email-sources$/, () => (listFails ? HttpResponse.json({ title: 'Down' }, { status: 500 }) : HttpResponse.json(sources))),
  http.post(/\/api\/v1\/email-sources$/, async ({ request }) => {
    const body = await request.json() as Record<string, unknown>;
    calls.push({ method: 'POST', path: 'create', body });
    return HttpResponse.json(source({ id: 's3', ...body, status: 'Active' }), { status: 201 });
  }),
  http.post(/\/api\/v1\/email-sources\/([^/]+)\/(pause|resume|reconnect)$/, async ({ request }) => {
    const path = new URL(request.url).pathname.split('/').slice(-2).join('/');
    calls.push(path.endsWith('reconnect') ? { method: 'POST', path, body: await request.json() } : { method: 'POST', path });
    return HttpResponse.json(source());
  }),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'bypass' }));
afterEach(() => {
  cleanup();
  server.resetHandlers();
  calls.length = 0;
  listFails = false;
  mode = 'Fake';
  readOnly = false;
  vi.restoreAllMocks();
  sources = [source(), source({ id: 's2', name: 'Finance shared mailbox', status: 'NeedsAttention', connectionError: 'Sign-in expired.' })];
});
afterAll(() => server.close());

const open = () => render(
  <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
    <MemoryRouter><EmailSourcesPage /></MemoryRouter>
  </QueryClientProvider>,
);

describe('Email sources page (S-009C)', () => {
  it('lists sources with status pills and the attention banner (AC-UI-01, AC-UI-02)', async () => {
    open();
    const table = await screen.findByRole('table', { name: 'Email sources' });
    expect(within(table).getByText('Supplier invoices')).toBeInTheDocument();
    expect(within(table).getByText('Active')).toBeInTheDocument();
    expect(within(table).getByText('Needs attention')).toBeInTheDocument();
    expect(within(table).getAllByText('Mark as read and move to a folder')).toHaveLength(2);
    expect(screen.getByText('1 email source stopped importing.')).toBeInTheDocument();
  });

  it('signs a source in again (AC-UI-02)', async () => {
    open();
    await userEvent.click(await screen.findByRole('button', { name: 'Sign in again' }));
    expect(await screen.findByText('Finance shared mailbox is signed in again.')).toBeInTheDocument();
    expect(calls).toContainEqual({ method: 'POST', path: 's2/reconnect', body: { account: 'ap@contoso.example', connectionId: null } });
  });

  it('pauses a source (AC-UI-07)', async () => {
    open();
    await userEvent.click(await screen.findByRole('button', { name: 'Pause Supplier invoices' }));
    expect(await screen.findByText('Supplier invoices paused. New email stays in the mailbox.')).toBeInTheDocument();
    expect(calls).toContainEqual({ method: 'POST', path: 's1/pause' });
  });

  it('shows activity with result pills (AC-UI-08)', async () => {
    open();
    const table = await screen.findByRole('table', { name: 'Email activity' });
    expect(within(table).getByText('Imported')).toBeInTheDocument();
    expect(within(table).getByText('Sender is not on the allowed list.')).toBeInTheDocument();
  });

  it('shows an error with Try again when sources fail to load (AC-UI-09)', async () => {
    listFails = true;
    open();
    expect(await screen.findByText('Email sources unavailable')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  });

  it('blocks saving without a name or account (AC-UI-05)', async () => {
    open();
    await userEvent.click(await screen.findByRole('button', { name: 'Add email source' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add email source' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save and start' }));
    expect(within(dialog).getByText('Enter a name.')).toBeInTheDocument();
    expect(within(dialog).getByText('Sign in first.')).toBeInTheDocument();
    expect(calls.filter((c) => c.path === 'create')).toHaveLength(0);
  });

  it('adds a Gmail source with only valid actions and posts it (AC-UI-03, AC-UI-06)', async () => {
    open();
    await userEvent.click(await screen.findByRole('button', { name: 'Add email source' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add email source' });
    await userEvent.click(within(dialog).getByRole('radio', { name: /Gmail \/ Google Workspace/ }));
    await userEvent.type(within(dialog).getByLabelText('Name *'), 'Purchase orders');
    await userEvent.type(within(dialog).getByLabelText('Google account *'), 'orders@example.com');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Sign in with Google' }));
    expect(within(dialog).getByText('orders@example.com')).toBeInTheDocument();
    expect(within(dialog).queryByLabelText('Mailbox address *')).toBeNull();

    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'Only unread messages' }));
    const action = within(dialog).getByLabelText('Then');
    expect(within(action).getAllByRole('option').map((o) => o.textContent)).toEqual(['Archive', 'Move to Trash']);
    expect(within(dialog).queryByText(/should not be selected/i)).toBeNull();

    await userEvent.click(within(dialog).getByRole('button', { name: 'Save and start' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Add email source' })).toBeNull());
    const created = calls.find((c) => c.path === 'create');
    expect(created?.body).toMatchObject({ name: 'Purchase orders', type: 'Gmail', account: 'orders@example.com', onlyUnread: false, afterImport: 'Archive', failedFolder: 'Bold IDP - Failed', mailboxAddress: null });
  });

  it('shows the imported folder only for move actions (AC-UI-04)', async () => {
    open();
    await userEvent.click(await screen.findByRole('button', { name: 'Edit Supplier invoices' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit email source' });
    expect(within(dialog).getByLabelText('Folder for imported emails *')).toHaveValue('Processed');
    await userEvent.selectOptions(within(dialog).getByLabelText('Then'), 'MarkRead');
    expect(within(dialog).queryByLabelText('Folder for imported emails *')).toBeNull();
  });

  it('shows the simulated-mode notice in Fake mode', async () => {
    open();
    expect(await screen.findByText(/Simulated mode: sign-in and mailboxes are simulated on the server/)).toBeInTheDocument();
  });

  it('signs in through the popup in Live mode and saves the connection', async () => {
    mode = 'Live';
    const popup = { location: { href: '' }, closed: false, close: vi.fn() };
    const openSpy = vi.spyOn(window, 'open').mockReturnValue(popup as unknown as Window);
    open();
    await userEvent.click(await screen.findByRole('button', { name: 'Add email source' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add email source' });
    await userEvent.click(within(dialog).getByRole('radio', { name: /Gmail \/ Google Workspace/ }));
    await userEvent.type(within(dialog).getByLabelText('Name *'), 'Purchase orders');
    expect(within(dialog).queryByText(/Simulated sign-in/)).toBeNull();

    await userEvent.click(await within(dialog).findByRole('button', { name: 'Sign in with Google' }));
    expect(openSpy).toHaveBeenCalledWith('about:blank', 'bold-idp-email-sign-in', expect.any(String));
    await waitFor(() => expect(popup.location.href).toBe('https://accounts.example/auth?state=st1'));
    window.dispatchEvent(new MessageEvent('message', { origin: serverOrigin(), data: { type: 'bold-idp-email-sign-in', state: 'st1' } }));

    expect(await within(dialog).findByText('po@example.com', {}, { timeout: 3000 })).toBeInTheDocument();
    expect(calls.find((c) => c.path === 'start')?.body).toEqual({ clientOrigin: window.location.origin });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save and start' }));
    await waitFor(() => expect(calls.find((c) => c.path === 'create')?.body).toMatchObject({ type: 'Gmail', account: 'po@example.com', connectionId: 'c1' }));
  });

  it('explains a blocked popup', async () => {
    mode = 'Live';
    vi.spyOn(window, 'open').mockReturnValue(null);
    open();
    await userEvent.click(await screen.findByRole('button', { name: 'Add email source' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add email source' });
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Sign in with Microsoft' }));
    expect(await within(dialog).findByText(POPUP_BLOCKED_MESSAGE)).toBeInTheDocument();
  });

  it('offers only Leave in mailbox when Microsoft 365 is read-only on the server', async () => {
    readOnly = true;
    open();
    await userEvent.click(await screen.findByRole('button', { name: 'Add email source' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add email source' });
    await userEvent.type(within(dialog).getByLabelText('Name *'), 'My invoices');
    await userEvent.type(within(dialog).getByLabelText('Microsoft account *'), 'me@contoso.example');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Sign in with Microsoft' }));

    expect(await within(dialog).findByText(/Read-only access \(testing\)/)).toBeInTheDocument();
    expect(within(dialog).getByLabelText('Mailbox address *')).toHaveValue('me@contoso.example');
    const action = within(dialog).getByLabelText('Then');
    expect(within(action).getAllByRole('option').map((o) => o.textContent)).toEqual(['Leave in mailbox (read-only access)']);
    expect(within(dialog).queryByLabelText(/Folder for emails that fail/)).toBeNull();

    await userEvent.click(within(dialog).getByRole('button', { name: 'Save and start' }));
    await waitFor(() => expect(calls.find((c) => c.path === 'create')?.body).toMatchObject({ type: 'Microsoft365', afterImport: 'LeaveInMailbox', mailboxAddress: 'me@contoso.example' }));
  });
});
~~~~

---

When every file above is done, continue with Part 5.
