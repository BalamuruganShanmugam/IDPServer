# S-009-IMPL Client (bold-idp) — Part 5 of 6: Watched folders: rules, API client, hooks, page and dialog

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

The complete Watched folders module.

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `src/modules/integrations/folders/watchedFoldersFlag.ts` | CREATE | 2 |
| 2 | `src/modules/integrations/folders/watchedFolderRules.ts` | CREATE | 105 |
| 3 | `src/modules/integrations/folders/watchedFoldersApi.ts` | CREATE | 106 |
| 4 | `src/modules/integrations/folders/useWatchedFolders.ts` | CREATE | 53 |
| 5 | `src/modules/integrations/folders/watchedFolders.css` | CREATE | 11 |
| 6 | `src/modules/integrations/folders/WatchedFolderDialog.tsx` | CREATE | 256 |
| 7 | `src/modules/integrations/folders/WatchedFoldersPage.tsx` | CREATE | 164 |

---

### 1. CREATE `src/modules/integrations/folders/watchedFoldersFlag.ts`

New file. Write the content below exactly, every line, nothing changed. Expected length: **2 lines**.

~~~~ts
/** S-009D: watched folders UI is on unless VITE_BOLD_IDP_WATCHED_FOLDERS_ENABLED=false. */
export const WATCHED_FOLDERS_ENABLED = (import.meta.env.VITE_BOLD_IDP_WATCHED_FOLDERS_ENABLED as string | undefined) !== 'false';
~~~~

### 2. CREATE `src/modules/integrations/folders/watchedFolderRules.ts`

New file. Write the content below exactly, every line, nothing changed. Expected length: **105 lines**.

~~~~ts
// S-009D client rules for a watched folder. The server checks the same rules again and also the allowed roots.

export const FILE_TYPES = ['PDF', 'JPG', 'PNG'] as const;
export type FolderFileType = (typeof FILE_TYPES)[number];
export type FolderAfterImport = 'Move' | 'Delete';

export const SETTLE_OPTIONS = [10, 30, 60, 120] as const;
export const POLL_OPTIONS = [1, 5, 15, 60] as const;
export const RETRY_OPTIONS = [1, 3, 5] as const;

export type FolderSourceDraft = {
  name: string;
  path: string;
  includeSubfolders: boolean;
  fileTypes: FolderFileType[];
  namePattern: string;
  settleSeconds: number;
  afterImport: FolderAfterImport;
  processedFolder: string;
  failedFolder: string;
  maxRetries: number;
  pollIntervalMinutes: number;
  enabled: boolean;
};

export const newFolderDraft = (): FolderSourceDraft => ({
  name: '',
  path: '',
  includeSubfolders: false,
  fileTypes: [...FILE_TYPES],
  namePattern: '',
  settleSeconds: 30,
  afterImport: 'Move',
  processedFolder: 'Processed',
  failedFolder: 'Failed',
  maxRetries: 3,
  pollIntervalMinutes: 5,
  enabled: true,
});

export const pollLabel = (minutes: number) => (minutes === 60 ? '1 hour' : minutes === 1 ? '1 minute' : `${minutes} minutes`);
export const settleLabel = (seconds: number) => (seconds >= 60 ? `${seconds / 60} minute${seconds === 60 ? '' : 's'}` : `${seconds} seconds`);
export const afterImportLabel = (draft: Pick<FolderSourceDraft, 'afterImport' | 'processedFolder'> | { afterImport: string; processedFolder?: string | null }) =>
  draft.afterImport === 'Delete' ? 'Delete the file' : `Move to ${draft.processedFolder || 'Processed'}`;

