# S-009-IMPL Client (bold-idp) — Part 2 of 6: Email sources: rules, API client, hooks, sign-in popup, styles

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

Everything the email pages use except the React components.

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `src/modules/integrations/email/emailSourcesFlag.ts` | CREATE | 2 |
| 2 | `src/modules/integrations/email/emailSourceRules.ts` | CREATE | 150 |
| 3 | `src/modules/integrations/email/emailSourcesApi.ts` | CREATE | 125 |
| 4 | `src/modules/integrations/email/useEmailSources.ts` | CREATE | 54 |
| 5 | `src/modules/integrations/email/emailSignIn.ts` | CREATE | 117 |
| 6 | `src/modules/integrations/email/emailSources.css` | CREATE | 33 |

---

### 1. CREATE `src/modules/integrations/email/emailSourcesFlag.ts`

New file. Write the content below exactly, every line, nothing changed. Expected length: **2 lines**.

~~~~ts
/** S-009C: email sources UI is on unless VITE_BOLD_IDP_EMAIL_SOURCES_ENABLED=false. */
export const EMAIL_SOURCES_ENABLED = (import.meta.env.VITE_BOLD_IDP_EMAIL_SOURCES_ENABLED as string | undefined) !== 'false';
~~~~

### 2. CREATE `src/modules/integrations/email/emailSourceRules.ts`

New file. Write the content below exactly, every line, nothing changed. Expected length: **150 lines**.

~~~~ts
// S-009C §3: the same after-import table as the server (EmailIntakeRules.AllowedActions). The server stays the authority.

export type EmailSourceType = 'Microsoft365' | 'Gmail';

export type AfterImportAction =
  | 'MarkReadAndMove' | 'MarkRead' | 'Move' | 'MoveToDeletedItems'
  | 'MarkReadAndArchive' | 'Archive' | 'MoveToTrash'
  | 'LeaveInMailbox';

export const SOURCE_TYPES: ReadonlyArray<{ value: EmailSourceType; label: string; description: string }> = [
  { value: 'Microsoft365', label: 'Microsoft 365 (Outlook)', description: 'A user or shared mailbox in Exchange Online, read through Microsoft Graph.' },
  { value: 'Gmail', label: 'Gmail / Google Workspace', description: 'A Gmail mailbox accessed through the Gmail API.' },
];

export const ACTION_LABELS: Record<AfterImportAction, string> = {
  MarkReadAndMove: 'Mark as read and move to a folder',
  MarkRead: 'Mark as read',
  Move: 'Move to a folder',
  MoveToDeletedItems: 'Move to Deleted Items',
  MarkReadAndArchive: 'Mark as read and archive',
  Archive: 'Archive',
  MoveToTrash: 'Move to Trash',
  LeaveInMailbox: 'Leave in mailbox (read-only access)',
};

const ACTIONS: Record<EmailSourceType, { unread: AfterImportAction[]; all: AfterImportAction[] }> = {
  Microsoft365: { unread: ['MarkReadAndMove', 'MarkRead', 'Move', 'MoveToDeletedItems'], all: ['Move', 'MoveToDeletedItems'] },
  Gmail: { unread: ['MarkReadAndArchive', 'MarkRead', 'Archive', 'MoveToTrash'], all: ['Archive', 'MoveToTrash'] },
};

export const RETRY_OPTIONS = [1, 3, 5] as const;
export const POLL_OPTIONS = [5, 15, 60] as const;

export const typeLabel = (type: string) => SOURCE_TYPES.find((t) => t.value === type)?.label ?? type;
export const actionLabel = (action: string) => ACTION_LABELS[action as AfterImportAction] ?? action;
export const pollLabel = (minutes: number) => (minutes === 60 ? '1 hour' : `${minutes} minutes`);

/**
 * Valid after-import actions for the type and unread setting, default first. Invalid options are never shown.
 * `readOnly`: the server grants Microsoft 365 read-only access (testing), so emails can only be left in the mailbox.
 */
