# S-009-IMPL Client (bold-idp) — Part 3 of 6: Email sources: page and add/edit dialog

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

The Email sources page and the dialog (Live popup sign-in, simulated sign-in, read-only Microsoft 365 mode).

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `src/modules/integrations/email/EmailSourceDialog.tsx` | CREATE | 325 |
| 2 | `src/modules/integrations/email/EmailSourcesPage.tsx` | CREATE | 173 |

---

### 1. CREATE `src/modules/integrations/email/EmailSourceDialog.tsx`

New file. Write the content below exactly, every line, nothing changed. Expected length: **325 lines**.

~~~~tsx
import { useEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { ApiError } from '@/services/apiClient';
import {
  ACTION_LABELS, POLL_OPTIONS, RETRY_OPTIONS, SOURCE_TYPES, allowedActions, changeType, newDraft, normalize, pollLabel,
  requiresImportedFolder, validateDraft, type EmailSourceDraft, type EmailSourceType,
} from './emailSourceRules';
import { draftFromSource, testEmailSource, type ConnectionTestResult, type EmailSourceDto } from './emailSourcesApi';
import { useEmailIntakeSettings, useFolders, useSaveEmailSource } from './useEmailSources';
import { SignInError, signInWithPopup } from './emailSignIn';

const EMAIL_PATTERN = /^[^@\s]+@[^@\s]+\.[^@\s]+$/;

const FOCUSABLE = 'a[href],button:not([disabled]),input:not([disabled]),select:not([disabled]),textarea:not([disabled]),[tabindex]:not([tabindex="-1"])';

function Proposed() {
  return <span className="pill p-warn email-source__proposed">Proposed</span>;
}

function FieldError({ id, message }: { id: string; message?: string }) {
  return message ? <p id={id} className="review-dialog__error" role="alert">{message}</p> : null;
}

/** Add or edit an email source (S-009C client §2). `source` null means add. */
export function EmailSourceDialog({ open, source, onClose }: { open: boolean; source: EmailSourceDto | null; onClose: () => void }) {
  const [draft, setDraft] = useState<EmailSourceDraft>(() => (source ? draftFromSource(source) : newDraft()));
  const [signInAccount, setSignInAccount] = useState('');
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [serverError, setServerError] = useState<string | null>(null);
  const [test, setTest] = useState<ConnectionTestResult | null>(null);
  const [testing, setTesting] = useState(false);
  const [signingIn, setSigningIn] = useState<AbortController | null>(null);
  const panel = useRef<HTMLDivElement | null>(null);
  const closeRef = useRef(onClose);
  closeRef.current = onClose;
  const save = useSaveEmailSource();
  const settings = useEmailIntakeSettings();
  const live = settings.data?.connectorMode === 'Live';
  const providerReady = Boolean(settings.data?.providers?.[draft.type]);
  const readOnlyTypes = settings.data?.readOnlyProviders ?? [];
  const isReadOnly = (type: EmailSourceType) => readOnlyTypes.includes(type);
  const readOnly = isReadOnly(draft.type);
  const folderMailbox = draft.type === 'Microsoft365' && EMAIL_PATTERN.test(draft.mailboxAddress.trim()) ? draft.mailboxAddress.trim() : '';
  const folders = useFolders(draft.type, draft.account, draft.connectionId, folderMailbox);

  useEffect(() => {
    if (!open) return;
    setDraft(source ? draftFromSource(source) : newDraft());
    setSignInAccount('');
    setErrors({});
    setServerError(null);
    setTest(null);
    save.reset();
  }, [open, source]); // eslint-disable-line react-hooks/exhaustive-deps

  // Read-only Microsoft 365 (server setting) allows only "Leave in mailbox"; apply it once the settings are known.
  useEffect(() => {
    if (open) setDraft((d) => normalize(d, readOnlyTypes.includes(d.type)));
  }, [open, source, readOnlyTypes.join(',')]); // eslint-disable-line react-hooks/exhaustive-deps

  // Closing the dialog stops waiting for a sign-in that is still open.
  useEffect(() => () => { signingIn?.abort(); }, [signingIn]);
  useEffect(() => { if (!open) signingIn?.abort(); }, [open]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    if (!open) return undefined;
    const previous = document.activeElement as HTMLElement | null;
    panel.current?.querySelector<HTMLElement>(FOCUSABLE)?.focus();
    return () => { previous?.focus?.(); };
  }, [open]);

  if (!open) return null;

  const editing = Boolean(source);
  const gmail = draft.type === 'Gmail';
  const actions = allowedActions(draft.type, draft.onlyUnread, readOnly);
  const leave = draft.afterImport === 'LeaveInMailbox';
  const folderOptions = folders.data && folders.data.length ? folders.data : [draft.folder];
  const update = (patch: Partial<EmailSourceDraft>) => { setDraft((d) => { const next = { ...d, ...patch }; return normalize(next, isReadOnly(next.type)); }); setTest(null); };

  function onKeyDown(event: React.KeyboardEvent<HTMLDivElement>) {
    if (event.key === 'Escape') { event.stopPropagation(); closeRef.current(); return; }
    if (event.key !== 'Tab' || !panel.current) return;
    const items = Array.from(panel.current.querySelectorAll<HTMLElement>(FOCUSABLE));
    if (items.length === 0) return;
    const first = items[0];
    const last = items[items.length - 1];
    if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); }
    else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); }
  }

  function signIn() {
    const account = signInAccount.trim();
    if (!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(account)) { setErrors((e) => ({ ...e, account: 'Enter the account to sign in with.' })); return; }
    setErrors(({ account: _removed, ...rest }) => rest);
    update({ account, mailboxAddress: draft.type === 'Microsoft365' && !draft.mailboxAddress ? account : draft.mailboxAddress });
  }

  async function popupSignIn() {
    const controller = new AbortController();
    setSigningIn(controller);
    setErrors(({ account: _removed, ...rest }) => rest);
    try {
      const result = await signInWithPopup(draft.type, { signal: controller.signal });
      update({
        account: result.account,
        connectionId: result.connectionId,
        mailboxAddress: draft.type === 'Microsoft365' && !draft.mailboxAddress ? result.account : draft.mailboxAddress,
      });
    } catch (error) {
      if (!(error instanceof SignInError && error.cancelled)) {
        setErrors((e) => ({ ...e, account: error instanceof Error ? error.message : 'Sign-in failed.' }));
      }
    } finally {
      setSigningIn(null);
    }
  }

  async function runTest() {
    if (!draft.account) { setTest({ succeeded: false, checks: [{ name: 'Authentication', passed: false, detail: 'Sign in first.' }] }); return; }
    setTesting(true);
    try {
      setTest(await testEmailSource(draft));
    } catch (error) {
      setTest({ succeeded: false, checks: [{ name: 'Connection', passed: false, detail: error instanceof Error ? error.message : 'Test failed.' }] });
    } finally {
      setTesting(false);
    }
  }

  async function submit() {
    const found = validateDraft(draft, readOnly);
    setErrors(found);
    setServerError(null);
    if (Object.keys(found).length > 0) return;
    try {
      await save.mutateAsync({ id: source?.id, draft });
      closeRef.current();
    } catch (error) {
      if (error instanceof ApiError && error.fieldErrors.length) {
        setErrors(Object.fromEntries(error.fieldErrors.map((e) => [e.field, e.message])));
      }
      setServerError(error instanceof Error ? error.message : 'The source could not be saved.');
    }
  }

  const describedBy = (field: string) => (errors[field] ? `es-${field}-error` : undefined);

  return createPortal(
    <div className="review-dialog__overlay" onKeyDown={onKeyDown}>
      <div ref={panel} className="review-dialog email-source-dialog" role="dialog" aria-modal="true" aria-labelledby="es-title" tabIndex={-1}>
        <header className="review-dialog__header">
          <h2 id="es-title" className="review-dialog__title">{editing ? 'Edit email source' : 'Add email source'}</h2>
          <button type="button" className="review-dialog__close" aria-label="Close" onClick={onClose}>×</button>
        </header>

        <div className="review-dialog__body email-source-form">
          {editing ? (
            <p className="muted">{SOURCE_TYPES.find((t) => t.value === draft.type)?.label}. {SOURCE_TYPES.find((t) => t.value === draft.type)?.description}</p>
          ) : (
            <fieldset className="email-source-form__types">
              <legend>Source type</legend>
              {SOURCE_TYPES.map((t) => (
                <label key={t.value} className={`email-source-form__type${draft.type === t.value ? ' email-source-form__type--active' : ''}`}>
                  <input type="radio" name="es-type" value={t.value} checked={draft.type === t.value}
                    onChange={() => { setDraft((d) => normalize(changeType(d, t.value as EmailSourceType), isReadOnly(t.value as EmailSourceType))); setSignInAccount(''); setTest(null); }} />
                  <span><b>{t.label}</b><small>{t.description}</small></span>
                </label>
              ))}
            </fieldset>
          )}

          <label htmlFor="es-name">Name *</label>
          <input id="es-name" className="email-source-form__input" maxLength={100} value={draft.name} placeholder="For example, Accounts Payable Mailbox"
            aria-invalid={Boolean(errors.name)} aria-describedby={describedBy('name')} onChange={(e) => update({ name: e.target.value })} />
          <FieldError id="es-name-error" message={errors.name} />

          <section className="email-source-form__section" aria-labelledby="es-connection">
            <h3 id="es-connection">Connection</h3>
            {draft.account ? (
              <div className="email-source-form__account">
                <span className="pill p-ok">Connected</span> <b>{draft.account}</b>
                <button type="button" className="secondary-button" onClick={() => { update({ account: '', connectionId: '' }); setSignInAccount(''); }}>Switch account</button>
              </div>
            ) : !settings.data ? (
              <div className="email-source-form__signin" role="status">
                {settings.isError ? (
                  <p className="schema-editor__banner schema-editor__banner--error">
                    Could not load the sign-in options from the server. Check that the server is running, then{' '}
                    <button type="button" className="secondary-button" onClick={() => { void settings.refetch(); }}>Try again</button>
                  </p>
                ) : (
                  <p className="muted">Checking sign-in options…</p>
                )}
              </div>
            ) : live ? (
              <div className="email-source-form__signin">
                <p className="email-source-form__label">{gmail ? 'Google account' : 'Microsoft account'} *</p>
                <div className="email-source-form__row">
                  <button type="button" className="button primary" disabled={!providerReady || Boolean(signingIn)} aria-describedby={describedBy('account')}
                    onClick={() => { void popupSignIn(); }}>
                    {signingIn ? 'Waiting for sign-in…' : gmail ? 'Sign in with Google' : 'Sign in with Microsoft'}
                  </button>
                  {signingIn ? <button type="button" className="secondary-button" onClick={() => signingIn.abort()}>Cancel sign-in</button> : null}
                </div>
                {signingIn ? <p className="muted" role="status">Finish signing in in the window that opened.</p> : null}
                {!providerReady ? <p className="muted">{gmail ? 'Google' : 'Microsoft'} sign-in is not configured on the server yet.</p> : null}
                <FieldError id="es-account-error" message={errors.account} />
              </div>
            ) : (
              <div className="email-source-form__signin">
                <p className="schema-editor__banner schema-editor__banner--warning">Simulated sign-in: type any account. No real mailbox is contacted.</p>
                <label htmlFor="es-signin">{gmail ? 'Google account' : 'Microsoft account'} *</label>
                <div className="email-source-form__row">
                  <input id="es-signin" type="email" className="email-source-form__input" value={signInAccount} placeholder={gmail ? 'ap@example.com' : 'ap@contoso.com'}
                    aria-invalid={Boolean(errors.account)} aria-describedby={describedBy('account')} onChange={(e) => setSignInAccount(e.target.value)} />
                  <button type="button" className="button primary" onClick={signIn}>{gmail ? 'Sign in with Google' : 'Sign in with Microsoft'}</button>
                </div>
                <FieldError id="es-account-error" message={errors.account} />
              </div>
            )}
            <p className="muted">
              {gmail
                ? 'Grants permission to read and modify Gmail messages. Importing stops if access is revoked.'
                : 'Delegated access. Importing stops if this user leaves, changes their password or consent is revoked. Shared mailboxes need Full Access.'}
            </p>
            {readOnly ? (
              <p className="schema-editor__banner schema-editor__banner--warning" role="note">
                Read-only access (testing): Bold IDP only reads mail. Emails stay unchanged in the mailbox, only your own mailbox can be watched,
                and only emails received after saving are imported.
              </p>
            ) : null}

            {gmail ? null : (
              <>
                <label htmlFor="es-mailbox">Mailbox address *</label>
                <input id="es-mailbox" type="email" className="email-source-form__input" value={draft.mailboxAddress} placeholder="invoices@contoso.com"
                  readOnly={readOnly} aria-invalid={Boolean(errors.mailboxAddress)} aria-describedby={describedBy('mailboxAddress')} onChange={(e) => update({ mailboxAddress: e.target.value })} />
                <FieldError id="es-mailboxAddress-error" message={errors.mailboxAddress} />
              </>
            )}

            <label htmlFor="es-folder">{gmail ? 'Label to watch' : 'Folder to watch'}</label>
            <select id="es-folder" className="review-dialog__select" value={draft.folder} disabled={!draft.account} onChange={(e) => update({ folder: e.target.value })}>
              {folderOptions.map((f) => <option key={f} value={f}>{f}</option>)}
            </select>
            <p className="muted">{draft.account ? (folders.isError ? 'Folders could not be loaded.' : `Loaded from the ${gmail ? 'Gmail account' : 'mailbox'}.`) : 'Sign in to choose.'}</p>
          </section>

          <section className="email-source-form__section" aria-labelledby="es-import">
            <h3 id="es-import">What to import</h3>
            <p className="muted">Attachments: PDF, JPG and PNG. Other types are skipped and shown under Email activity.</p>
            <label htmlFor="es-from">Only accept mail from</label>
            <input id="es-from" className="email-source-form__input" value={draft.allowedSenders} placeholder="*@northwind.com, ap@partner.com" onChange={(e) => update({ allowedSenders: e.target.value })} />
            <p className="muted">Separate with commas. Not case-sensitive. Empty accepts every sender.</p>
            <label htmlFor="es-subject">Subject contains</label>
            <input id="es-subject" className="email-source-form__input" value={draft.subjectContains} placeholder="Invoice" onChange={(e) => update({ subjectContains: e.target.value })} />
            <label className="email-source-form__check"><input type="checkbox" checked={draft.onlyUnread} onChange={(e) => update({ onlyUnread: e.target.checked })} /> Only unread messages</label>
            <label className="email-source-form__check"><input type="checkbox" checked={draft.ignoreInlineImages} onChange={(e) => update({ ignoreInlineImages: e.target.checked })} /> Ignore signature logos and inline images <Proposed /></label>
          </section>

          <section className="email-source-form__section" aria-labelledby="es-after">
            <h3 id="es-after">After import</h3>
            <label htmlFor="es-action">Then</label>
            <select id="es-action" className="review-dialog__select" value={draft.afterImport} onChange={(e) => update({ afterImport: e.target.value as EmailSourceDraft['afterImport'] })}>
              {actions.map((a) => <option key={a} value={a}>{ACTION_LABELS[a]}</option>)}
            </select>
            <p className="muted">{leave ? 'Each email is imported once and left as it is.' : 'Applied after all attachments of an email are imported.'}</p>
            {requiresImportedFolder(draft.afterImport) ? (
              <>
                <label htmlFor="es-imported">Folder for imported emails *</label>
                <input id="es-imported" className="email-source-form__input" value={draft.importedFolder} aria-invalid={Boolean(errors.importedFolder)}
                  aria-describedby={describedBy('importedFolder')} onChange={(e) => update({ importedFolder: e.target.value })} />
                <FieldError id="es-importedFolder-error" message={errors.importedFolder} />
              </>
            ) : null}
            {leave ? null : (
              <>
                <label htmlFor="es-failed">{gmail ? 'Label' : 'Folder'} for emails that fail * <Proposed /></label>
                <input id="es-failed" className="email-source-form__input" value={draft.failedFolder} aria-invalid={Boolean(errors.failedFolder)}
                  aria-describedby={describedBy('failedFolder')} onChange={(e) => update({ failedFolder: e.target.value })} />
                <FieldError id="es-failedFolder-error" message={errors.failedFolder} />
                <p className="muted">Always required, so failed emails are not retried forever.</p>
              </>
            )}
            <label htmlFor="es-retry">Retry a failed email <Proposed /></label>
            <select id="es-retry" className="review-dialog__select" value={draft.maxRetries} onChange={(e) => update({ maxRetries: Number(e.target.value) })}>
              {RETRY_OPTIONS.map((n) => <option key={n} value={n}>{n} time{n > 1 ? 's' : ''}</option>)}
            </select>
          </section>

          <section className="email-source-form__section" aria-labelledby="es-schedule">
            <h3 id="es-schedule">Schedule</h3>
            <label htmlFor="es-poll">Check for new items every</label>
            <select id="es-poll" className="review-dialog__select" value={draft.pollIntervalMinutes} onChange={(e) => update({ pollIntervalMinutes: Number(e.target.value) })}>
              {POLL_OPTIONS.map((n) => <option key={n} value={n}>{pollLabel(n)}</option>)}
            </select>
            {editing ? null : (
              <label className="email-source-form__check"><input type="checkbox" checked={draft.enabled} onChange={(e) => update({ enabled: e.target.checked })} /> Start importing after saving</label>
            )}
          </section>

          <div aria-live="polite">
            {test ? (
              <div className={`schema-editor__banner ${test.succeeded ? 'schema-editor__banner--success' : 'schema-editor__banner--error'}`} role="status">
                <b>{test.succeeded ? (test.mode === 'Fake' ? 'Simulated connection works. No real mailbox was contacted.' : 'Connection works.') : 'Connection test found problems.'}</b>
                <ul className="email-source-form__checks">
                  {test.checks.map((c) => <li key={c.name}>{c.passed ? '✓' : '✗'} {c.name}{c.detail ? `: ${c.detail}` : ''}</li>)}
                </ul>
              </div>
            ) : null}
            {serverError ? <p className="schema-editor__banner schema-editor__banner--error" role="alert">{serverError}</p> : null}
          </div>
        </div>

        <div className="review-dialog__actions">
          <button type="button" className="secondary-button" onClick={onClose}>Cancel</button>
          <button type="button" className="secondary-button" onClick={() => { void runTest(); }} disabled={testing}>{testing ? 'Testing…' : 'Test connection'}</button>
          <button type="button" className="button primary" onClick={() => { void submit(); }} disabled={save.isPending}>{editing ? 'Save changes' : 'Save and start'}</button>
        </div>
      </div>
    </div>,
    document.body,
  );
}
~~~~