const INVALID_NAME = /[\\/:*?"<>|]/;

/** One folder name, created inside the watched folder. */
export function isFolderName(value: string) {
  const v = value.trim();
  return v.length > 0 && v.length <= 100 && v !== '.' && v !== '..' && !INVALID_NAME.test(v);
}

/** Shape only; the server decides whether the folder is allowed and exists. */
export function pathError(path: string): string | undefined {
  const v = path.trim();
  if (!v) return 'Choose the folder to watch.';
  if (v.startsWith('\\\\') || v.startsWith('//')) return 'Network shares are not supported yet. Use a folder on the Bold IDP server.';
  if (!/^[a-zA-Z]:[\\/]/.test(v) && !v.startsWith('/')) return 'Enter a full folder path, for example D:\\BoldIdpIntake\\Invoices.';
  if (v.split(/[\\/]/).includes('..')) return 'The path cannot contain "..".';
  return undefined;
}

export function validateFolderDraft(draft: FolderSourceDraft): Record<string, string> {
  const errors: Record<string, string> = {};
  if (!draft.name.trim()) errors.name = 'Enter a name.';
  else if (draft.name.trim().length > 100) errors.name = 'Use 100 characters or fewer.';
  const p = pathError(draft.path);
  if (p) errors.path = p;
  if (draft.fileTypes.length === 0) errors.fileTypes = 'Choose at least one file type.';
  if (draft.namePattern.trim() && (/[\\/]/.test(draft.namePattern) || draft.namePattern.trim().length > 100)) {
    errors.namePattern = 'Use a file name pattern such as INV_*.pdf (no folders).';
  }
  const move = draft.afterImport === 'Move';
  if (move && !isFolderName(draft.processedFolder)) errors.processedFolder = 'Enter a folder name (no slashes).';
  if (!isFolderName(draft.failedFolder)) errors.failedFolder = 'Enter a folder name (no slashes).';
  else if (move && draft.failedFolder.trim().toLowerCase() === draft.processedFolder.trim().toLowerCase()) {
    errors.failedFolder = 'Use different folders for processed and failed files.';
  }
  return errors;
}

/** Body for POST/PUT /folder-sources. */
export function toFolderRequest(draft: FolderSourceDraft) {
  return {
    name: draft.name.trim(),
    path: draft.path.trim(),
    includeSubfolders: draft.includeSubfolders,
    fileTypes: FILE_TYPES.filter((t) => draft.fileTypes.includes(t)),
    namePattern: draft.namePattern.trim() || null,
    settleSeconds: draft.settleSeconds,
    afterImport: draft.afterImport,
    processedFolder: draft.afterImport === 'Move' ? draft.processedFolder.trim() : null,
    failedFolder: draft.failedFolder.trim(),
    maxRetries: draft.maxRetries,
    pollIntervalMinutes: draft.pollIntervalMinutes,
    enabled: draft.enabled,
  };
}

/** Last folder name of a path, used as a default source name. */
export function folderLeaf(path: string) {
  const parts = path.trim().split(/[\\/]/).filter(Boolean);
  return parts.length > 1 ? parts[parts.length - 1] : '';
}
~~~~

### 3. CREATE `src/modules/integrations/folders/watchedFoldersApi.ts`

New file. Write the content below exactly, every line, nothing changed. Expected length: **106 lines**.

~~~~ts
// S-009D server API for watched folders. Activity is shared with email sources (/source-activity).
import { requestJson } from '@/services/apiClient';
import { API_ENDPOINTS } from '@/services/apiRoutes';
import { FILE_TYPES, toFolderRequest, type FolderAfterImport, type FolderFileType, type FolderSourceDraft } from './watchedFolderRules';

export type FolderSourceStatus = 'Active' | 'Paused' | 'NeedsAttention';

export type FolderSourceDto = {
  id: string;
  name: string;
  path: string;
  includeSubfolders: boolean;
  fileTypes: string[];
  namePattern?: string | null;
  settleSeconds: number;
  afterImport: FolderAfterImport;
  processedFolder?: string | null;
  failedFolder: string;
  maxRetries: number;
  pollIntervalMinutes: number;
  enabled: boolean;
  status: FolderSourceStatus;
  connectionError?: string | null;
  lastCheckedOn?: string | null;
  importedToday: number;
  createdOn: string;
  updatedOn: string;
};

export type FolderIntakeSettings = { enabled: boolean; allowedRoots: string[]; fileTypes: string[]; maxFileSizeMb: number };

export type FolderTestResult = { succeeded: boolean; checks: Array<{ name: string; passed: boolean; detail?: string | null }> };

export type FolderBrowse = { path?: string | null; parent?: string | null; folders: string[] };

export type SourceActivityDto = {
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

export type SourceActivityPage = { items: SourceActivityDto[]; page: number; pageSize: number; total: number };

function unwrap<T>(response: unknown): T {
  const wrapped = response as { data?: unknown } | null;
  return (wrapped && typeof wrapped === 'object' && !Array.isArray(wrapped) && 'data' in wrapped && wrapped.data !== undefined ? wrapped.data : response) as T;
}

const post = <T>(path: string, body?: unknown) => requestJson<unknown>(path, { method: 'POST', body: body === undefined ? undefined : JSON.stringify(body) }).then((r) => unwrap<T>(r));

export const fetchFolderSources = async () => unwrap<FolderSourceDto[]>(await requestJson<unknown>(API_ENDPOINTS.folderSources.list)) ?? [];

export const fetchFolderIntakeSettings = async () => unwrap<FolderIntakeSettings>(await requestJson<unknown>(API_ENDPOINTS.folderSources.settings));

export async function fetchSourceActivity(sourceIds?: string[], pageSize = 50): Promise<SourceActivityPage> {
  const query = new URLSearchParams({ page: '1', pageSize: String(pageSize) });
  const page = unwrap<SourceActivityPage>(await requestJson<unknown>(`${API_ENDPOINTS.sourceActivity}?${query.toString()}`));
  if (!sourceIds) return page;
  const ids = new Set(sourceIds);
  return { ...page, items: (page?.items ?? []).filter((a) => ids.has(a.sourceId)) };
}

export async function browseFolders(path?: string): Promise<FolderBrowse> {
  const query = path ? `?${new URLSearchParams({ path }).toString()}` : '';
  return unwrap<FolderBrowse>(await requestJson<unknown>(`${API_ENDPOINTS.folderSources.browse}${query}`));
}

export const createFolderSource = (draft: FolderSourceDraft) => post<FolderSourceDto>(API_ENDPOINTS.folderSources.list, toFolderRequest(draft));

export const updateFolderSource = (id: string, draft: FolderSourceDraft) =>
  requestJson<unknown>(API_ENDPOINTS.folderSources.detail(id), { method: 'PUT', body: JSON.stringify(toFolderRequest(draft)) }).then((r) => unwrap<FolderSourceDto>(r));

export const deleteFolderSource = (id: string) => requestJson<void>(API_ENDPOINTS.folderSources.detail(id), { method: 'DELETE' });

export const pauseFolderSource = (id: string) => post<FolderSourceDto>(API_ENDPOINTS.folderSources.pause(id));

export const resumeFolderSource = (id: string) => post<FolderSourceDto>(API_ENDPOINTS.folderSources.resume(id));

export const checkFolderSourceAgain = (id: string) => post<FolderSourceDto>(API_ENDPOINTS.folderSources.checkAgain(id));

export const testFolderSource = (draft: FolderSourceDraft) => post<FolderTestResult>(API_ENDPOINTS.folderSources.test, toFolderRequest(draft));

export function draftFromFolderSource(source: FolderSourceDto): FolderSourceDraft {
  return {
    name: source.name,
    path: source.path,
    includeSubfolders: source.includeSubfolders,
    fileTypes: FILE_TYPES.filter((t) => (source.fileTypes ?? []).some((f) => f.toUpperCase() === t)) as FolderFileType[],
    namePattern: source.namePattern ?? '',
    settleSeconds: source.settleSeconds,
    afterImport: source.afterImport,
    processedFolder: source.processedFolder ?? 'Processed',
    failedFolder: source.failedFolder,
    maxRetries: source.maxRetries,
    pollIntervalMinutes: source.pollIntervalMinutes,
    enabled: source.enabled,
  };
}
~~~~

### 4. CREATE `src/modules/integrations/folders/useWatchedFolders.ts`

New file. Write the content below exactly, every line, nothing changed. Expected length: **53 lines**.

~~~~ts
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  browseFolders, checkFolderSourceAgain, createFolderSource, deleteFolderSource, fetchFolderIntakeSettings, fetchFolderSources, fetchSourceActivity,
  pauseFolderSource, resumeFolderSource, updateFolderSource,
} from './watchedFoldersApi';
import type { FolderSourceDraft } from './watchedFolderRules';

const POLL_MS = 30_000;

export const folderSourceKeys = {
  all: ['folder-sources'] as const,
  list: ['folder-sources', 'list'] as const,
  activity: (ids: string) => ['folder-sources', 'activity', ids] as const,
  settings: ['folder-sources', 'settings'] as const,
  browse: (path: string) => ['folder-sources', 'browse', path] as const,
};

export function useFolderSources() {
  return useQuery({ queryKey: folderSourceKeys.list, queryFn: fetchFolderSources, refetchInterval: POLL_MS });
}

/** Activity rows of the given folders only (the shared log also holds email rows). */
export function useFolderActivity(sourceIds: string[] | undefined) {
  const key = (sourceIds ?? []).join(',');
  return useQuery({
    queryKey: folderSourceKeys.activity(key),
    queryFn: () => fetchSourceActivity(sourceIds, 100),
    enabled: sourceIds !== undefined,
    refetchInterval: POLL_MS,
  });
}

export function useFolderIntakeSettings() {
  return useQuery({ queryKey: folderSourceKeys.settings, queryFn: fetchFolderIntakeSettings, staleTime: 60_000, retry: 2 });
}

export function useBrowseFolders(path: string, enabled: boolean) {
  return useQuery({ queryKey: folderSourceKeys.browse(path), queryFn: () => browseFolders(path || undefined), enabled, retry: false });
}

function useWrite<TVariables, TResult>(fn: (variables: TVariables) => Promise<TResult>) {
  const queryClient = useQueryClient();
  return useMutation({ mutationFn: fn, onSettled: () => { void queryClient.invalidateQueries({ queryKey: folderSourceKeys.all }); } });
}

export const useSaveFolderSource = () =>
  useWrite(({ id, draft }: { id?: string; draft: FolderSourceDraft }) => (id ? updateFolderSource(id, draft) : createFolderSource(draft)));

export const useDeleteFolderSource = () => useWrite((id: string) => deleteFolderSource(id));

export const useToggleFolderSource = () => useWrite(({ id, enabled }: { id: string; enabled: boolean }) => (enabled ? resumeFolderSource(id) : pauseFolderSource(id)));

export const useCheckFolderAgain = () => useWrite((id: string) => checkFolderSourceAgain(id));
~~~~

### 5. CREATE `src/modules/integrations/folders/watchedFolders.css`

New file. Write the content below exactly, every line, nothing changed. Expected length: **11 lines**.

~~~~css
/* S-009D watched folders. Reuses .review-dialog, .pill, .tw, .schema-editor__banner and the email source form classes. */
.watched-folders__path { font-family: ui-monospace, SFMono-Regular, Consolas, monospace; font-size: .82rem; word-break: break-all; }
.watched-folder-form__types { display: flex; gap: 16px; flex-wrap: wrap; border: 0; padding: 0; margin: 4px 0 0; }
.watched-folder-form__types legend { font-weight: 600; font-size: .85rem; margin-bottom: 6px; }
.watched-folder-form__types label { display: flex; gap: 6px; align-items: center; }
.watched-folder-browse { margin-top: 8px; border: 1px solid var(--border, #d8e1f0); border-radius: 10px; padding: 8px 10px; max-height: 220px; overflow: auto; background: #fbfcfe; }
.watched-folder-browse__bar { display: flex; gap: 8px; align-items: center; margin-bottom: 6px; flex-wrap: wrap; }
.watched-folder-browse__bar code { flex: 1; word-break: break-all; }
.watched-folder-browse ul { list-style: none; margin: 0; padding: 0; }
.watched-folder-browse li button { background: none; border: 0; padding: 4px 2px; cursor: pointer; color: var(--primary, #0565ff); font: inherit; text-align: left; }
.watched-folder-browse li button:hover { text-decoration: underline; }
~~~~

### 6. CREATE `src/modules/integrations/folders/WatchedFolderDialog.tsx`

New file. Write the content below exactly, every line, nothing changed. Expected length: **256 lines**.

~~~~tsx
import { useEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { ApiError } from '@/services/apiClient';
import {
  FILE_TYPES, POLL_OPTIONS, RETRY_OPTIONS, SETTLE_OPTIONS, folderLeaf, newFolderDraft, pollLabel, settleLabel, validateFolderDraft,
  type FolderAfterImport, type FolderFileType, type FolderSourceDraft,
} from './watchedFolderRules';
import { draftFromFolderSource, testFolderSource, type FolderSourceDto, type FolderTestResult } from './watchedFoldersApi';
import { useBrowseFolders, useFolderIntakeSettings, useSaveFolderSource } from './useWatchedFolders';

const FOCUSABLE = 'a[href],button:not([disabled]),input:not([disabled]),select:not([disabled]),textarea:not([disabled]),[tabindex]:not([tabindex="-1"])';

function FieldError({ id, message }: { id: string; message?: string }) {
  return message ? <p id={id} className="review-dialog__error" role="alert">{message}</p> : null;
}

/** Folder picker over the server's allowed roots. Lists folders only; never files. */
function FolderBrowser({ start, onPick }: { start: string; onPick: (path: string) => void }) {
  const [path, setPath] = useState(start);
  const browse = useBrowseFolders(path, true);
  return (
    <div className="watched-folder-browse" aria-label="Folders on the server">
      <div className="watched-folder-browse__bar">
        <code>{browse.data?.path ?? 'Allowed folders'}</code>
        {browse.data?.path ? (
          <button type="button" className="secondary-button" onClick={() => setPath(browse.data?.parent ?? '')}>Up</button>
        ) : null}
        {browse.data?.path ? (
          <button type="button" className="button primary" onClick={() => onPick(browse.data?.path ?? '')}>Use this folder</button>
        ) : null}
      </div>
      {browse.isError ? (
        <p className="review-dialog__error" role="alert">{browse.error instanceof Error ? browse.error.message : 'Folders could not be listed.'}</p>
      ) : browse.isPending ? (
        <p className="muted">Loading folders…</p>
      ) : browse.data.folders.length === 0 ? (
        <p className="muted">No subfolders.</p>
      ) : (
        <ul>
          {browse.data.folders.map((f) => (
            <li key={f}><button type="button" onClick={() => setPath(f)}>{folderLeaf(f) || f}</button></li>
          ))}
        </ul>
      )}
    </div>
  );
}

/** Add or edit a watched folder (S-009D client §2). `source` null means add. */
export function WatchedFolderDialog({ open, source, onClose }: { open: boolean; source: FolderSourceDto | null; onClose: () => void }) {
  const [draft, setDraft] = useState<FolderSourceDraft>(() => (source ? draftFromFolderSource(source) : newFolderDraft()));
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [serverError, setServerError] = useState<string | null>(null);
  const [test, setTest] = useState<FolderTestResult | null>(null);
  const [testing, setTesting] = useState(false);
  const [browsing, setBrowsing] = useState(false);
  const panel = useRef<HTMLDivElement | null>(null);
  const closeRef = useRef(onClose);
  closeRef.current = onClose;
  const save = useSaveFolderSource();
  const settings = useFolderIntakeSettings();

  useEffect(() => {
    if (!open) return;
    setDraft(source ? draftFromFolderSource(source) : newFolderDraft());
    setErrors({});
    setServerError(null);
    setTest(null);
    setBrowsing(false);
    save.reset();
  }, [open, source]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    if (!open) return undefined;
    const previous = document.activeElement as HTMLElement | null;
    panel.current?.querySelector<HTMLElement>(FOCUSABLE)?.focus();
    return () => { previous?.focus?.(); };
  }, [open]);

  if (!open) return null;

  const editing = Boolean(source);
  const roots = settings.data?.allowedRoots ?? [];
  const update = (patch: Partial<FolderSourceDraft>) => { setDraft((d) => ({ ...d, ...patch })); setTest(null); };
  const toggleType = (type: FolderFileType, checked: boolean) =>
    update({ fileTypes: checked ? FILE_TYPES.filter((t) => t === type || draft.fileTypes.includes(t)) : draft.fileTypes.filter((t) => t !== type) });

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

  async function runTest() {
    setTesting(true);
    try {
      setTest(await testFolderSource(draft));
    } catch (error) {
      setTest({ succeeded: false, checks: [{ name: 'Folder', passed: false, detail: error instanceof Error ? error.message : 'Test failed.' }] });
    } finally {
      setTesting(false);
    }
  }

  async function submit() {
    const found = validateFolderDraft(draft);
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
      setServerError(error instanceof Error ? error.message : 'The folder could not be saved.');
    }
  }

  const describedBy = (field: string) => (errors[field] ? `wf-${field}-error` : undefined);

  return createPortal(
    <div className="review-dialog__overlay" onKeyDown={onKeyDown}>
      <div ref={panel} className="review-dialog email-source-dialog" role="dialog" aria-modal="true" aria-labelledby="wf-title" tabIndex={-1}>
        <header className="review-dialog__header">
          <h2 id="wf-title" className="review-dialog__title">{editing ? 'Edit watched folder' : 'Add watched folder'}</h2>
          <button type="button" className="review-dialog__close" aria-label="Close" onClick={onClose}>×</button>
        </header>

        <div className="review-dialog__body email-source-form">
          {settings.isError ? (
            <p className="schema-editor__banner schema-editor__banner--error" role="alert">Watched folder settings could not be loaded. Close and try again.</p>
          ) : settings.data && !settings.data.enabled ? (
            <p className="schema-editor__banner schema-editor__banner--warning" role="note">
              Watched folders are not configured on the server. Ask your administrator to set <code>FolderIntake:AllowedRoots</code>.
            </p>
          ) : null}

          <label htmlFor="wf-name">Name *</label>
          <input id="wf-name" className="email-source-form__input" maxLength={100} value={draft.name} placeholder="For example, Scanner inbox"
            aria-invalid={Boolean(errors.name)} aria-describedby={describedBy('name')} onChange={(e) => update({ name: e.target.value })} />
          <FieldError id="wf-name-error" message={errors.name} />

          <section className="email-source-form__section" aria-labelledby="wf-folder">
            <h3 id="wf-folder">Folder</h3>
            <label htmlFor="wf-path">Folder on the Bold IDP server *</label>
            <div className="email-source-form__row">
              <input id="wf-path" className="email-source-form__input" value={draft.path} placeholder={roots[0] ? `${roots[0]}\\Invoices` : 'D:\\BoldIdpIntake\\Invoices'}
                aria-invalid={Boolean(errors.path)} aria-describedby={describedBy('path')} onChange={(e) => update({ path: e.target.value })} />
              <button type="button" className="secondary-button" disabled={!settings.data?.enabled} aria-expanded={browsing} onClick={() => setBrowsing((b) => !b)}>
                {browsing ? 'Close' : 'Browse…'}
              </button>
            </div>
            <FieldError id="wf-path-error" message={errors.path} />
            {browsing ? (
              <FolderBrowser start={draft.path.trim()} onPick={(path) => { update({ path, name: draft.name || folderLeaf(path) }); setBrowsing(false); }} />
            ) : null}
            <p className="muted">
              A local folder on the server{roots.length ? `, inside ${roots.join(' or ')}` : ''}. Network shares are not supported yet.
              The server account needs Modify rights on it.
            </p>
            <label className="email-source-form__check">
              <input type="checkbox" checked={draft.includeSubfolders} onChange={(e) => update({ includeSubfolders: e.target.checked })} /> Include subfolders
            </label>
          </section>

          <section className="email-source-form__section" aria-labelledby="wf-import">
            <h3 id="wf-import">What to import</h3>
            <fieldset className="watched-folder-form__types" aria-describedby={describedBy('fileTypes')}>
              <legend>File types *</legend>
              {FILE_TYPES.map((t) => (
                <label key={t}><input type="checkbox" checked={draft.fileTypes.includes(t)} onChange={(e) => toggleType(t, e.target.checked)} /> {t}</label>
              ))}
            </fieldset>
            <FieldError id="wf-fileTypes-error" message={errors.fileTypes} />
            <p className="muted">Other files are left in the folder and shown once under Activity. Up to {settings.data?.maxFileSizeMb ?? 100} MB per file.</p>
            <label htmlFor="wf-pattern">File name pattern</label>
            <input id="wf-pattern" className="email-source-form__input" value={draft.namePattern} placeholder="INV_*.pdf"
              aria-invalid={Boolean(errors.namePattern)} aria-describedby={describedBy('namePattern')} onChange={(e) => update({ namePattern: e.target.value })} />
            <FieldError id="wf-namePattern-error" message={errors.namePattern} />
            <p className="muted">* is any text, ? is one character. Not case-sensitive. Empty imports every selected type.</p>
            <label htmlFor="wf-settle">Wait until a file has not changed for</label>
            <select id="wf-settle" className="review-dialog__select" value={draft.settleSeconds} onChange={(e) => update({ settleSeconds: Number(e.target.value) })}>
              {SETTLE_OPTIONS.map((n) => <option key={n} value={n}>{settleLabel(n)}</option>)}
            </select>
            <p className="muted">So scanners and copies finish writing before the file is read.</p>
          </section>

          <section className="email-source-form__section" aria-labelledby="wf-after">
            <h3 id="wf-after">After import</h3>
            <label htmlFor="wf-action">Then</label>
            <select id="wf-action" className="review-dialog__select" value={draft.afterImport} onChange={(e) => update({ afterImport: e.target.value as FolderAfterImport })}>
              <option value="Move">Move the file to a subfolder</option>
              <option value="Delete">Delete the file</option>
            </select>
            {draft.afterImport === 'Move' ? (
              <>
                <label htmlFor="wf-processed">Subfolder for imported files *</label>
                <input id="wf-processed" className="email-source-form__input" value={draft.processedFolder} aria-invalid={Boolean(errors.processedFolder)}
                  aria-describedby={describedBy('processedFolder')} onChange={(e) => update({ processedFolder: e.target.value })} />
                <FieldError id="wf-processedFolder-error" message={errors.processedFolder} />
              </>
            ) : (
              <p className="schema-editor__banner schema-editor__banner--warning" role="note">The original file is deleted after it is imported. Keep a copy elsewhere if you need one.</p>
            )}
            <label htmlFor="wf-failed">Subfolder for files that fail *</label>
            <input id="wf-failed" className="email-source-form__input" value={draft.failedFolder} aria-invalid={Boolean(errors.failedFolder)}
              aria-describedby={describedBy('failedFolder')} onChange={(e) => update({ failedFolder: e.target.value })} />
            <FieldError id="wf-failedFolder-error" message={errors.failedFolder} />
            <p className="muted">Both subfolders are created inside the watched folder and are never scanned.</p>
            <label htmlFor="wf-retry">Retry a failed file</label>
            <select id="wf-retry" className="review-dialog__select" value={draft.maxRetries} onChange={(e) => update({ maxRetries: Number(e.target.value) })}>
              {RETRY_OPTIONS.map((n) => <option key={n} value={n}>{n} time{n > 1 ? 's' : ''}</option>)}
            </select>
          </section>

          <section className="email-source-form__section" aria-labelledby="wf-schedule">
            <h3 id="wf-schedule">Schedule</h3>
            <label htmlFor="wf-poll">Check the folder every</label>
            <select id="wf-poll" className="review-dialog__select" value={draft.pollIntervalMinutes} onChange={(e) => update({ pollIntervalMinutes: Number(e.target.value) })}>
              {POLL_OPTIONS.map((n) => <option key={n} value={n}>{pollLabel(n)}</option>)}
            </select>
            {editing ? null : (
              <label className="email-source-form__check"><input type="checkbox" checked={draft.enabled} onChange={(e) => update({ enabled: e.target.checked })} /> Start importing after saving</label>
            )}
          </section>

          <div aria-live="polite">
            {test ? (
              <div className={`schema-editor__banner ${test.succeeded ? 'schema-editor__banner--success' : 'schema-editor__banner--error'}`} role="status">
                <b>{test.succeeded ? 'Folder is ready.' : 'Folder test found problems.'}</b>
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
          <button type="button" className="secondary-button" onClick={() => { void runTest(); }} disabled={testing || !draft.path.trim()}>{testing ? 'Testing…' : 'Test folder'}</button>
          <button type="button" className="button primary" onClick={() => { void submit(); }} disabled={save.isPending}>{editing ? 'Save changes' : 'Save and start'}</button>
        </div>
      </div>
    </div>,
    document.body,
  );
}
~~~~

### 7. CREATE `src/modules/integrations/folders/WatchedFoldersPage.tsx`

New file. Write the content below exactly, every line, nothing changed. Expected length: **164 lines**.

~~~~tsx
import { useState } from 'react';
import { IntegrationsBreadcrumb } from '../IntegrationsBreadcrumb';
import { EmptyState, ErrorState, LoadingState } from '@/shared/components/StateViews';
import { WatchedFolderDialog } from './WatchedFolderDialog';
import { afterImportLabel, pollLabel } from './watchedFolderRules';
import type { FolderSourceDto } from './watchedFoldersApi';
import {
  useCheckFolderAgain, useDeleteFolderSource, useFolderActivity, useFolderIntakeSettings, useFolderSources, useToggleFolderSource,
} from './useWatchedFolders';
import '../email/emailSources.css';
import './watchedFolders.css';

const when = (value?: string | null) => (value ? new Date(value).toLocaleString() : '—');
const STATUS_PILL = { Active: ['p-ok', 'Active'], Paused: ['p-n', 'Paused'], NeedsAttention: ['p-bad', 'Needs attention'] } as const;
const RESULT_PILL: Record<string, string> = { Imported: 'p-ok', Failed: 'p-bad', Skipped: 'p-n' };

function StatusPill({ status }: { status: string }) {
  const [tone, label] = STATUS_PILL[status as keyof typeof STATUS_PILL] ?? ['p-n', status];
  return <span className={`pill ${tone}`}>{label}</span>;
}

/** Integrations > Watched folders (S-009D client). */
export function WatchedFoldersPage() {
  const sources = useFolderSources();
  const settings = useFolderIntakeSettings();
  const activity = useFolderActivity(sources.data?.map((s) => s.id));
  const toggle = useToggleFolderSource();
  const checkAgain = useCheckFolderAgain();
  const remove = useDeleteFolderSource();
  const [dialog, setDialog] = useState<{ open: boolean; source: FolderSourceDto | null }>({ open: false, source: null });
  const [confirmDelete, setConfirmDelete] = useState<FolderSourceDto | null>(null);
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
      setMessage({ tone: 'error', text: error instanceof Error ? error.message : 'The request failed.' });
    }
  }

  return (
    <>
      <div className="ph">
        <div>
          <IntegrationsBreadcrumb current="Watched folders" />
          <h1>Watched folders</h1>
          <p className="sub">PDF, JPG and PNG files dropped into a folder on the Bold IDP server are imported and auto-classified.</p>
        </div>
        <button type="button" className="button primary" onClick={() => setDialog({ open: true, source: null })}>Add watched folder</button>
      </div>

      {settings.data && !settings.data.enabled ? (
        <p className="schema-editor__banner schema-editor__banner--warning email-sources__banner" role="note">
          Watched folders are not configured on this server. An administrator must set <code>FolderIntake:AllowedRoots</code> to the folders Bold IDP may read, then restart the server.
        </p>
      ) : null}

      {attention.length > 0 ? (
        <div className="schema-editor__banner schema-editor__banner--error email-sources__banner" role="status">
          <b>{attention.length} watched folder{attention.length > 1 ? 's' : ''} stopped importing.</b> Fix the problem shown, then click Check again. Files stay in the folder until then.
        </div>
      ) : null}

      {message ? (
        <p className={`schema-editor__banner schema-editor__banner--${message.tone} email-sources__banner`} role={message.tone === 'error' ? 'alert' : 'status'}>{message.text}</p>
      ) : null}

      {sources.isError ? (
        <ErrorState title="Watched folders unavailable" description={sources.error instanceof Error ? sources.error.message : 'Failed to load watched folders.'} onRetry={() => { void sources.refetch(); }} />
      ) : sources.isPending ? (
        <LoadingState title="Loading watched folders" />
      ) : items.length === 0 ? (
        <EmptyState title="No watched folders yet" description="Add one to import files that scanners or other systems save to a folder." />
      ) : (
        <>
          <p className="muted email-sources__summary">{active} of {items.length} active</p>
          <div className="tw">
            <table aria-label="Watched folders">
              <thead>
                <tr><th>Folder</th><th>Files</th><th>After import</th><th>Status</th><th>Imported today</th><th>Last checked</th><th>Actions</th></tr>
              </thead>
              <tbody>
                {items.map((s) => (
                  <tr key={s.id}>
                    <td><b>{s.name}</b><br /><small className="watched-folders__path">{s.path}{s.includeSubfolders ? ' (and subfolders)' : ''}</small></td>
                    <td>{s.fileTypes.join(', ')}{s.namePattern ? <><br /><small className="muted">Named {s.namePattern}</small></> : null}<br /><small className="muted">Every {pollLabel(s.pollIntervalMinutes)}</small></td>
                    <td>{afterImportLabel(s)}<br /><small className="muted">Failures: {s.failedFolder}</small></td>
                    <td><StatusPill status={s.status} />{s.status === 'NeedsAttention' && s.connectionError ? <><br /><small className="muted">{s.connectionError}</small></> : null}</td>
                    <td>{s.importedToday}</td>
                    <td>{when(s.lastCheckedOn)}</td>
                    <td className="email-sources__actions">
                      {s.status === 'NeedsAttention' ? (
                        <button type="button" className="button primary" disabled={checkAgain.isPending}
                          onClick={() => { void run(() => checkAgain.mutateAsync(s.id), `${s.name} will be checked again within a minute.`); }}>Check again</button>
                      ) : null}
                      <button type="button" className="secondary-button" aria-label={`Edit ${s.name}`} onClick={() => setDialog({ open: true, source: s })}>Edit</button>
                      <button type="button" className="secondary-button" aria-label={`${s.enabled ? 'Pause' : 'Resume'} ${s.name}`} disabled={toggle.isPending}
                        onClick={() => { void run(() => toggle.mutateAsync({ id: s.id, enabled: !s.enabled }), s.enabled ? `${s.name} paused. New files stay in the folder.` : `${s.name} resumed.`); }}>
                        {s.enabled ? 'Pause' : 'Resume'}
                      </button>
                      <button type="button" className="secondary-button" aria-label={`Delete ${s.name}`} onClick={() => setConfirmDelete(s)}>Delete</button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <p className="muted email-sources__note">A file is moved or deleted only after it is imported. Files that keep failing are moved to the failure subfolder.</p>
        </>
      )}

      <h2 className="email-sources__heading">Folder activity</h2>
      {activity.isError ? (
        <p className="muted">Activity is unavailable right now.</p>
      ) : !activity.data ? (
        <p className="muted">{items.length === 0 && !sources.isPending ? 'No files have been checked yet.' : 'Loading activity…'}</p>
      ) : activity.data.items.length === 0 ? (
        <p className="muted">No files have been checked yet.</p>
      ) : (
        <div className="tw">
          <table aria-label="Folder activity">
            <thead><tr><th>When</th><th>Folder</th><th>File</th><th>Result</th><th>Details</th></tr></thead>
            <tbody>
              {activity.data.items.map((a) => (
                <tr key={a.id}>
                  <td>{when(a.occurredOn)}</td>
                  <td>{a.sourceName}</td>
                  <td>{a.from}</td>
                  <td><span className={`pill ${RESULT_PILL[a.result] ?? 'p-n'}`}>{a.result}</span></td>
                  <td className="email-sources__detail">{a.detail}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <WatchedFolderDialog open={dialog.open} source={dialog.source} onClose={() => setDialog({ open: false, source: null })} />

      {confirmDelete ? (
        <div className="review-dialog__overlay" onKeyDown={(e) => { if (e.key === 'Escape') setConfirmDelete(null); }}>
          <div className="review-dialog" role="alertdialog" aria-modal="true" aria-labelledby="wf-delete-title">
            <header className="review-dialog__header"><h2 id="wf-delete-title" className="review-dialog__title">Delete {confirmDelete.name}?</h2></header>
            <div className="review-dialog__body">
              <p>Bold IDP stops watching this folder. Files in the folder are not changed, and documents already imported are kept.</p>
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

When every file above is done, continue with Part 6.