export function allowedActions(type: EmailSourceType, onlyUnread: boolean, readOnly = false): AfterImportAction[] {
  if (readOnly && type === 'Microsoft365') return ['LeaveInMailbox'];
  return onlyUnread ? ACTIONS[type].unread : ACTIONS[type].all;
}

/** True when the action moves the email to the imported folder (Microsoft 365 only). */
export function requiresImportedFolder(action: string) {
  return action === 'MarkReadAndMove' || action === 'Move';
}

export const defaultFailedFolder = (type: EmailSourceType) => (type === 'Gmail' ? 'Bold IDP - Failed' : 'Failed');

export type EmailSourceDraft = {
  name: string;
  type: EmailSourceType;
  account: string;
  /** Live mode: connection returned by the sign-in popup. Empty with simulated sign-in. */
  connectionId: string;
  mailboxAddress: string;
  folder: string;
  allowedSenders: string;
  subjectContains: string;
  onlyUnread: boolean;
  ignoreInlineImages: boolean;
  afterImport: AfterImportAction;
  importedFolder: string;
  failedFolder: string;
  maxRetries: number;
  pollIntervalMinutes: number;
  enabled: boolean;
};

export function newDraft(type: EmailSourceType = 'Microsoft365'): EmailSourceDraft {
  return {
    name: '', type, account: '', connectionId: '', mailboxAddress: '', folder: 'Inbox', allowedSenders: '', subjectContains: '',
    onlyUnread: true, ignoreInlineImages: true, afterImport: allowedActions(type, true)[0],
    importedFolder: type === 'Microsoft365' ? 'Processed' : '', failedFolder: defaultFailedFolder(type),
    maxRetries: 3, pollIntervalMinutes: 5, enabled: true,
  };
}

/** Switching type resets what belongs to the old provider; name, filters and schedule are kept. */
export function changeType(draft: EmailSourceDraft, type: EmailSourceType): EmailSourceDraft {
  if (draft.type === type) return draft;
  return normalize({
    ...draft, type, account: '', connectionId: '', mailboxAddress: '', folder: 'Inbox',
    importedFolder: type === 'Microsoft365' ? 'Processed' : '', failedFolder: defaultFailedFolder(type),
    afterImport: allowedActions(type, draft.onlyUnread)[0],
  });
}

/** Keeps the after-import action valid after the unread setting or type changes. Read-only Microsoft 365 watches the signed-in mailbox. */
export function normalize(draft: EmailSourceDraft, readOnly = false): EmailSourceDraft {
  const valid = allowedActions(draft.type, draft.onlyUnread, readOnly);
  let next = valid.includes(draft.afterImport) ? draft : { ...draft, afterImport: valid[0] };
  if (readOnly && next.type === 'Microsoft365' && next.account && next.mailboxAddress !== next.account) next = { ...next, mailboxAddress: next.account };
  return next;
}

const EMAIL = /^[^@\s]+@[^@\s]+\.[^@\s]+$/;

/** Client-side checks that mirror the server (S-009C §2). Returns field -> message. */
export function validateDraft(draft: EmailSourceDraft, readOnly = false): Record<string, string> {
  const errors: Record<string, string> = {};
  const name = draft.name.trim();
  if (!name) errors.name = 'Enter a name.';
  else if (name.length > 100) errors.name = 'Use 100 characters or fewer.';
  if (!draft.account.trim()) errors.account = 'Sign in first.';
  if (draft.type === 'Microsoft365' && !EMAIL.test(draft.mailboxAddress.trim())) errors.mailboxAddress = 'Enter a valid mailbox address.';
  if (!allowedActions(draft.type, draft.onlyUnread, readOnly).includes(draft.afterImport)) errors.afterImport = 'Choose an available action.';
  if (draft.afterImport === 'LeaveInMailbox') return errors; // nothing is created or moved in the mailbox
  const needsImported = requiresImportedFolder(draft.afterImport);
  if (needsImported && !draft.importedFolder.trim()) errors.importedFolder = 'Enter the folder for imported emails.';
  const failed = draft.failedFolder.trim();
  if (!failed) errors.failedFolder = draft.type === 'Gmail' ? 'Enter the label for emails that fail.' : 'Enter the folder for emails that fail.';
  else if (failed.toLowerCase() === draft.folder.trim().toLowerCase()) errors.failedFolder = 'Use a different folder from the one being watched.';
  else if (needsImported && failed.toLowerCase() === draft.importedFolder.trim().toLowerCase()) errors.failedFolder = 'Use different folders for imported and failed emails.';
  return errors;
}