### 2. CREATE `src/modules/integrations/email/EmailSourcesPage.tsx`

New file. Write the content below exactly, every line, nothing changed. Expected length: **173 lines**.

~~~~tsx
import { useState } from 'react';
import { IntegrationsBreadcrumb } from '../IntegrationsBreadcrumb';
import { EmptyState, ErrorState, LoadingState } from '@/shared/components/StateViews';
import { EmailSourceDialog } from './EmailSourceDialog';
import { actionLabel, pollLabel, typeLabel } from './emailSourceRules';
import type { EmailSourceDto } from './emailSourcesApi';
import { useDeleteEmailSource, useEmailActivity, useEmailIntakeSettings, useEmailSources, useReconnectEmailSource, useToggleEmailSource } from './useEmailSources';
import { SignInError, signInWithPopup } from './emailSignIn';
import './emailSources.css';

const when = (value?: string | null) => (value ? new Date(value).toLocaleString() : '—');
const STATUS_PILL = { Active: ['p-ok', 'Active'], Paused: ['p-n', 'Paused'], NeedsAttention: ['p-bad', 'Needs attention'] } as const;
const RESULT_PILL: Record<string, string> = { Imported: 'p-ok', Failed: 'p-bad', Skipped: 'p-n' };

function StatusPill({ status }: { status: string }) {
  const [tone, label] = STATUS_PILL[status as keyof typeof STATUS_PILL] ?? ['p-n', status];
  return <span className={`pill ${tone}`}>{label}</span>;
}