export function parseSenders(value: string): string[] {
  const seen = new Set<string>();
  return value.split(',').map((s) => s.trim()).filter((s) => s && !seen.has(s.toLowerCase()) && seen.add(s.toLowerCase()));
}

/** Body for POST/PUT /email-sources and POST /email-sources/test. */
export function toRequest(draft: EmailSourceDraft) {
  return {
    name: draft.name.trim(),
    type: draft.type,
    account: draft.account.trim(),
    connectionId: draft.connectionId || null,
    mailboxAddress: draft.type === 'Microsoft365' ? draft.mailboxAddress.trim() : null,
    folder: draft.folder.trim() || 'Inbox',
    allowedSenders: parseSenders(draft.allowedSenders),
    subjectContains: draft.subjectContains.trim() || null,
    onlyUnread: draft.onlyUnread,
    ignoreInlineImages: draft.ignoreInlineImages,
    afterImport: draft.afterImport,
    importedFolder: requiresImportedFolder(draft.afterImport) ? draft.importedFolder.trim() : null,
    failedFolder: draft.failedFolder.trim(),
    maxRetries: draft.maxRetries,
    pollIntervalMinutes: draft.pollIntervalMinutes,
    enabled: draft.enabled,
  };
}

/** Route segment of the sign-in provider on the server. */
export const providerRoute = (type: EmailSourceType) => (type === 'Gmail' ? 'google' : 'microsoft');
~~~~

### 3. CREATE `src/modules/integrations/email/emailSourcesApi.ts`

New file. Write the content below exactly, every line, nothing changed. Expected length: **125 lines**.

~~~~ts
// S-009C server API for email sources. Credentials are never returned by the server.
import { requestJson } from '@/services/apiClient';
import { API_ENDPOINTS } from '@/services/apiRoutes';
import { normalize, type AfterImportAction, type EmailSourceDraft, type EmailSourceType, toRequest } from './emailSourceRules';

export type EmailSourceStatus = 'Active' | 'Paused' | 'NeedsAttention';

export type EmailSourceDto = {
  id: string;
  name: string;
  type: EmailSourceType;
  account: string;
  mailboxAddress?: string | null;
  folder: string;
  allowedSenders: string[];
  subjectContains?: string | null;
  onlyUnread: boolean;
  ignoreInlineImages: boolean;
  afterImport: AfterImportAction;
  importedFolder?: string | null;
  failedFolder: string;
  maxRetries: number;
  pollIntervalMinutes: number;
  enabled: boolean;
  status: EmailSourceStatus;
  connectionError?: string | null;
  lastCheckedOn?: string | null;
  createdOn: string;
  updatedOn: string;
  connectionId?: string | null;
};

/** `readOnlyProviders`: providers the server signs in with read-only mail access (testing); their emails are left in the mailbox. */
export type EmailIntakeSettings = { connectorMode: 'Fake' | 'Live' | string; providers: Record<string, boolean>; readOnlyProviders?: string[] | null };

export type SignInStart = { authorizationUrl: string; state: string };

export type SignInResult = { status: 'Pending' | 'Completed' | 'Failed' | string; connectionId?: string | null; account?: string | null; error?: string | null };