/** Integrations > Email sources (S-009C client). */
export function EmailSourcesPage() {
  const sources = useEmailSources();
  const activity = useEmailActivity();
  const toggle = useToggleEmailSource();
  const reconnect = useReconnectEmailSource();
  const remove = useDeleteEmailSource();
  const settings = useEmailIntakeSettings();
  const live = settings.data?.connectorMode === 'Live';
  const [dialog, setDialog] = useState<{ open: boolean; source: EmailSourceDto | null }>({ open: false, source: null });
  const [confirmDelete, setConfirmDelete] = useState<EmailSourceDto | null>(null);
  const [message, setMessage] = useState<{ tone: 'success' | 'error'; text: string } | null>(null);

  const items = sources.data ?? [];
  const attention = items.filter((s) => s.status === 'NeedsAttention');
  const active = items.filter((s) => s.status === 'Active').length;

  async function run(action: () => Promise<unknown>, success: string) {
    setMessage(null);
    try {
      await action();
      setMessage({ tone: 'success', text: success });
    } catch (error) {
      if (error instanceof SignInError && error.cancelled) return;
      setMessage({ tone: 'error', text: error instanceof Error ? error.message : 'The request failed.' });
    }
  }

  /** Live: real popup sign-in, then reconnect with the new connection. Simulated: reconnect with the same account. */
  async function signInAgain(source: EmailSourceDto) {
    if (!live) return reconnect.mutateAsync({ id: source.id, account: source.account });
    const signedIn = await signInWithPopup(source.type);
    return reconnect.mutateAsync({ id: source.id, connectionId: signedIn.connectionId });
  }

  return (
    <>
      <div className="ph">
        <div>
          <IntegrationsBreadcrumb current="Email sources" />
          <h1>Email sources</h1>
          <p className="sub">PDF, JPG and PNG attachments from Microsoft 365 and Gmail mailboxes are imported and auto-classified.</p>
        </div>
        <button type="button" className="button primary" onClick={() => setDialog({ open: true, source: null })}>Add email source</button>
      </div>

      {settings.data && !live ? (
        <p className="schema-editor__banner schema-editor__banner--warning email-sources__banner" role="note">
          Simulated mode: sign-in and mailboxes are simulated on the server. No real Microsoft 365 or Gmail mailbox is read.
        </p>
      ) : null}

      {attention.length > 0 ? (
        <div className="schema-editor__banner schema-editor__banner--error email-sources__banner" role="status">
          <b>{attention.length} email source{attention.length > 1 ? 's' : ''} stopped importing.</b> Sign in again to resume. Mail stays in the mailbox until then.
        </div>
      ) : null}

      {message ? (
        <p className={`schema-editor__banner schema-editor__banner--${message.tone} email-sources__banner`} role={message.tone === 'error' ? 'alert' : 'status'}>{message.text}</p>
      ) : null}

      {sources.isError ? (
        <ErrorState title="Email sources unavailable" description={sources.error instanceof Error ? sources.error.message : 'Failed to load email sources.'} onRetry={() => { void sources.refetch(); }} />
      ) : sources.isPending ? (
        <LoadingState title="Loading email sources" />
      ) : items.length === 0 ? (
        <EmptyState title="No email sources yet" description="Add one to import attachments automatically." />
      ) : (
        <>
          <p className="muted email-sources__summary">{active} of {items.length} active</p>
          <div className="tw">
            <table aria-label="Email sources">
              <thead>
                <tr><th>Source</th><th>Connection</th><th>Watching</th><th>After import</th><th>Status</th><th>Last checked</th><th>Actions</th></tr>
              </thead>
              <tbody>
                {items.map((s) => (
                  <tr key={s.id}>
                    <td><b>{s.name}</b><br /><small className="muted">{s.mailboxAddress || s.account}</small></td>
                    <td>{typeLabel(s.type)}<br /><small className="muted">Signed in as {s.account}</small></td>
                    <td>{s.folder}<br /><small className="muted">Every {pollLabel(s.pollIntervalMinutes)}</small></td>
                    <td>{actionLabel(s.afterImport)}<br /><small className="muted">Failures: {s.failedFolder}</small></td>
                    <td><StatusPill status={s.status} />{s.status === 'NeedsAttention' && s.connectionError ? <><br /><small className="muted">{s.connectionError}</small></> : null}</td>
                    <td>{when(s.lastCheckedOn)}</td>
                    <td className="email-sources__actions">
                      {s.status === 'NeedsAttention' ? (
                        <button type="button" className="button primary" disabled={reconnect.isPending}
                          onClick={() => { void run(() => signInAgain(s), `${s.name} is signed in again.`); }}>Sign in again</button>
                      ) : null}
                      <button type="button" className="secondary-button" aria-label={`Edit ${s.name}`} onClick={() => setDialog({ open: true, source: s })}>Edit</button>
                      <button type="button" className="secondary-button" aria-label={`${s.enabled ? 'Pause' : 'Resume'} ${s.name}`} disabled={toggle.isPending}
                        onClick={() => { void run(() => toggle.mutateAsync({ id: s.id, enabled: !s.enabled }), s.enabled ? `${s.name} paused. New email stays in the mailbox.` : `${s.name} resumed.`); }}>
                        {s.enabled ? 'Pause' : 'Resume'}
                      </button>
                      <button type="button" className="secondary-button" aria-label={`Delete ${s.name}`} onClick={() => setConfirmDelete(s)}>Delete</button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <p className="muted email-sources__note">An email is moved or marked only after all its attachments are imported. Failed emails are retried, then moved to the failure folder.</p>
        </>
      )}

      <h2 className="email-sources__heading">Email activity</h2>
      {activity.isError ? (
        <p className="muted">Activity is unavailable right now.</p>
      ) : !activity.data ? (
        <p className="muted">Loading activity…</p>
      ) : activity.data.items.length === 0 ? (
        <p className="muted">No email has been checked yet.</p>
      ) : (
        <div className="tw">
          <table aria-label="Email activity">
            <thead><tr><th>Received</th><th>Source</th><th>From</th><th>Subject</th><th>Files</th><th>Result</th><th>Details</th></tr></thead>
            <tbody>
              {activity.data.items.map((a) => (
                <tr key={a.id}>
                  <td>{when(a.receivedOn)}</td>
                  <td>{a.sourceName}</td>
                  <td>{a.from}</td>
                  <td>{a.subject}</td>
                  <td>{a.attachmentCount}</td>
                  <td><span className={`pill ${RESULT_PILL[a.result] ?? 'p-n'}`}>{a.result}</span></td>
                  <td className="email-sources__detail">{a.detail}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <EmailSourceDialog open={dialog.open} source={dialog.source} onClose={() => setDialog({ open: false, source: null })} />

      {confirmDelete ? (
        <div className="review-dialog__overlay" onKeyDown={(e) => { if (e.key === 'Escape') setConfirmDelete(null); }}>
          <div className="review-dialog" role="alertdialog" aria-modal="true" aria-labelledby="es-delete-title">
            <header className="review-dialog__header"><h2 id="es-delete-title" className="review-dialog__title">Delete {confirmDelete.name}?</h2></header>
            <div className="review-dialog__body">
              <p>Bold IDP stops importing from this source and removes its saved sign-in. Documents already imported are kept. Email in the mailbox is not changed.</p>
            </div>
            <div className="review-dialog__actions">
              <button type="button" className="secondary-button" autoFocus onClick={() => setConfirmDelete(null)}>Cancel</button>
              <button type="button" className="button primary" disabled={remove.isPending}
                onClick={() => { const target = confirmDelete; setConfirmDelete(null); void run(() => remove.mutateAsync(target.id), `${target.name} deleted.`); }}>Delete</button>
            </div>
          </div>
        </div>
      ) : null}
    </>
  );
}
~~~~

---

When every file above is done, continue with Part 4.