export type EmailActivityDto = {
  id: string;
  sourceId: string;
  sourceName: string;
  receivedOn: string;
  from: string;
  subject: string;
  attachmentCount: number;
  result: 'Imported' | 'Skipped' | 'Failed' | string;
  detail: string;
  documentIds: string[];
  occurredOn: string;
};

export type EmailActivityPage = { items: EmailActivityDto[]; page: number; pageSize: number; total: number };

export type ConnectionTestResult = { succeeded: boolean; mode?: string; checks: Array<{ name: string; passed: boolean; detail?: string | null }> };

/** The server may wrap bodies as { data }; accept both. */
function unwrap<T>(response: unknown): T {
  const wrapped = response as { data?: unknown } | null;
  return (wrapped && typeof wrapped === 'object' && !Array.isArray(wrapped) && 'data' in wrapped && wrapped.data !== undefined ? wrapped.data : response) as T;
}

const post = <T>(path: string, body?: unknown) => requestJson<unknown>(path, { method: 'POST', body: body === undefined ? undefined : JSON.stringify(body) }).then((r) => unwrap<T>(r));

export const fetchEmailSources = async () => unwrap<EmailSourceDto[]>(await requestJson<unknown>(API_ENDPOINTS.emailSources.list)) ?? [];

export async function fetchEmailActivity(pageSize = 50): Promise<EmailActivityPage> {
  const query = new URLSearchParams({ page: '1', pageSize: String(pageSize) });
  return unwrap<EmailActivityPage>(await requestJson<unknown>(`${API_ENDPOINTS.emailSources.activity}?${query.toString()}`));
}

export async function fetchFolders(type: EmailSourceType, account: string, connectionId?: string, mailbox?: string): Promise<string[]> {
  const query = new URLSearchParams({ type });
  if (account) query.set('account', account);
  if (connectionId) query.set('connectionId', connectionId);
  if (mailbox) query.set('mailbox', mailbox);
  return unwrap<string[]>(await requestJson<unknown>(`${API_ENDPOINTS.emailSources.folders}?${query.toString()}`)) ?? [];
}

export const createEmailSource = (draft: EmailSourceDraft) => post<EmailSourceDto>(API_ENDPOINTS.emailSources.list, toRequest(draft));

export const updateEmailSource = (id: string, draft: EmailSourceDraft) =>
  requestJson<unknown>(API_ENDPOINTS.emailSources.detail(id), { method: 'PUT', body: JSON.stringify(toRequest(draft)) }).then((r) => unwrap<EmailSourceDto>(r));

export const deleteEmailSource = (id: string) => requestJson<void>(API_ENDPOINTS.emailSources.detail(id), { method: 'DELETE' });

export const pauseEmailSource = (id: string) => post<EmailSourceDto>(API_ENDPOINTS.emailSources.pause(id));

export const resumeEmailSource = (id: string) => post<EmailSourceDto>(API_ENDPOINTS.emailSources.resume(id));

export const reconnectEmailSource = (id: string, signIn: { account?: string; connectionId?: string }) =>
  post<EmailSourceDto>(API_ENDPOINTS.emailSources.reconnect(id), { account: signIn.account ?? null, connectionId: signIn.connectionId ?? null });

export const fetchEmailIntakeSettings = async () => unwrap<EmailIntakeSettings>(await requestJson<unknown>(API_ENDPOINTS.emailSources.settings));

export const startSignIn = (provider: string, clientOrigin: string) => post<SignInStart>(API_ENDPOINTS.emailSources.signInStart(provider), { clientOrigin });

export async function fetchSignInResult(state: string): Promise<SignInResult> {
  return unwrap<SignInResult>(await requestJson<unknown>(`${API_ENDPOINTS.emailSources.signInResult}?${new URLSearchParams({ state }).toString()}`));
}

export const testEmailSource = (draft: EmailSourceDraft) => post<ConnectionTestResult>(API_ENDPOINTS.emailSources.test, toRequest(draft));

/** Edit form state from a saved source. */
export function draftFromSource(source: EmailSourceDto): EmailSourceDraft {
  return normalize({
    name: source.name,
    type: source.type,
    account: source.account,
    connectionId: source.connectionId ?? '',
    mailboxAddress: source.mailboxAddress ?? '',
    folder: source.folder,
    allowedSenders: (source.allowedSenders ?? []).join(', '),
    subjectContains: source.subjectContains ?? '',
    onlyUnread: source.onlyUnread,
    ignoreInlineImages: source.ignoreInlineImages,
    afterImport: source.afterImport,
    importedFolder: source.importedFolder ?? (source.type === 'Microsoft365' ? 'Processed' : ''),
    failedFolder: source.failedFolder,
    maxRetries: source.maxRetries,
    pollIntervalMinutes: source.pollIntervalMinutes,
    enabled: source.enabled,
  });
}
~~~~

### 4. CREATE `src/modules/integrations/email/useEmailSources.ts`

New file. Write the content below exactly, every line, nothing changed. Expected length: **54 lines**.

~~~~ts
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  createEmailSource, deleteEmailSource, fetchEmailActivity, fetchEmailIntakeSettings, fetchEmailSources, fetchFolders, pauseEmailSource,
  reconnectEmailSource, resumeEmailSource, updateEmailSource,
} from './emailSourcesApi';
import type { EmailSourceDraft, EmailSourceType } from './emailSourceRules';

const POLL_MS = 30_000;

export const emailSourceKeys = {
  all: ['email-sources'] as const,
  list: ['email-sources', 'list'] as const,
  activity: ['email-sources', 'activity'] as const,
  folders: (type: string, account: string, connectionId: string, mailbox: string) => ['email-sources', 'folders', type, account, connectionId, mailbox] as const,
  settings: ['email-sources', 'settings'] as const,
};

export function useEmailSources() {
  return useQuery({ queryKey: emailSourceKeys.list, queryFn: fetchEmailSources, refetchInterval: POLL_MS });
}

export function useEmailActivity() {
  return useQuery({ queryKey: emailSourceKeys.activity, queryFn: () => fetchEmailActivity(), refetchInterval: POLL_MS });
}

export function useFolders(type: EmailSourceType, account: string, connectionId: string, mailbox: string) {
  return useQuery({
    queryKey: emailSourceKeys.folders(type, account, connectionId, mailbox),
    queryFn: () => fetchFolders(type, account, connectionId, mailbox),
    enabled: Boolean(account || connectionId),
    retry: false,
  });
}

/** Fake (simulated) or Live sign-in, and which providers are configured. Rarely changes. */
export function useEmailIntakeSettings() {
  return useQuery({ queryKey: emailSourceKeys.settings, queryFn: fetchEmailIntakeSettings, staleTime: 60_000, retry: 2 });
}

/** Every write refreshes sources and activity. */
function useWrite<TVariables, TResult>(fn: (variables: TVariables) => Promise<TResult>) {
  const queryClient = useQueryClient();
  return useMutation({ mutationFn: fn, onSettled: () => { void queryClient.invalidateQueries({ queryKey: emailSourceKeys.all }); } });
}

export const useSaveEmailSource = () =>
  useWrite(({ id, draft }: { id?: string; draft: EmailSourceDraft }) => (id ? updateEmailSource(id, draft) : createEmailSource(draft)));

export const useDeleteEmailSource = () => useWrite((id: string) => deleteEmailSource(id));

export const useToggleEmailSource = () => useWrite(({ id, enabled }: { id: string; enabled: boolean }) => (enabled ? resumeEmailSource(id) : pauseEmailSource(id)));

export const useReconnectEmailSource = () =>
  useWrite(({ id, account, connectionId }: { id: string; account?: string; connectionId?: string }) => reconnectEmailSource(id, { account, connectionId }));
~~~~

### 5. CREATE `src/modules/integrations/email/emailSignIn.ts`

New file. Write the content below exactly, every line, nothing changed. Expected length: **117 lines**.

~~~~ts
// S-009C v1.1 §3: Microsoft / Google sign-in in a popup. The server runs the OAuth code flow; the client only opens the window
// and waits. It listens for the callback page's postMessage and also polls the server, because Microsoft and Google sign-in
// pages can cut the popup's link to this window (Cross-Origin-Opener-Policy), which silences postMessage.
import { API_BASE_URL } from '@/services/apiRoutes';
import { ApiError } from '@/services/apiClient';
import { fetchSignInResult, startSignIn } from './emailSourcesApi';
import { providerRoute, type EmailSourceType } from './emailSourceRules';

export type SignedIn = { connectionId: string; account: string };

export class SignInError extends Error {
  readonly cancelled: boolean;

  constructor(message: string, cancelled = false) {
    super(message);
    this.name = 'SignInError';
    this.cancelled = cancelled;
  }
}

export const POPUP_BLOCKED_MESSAGE = 'Your browser blocked the sign-in window. Allow pop-ups for this site and try again.';
const MESSAGE_TYPE = 'bold-idp-email-sign-in';

type Options = {
  signal?: AbortSignal;
  openWindow?: (url: string, target: string, features: string) => Window | null;
  pollMs?: number;
  timeoutMs?: number;
  clientOrigin?: string;
};

/** Origin of the API server, which serves the callback page. */
export function serverOrigin() {
  try {
    return new URL(API_BASE_URL || window.location.origin).origin;
  } catch {
    return window.location.origin;
  }
}

function popupFeatures() {
  const width = 520;
  const height = 680;
  const left = Math.max(0, Math.round((window.screenX ?? 0) + ((window.outerWidth ?? width) - width) / 2));
  const top = Math.max(0, Math.round((window.screenY ?? 0) + ((window.outerHeight ?? height) - height) / 2));
  return `popup=yes,width=${width},height=${height},left=${left},top=${top}`;
}

/**
 * Opens the provider sign-in and resolves with the new connection. Must be called from a click handler:
 * the window is opened before any await so the browser does not block it.
 */
export async function signInWithPopup(type: EmailSourceType, options: Options = {}): Promise<SignedIn> {
  const open = options.openWindow ?? ((url, target, features) => window.open(url, target, features));
  const popup = open('about:blank', 'bold-idp-email-sign-in', popupFeatures());
  if (!popup) throw new SignInError(POPUP_BLOCKED_MESSAGE);

  let state: string;
  try {
    const started = await startSignIn(providerRoute(type), options.clientOrigin ?? window.location.origin);
    state = started.state;
    popup.location.href = started.authorizationUrl;
  } catch (error) {
    popup.close();
    throw new SignInError(error instanceof Error ? error.message : 'Sign-in could not start.');
  }

  const pollMs = options.pollMs ?? 1000;
  const timeoutMs = options.timeoutMs ?? 5 * 60_000;
  const origin = serverOrigin();

  return new Promise<SignedIn>((resolve, reject) => {
    let settled = false;
    let checking = false;
    const started = Date.now();

    const finish = (outcome: { ok: SignedIn } | { error: SignInError }) => {
      if (settled) return;
      settled = true;
      window.clearInterval(timer);
      window.removeEventListener('message', onMessage);
      options.signal?.removeEventListener('abort', onAbort);
      try { if (!popup.closed) popup.close(); } catch { /* cross-origin window */ }
      if ('ok' in outcome) resolve(outcome.ok); else reject(outcome.error);
    };

    const check = async () => {
      if (settled || checking) return;
      checking = true;
      try {
        const result = await fetchSignInResult(state);
        if (result.status === 'Completed' && result.connectionId && result.account) finish({ ok: { connectionId: result.connectionId, account: result.account } });
        else if (result.status === 'Failed') finish({ error: new SignInError(result.error || 'Sign-in failed.') });
      } catch (error) {
        if (error instanceof ApiError && error.status === 404) finish({ error: new SignInError('The sign-in did not finish on the server. Try again; if it happens again, check the server log for an EmailIntake error.') });
        // Other errors (network blips) are retried on the next tick.
      } finally {
        checking = false;
      }
      if (!settled && Date.now() - started > timeoutMs) finish({ error: new SignInError('Sign-in took too long. Try again.') });
    };

    // Fast path: the callback page posts its result. The server is still asked, so a forged message cannot finish sign-in.
    const onMessage = (event: MessageEvent) => {
      const data = event.data as { type?: string; state?: string } | null;
      if (event.origin !== origin || !data || data.type !== MESSAGE_TYPE || data.state !== state) return;
      void check();
    };

    const onAbort = () => finish({ error: new SignInError('Sign-in was cancelled.', true) });

    window.addEventListener('message', onMessage);
    options.signal?.addEventListener('abort', onAbort);
    const timer = window.setInterval(() => { void check(); }, pollMs);
    if (options.signal?.aborted) onAbort();
  });
}
~~~~

### 6. CREATE `src/modules/integrations/email/emailSources.css`

New file. Write the content below exactly, every line, nothing changed. Expected length: **33 lines**.

~~~~css
/* S-009C email sources. Reuses .review-dialog, .pill, .tw and .schema-editor__banner from global.css. */
.email-sources__banner { margin: 0 0 14px; }
.email-sources__summary { margin: 0 0 8px; }
.email-sources__note { margin-top: 8px; }
.email-sources__heading { margin: 22px 0 10px; font-size: 1.05rem; }
.email-sources__actions { white-space: nowrap; }
.email-sources__actions button + button { margin-left: 6px; }
.email-sources__detail { white-space: normal; min-width: 240px; }

.email-source-dialog { width: 720px; }
.email-source-form > label,
.email-source-form__section > label,
.email-source-form__signin > label { display: block; margin: 12px 0 4px; font-weight: 600; font-size: .85rem; }
.email-source-form__input { width: 100%; padding: 8px 10px; border: 1px solid var(--border, #d0d5dd); border-radius: 8px; font: inherit; background: #fff; }
.email-source-form__input[aria-invalid="true"] { border-color: var(--danger, #b42318); }
.email-source-form__section { margin-top: 16px; padding: 12px 14px; border: 1px solid var(--border, #d8e1f0); border-radius: 10px; }
.email-source-form__section h3 { margin: 0 0 4px; font-size: .95rem; }
.email-source-form__section .muted { margin: 4px 0 0; font-size: .8rem; }
.email-source-form__types { display: grid; grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); gap: 8px; border: 0; padding: 0; margin: 0 0 4px; }
.email-source-form__types legend { font-weight: 600; font-size: .85rem; margin-bottom: 6px; }
.email-source-form__type { display: flex; gap: 8px; align-items: flex-start; padding: 10px 12px; border: 1px solid var(--border, #d8e1f0); border-radius: 10px; cursor: pointer; }
.email-source-form__type--active { border-color: var(--primary, #0565ff); background: #e7f0ff; }
.email-source-form__type small { display: block; color: var(--text-muted, #64748b); font-size: .78rem; }
.email-source-form__row { display: flex; gap: 8px; align-items: center; }
.email-source-form__row .email-source-form__input { flex: 1; }
.email-source-form__account { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
.email-source-form__account .secondary-button { margin-left: auto; }
.email-source-form__check { display: flex; gap: 8px; align-items: center; margin-top: 10px; font-weight: 400; }
.email-source-form__checks { margin: 6px 0 0; padding-left: 4px; list-style: none; }
.email-source__proposed { margin-left: 6px; font-size: .7rem; vertical-align: middle; }
@media (max-width: 760px) { .email-source-dialog { width: 100%; } .email-source-form__row { flex-wrap: wrap; } }
.email-source-form__label { margin: 12px 0 4px; font-weight: 600; font-size: .85rem; }
.email-source-form__signin .schema-editor__banner { margin: 8px 0 0; font-size: .82rem; }
~~~~

---

When every file above is done, continue with Part 3.
