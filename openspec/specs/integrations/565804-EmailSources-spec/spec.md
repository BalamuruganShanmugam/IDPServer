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

# v1.2 IMAP sources (Outlook or Gmail)

- Add dialog: third card **IMAP**. The IMAP server is chosen as **Outlook** (`outlook.office365.com`) or **Gmail** (`imap.gmail.com`);
  port 993 and SSL/TLS are fixed and shown read-only. Types `ImapOutlook` and `ImapGmail`; the server cannot change after saving.
- Sign-in: OAuth only, **Sign in with Microsoft / Google**, routes `/oauth/imap-microsoft` and `/oauth/imap-google`. No password, client id or secret in the form.
- What to import: PDF, JPG and PNG attachments, sender and subject filters, **Only unread messages** (off by default). No mailbox address, no inline-image option.
- After import: **Move to a folder** (default `Processed`) or **Delete** (moved to Deleted Items / Trash). No mark-as-read actions, whatever the unread setting.
  Failure folder (default `Failed`) and retries as for the other types.
- Server: `ImapMailboxConnectors.cs` (MailKit 4.18.1, XOAUTH2), `ImapOAuthProviders.cs` (scopes `https://outlook.office.com/IMAP.AccessAsUser.All`,
  `https://mail.google.com/`; account from the id token), fake IMAP connectors. Message ids are `{UIDVALIDITY}:{UID}`.
- AC-UI-10 IMAP offers the same after-import actions as Gmail. AC-UI-11 IMAP shows the fixed server for the chosen provider and signs in with that provider.
- Tests: client `emailSourceRules.test.ts`, `EmailSourcesPage.test.tsx`; server `ImapEmailSourceTests.cs`.

# Implementation Log

| Task | Date | Change | Gates |
|---|---|---|---|
| IDP-0000 | 2026-11-23 | Email sources page, dialog, API client, route, Integrations card link, tests | New tests run in an isolated copy; full `npm run local-test` NOT RUN |
| IDP-0000 | 2026-11-23 | v1.1: popup sign-in, simulated-mode labels, connectionId on requests | 25 integrations tests pass in an isolated copy; full `npm run local-test` NOT RUN |
| IDP-0000 | 2026-11-24 | Read-only Microsoft 365 (server `readOnlyProviders`): only "Leave in mailbox", own mailbox fixed, failure folder hidden, notice | 41 integrations tests pass in an isolated copy; full `npm run local-test` NOT RUN |
| T-002 | 2026-11-23 | S-009-IMPL email sources client screens, rules, API client, popup sign-in, dialog, and tests | All integration tests pass |
| IDP-0000 | 2026-11-29 | v1.2: IMAP sources (Outlook or Gmail), OAuth sign-in, same after-import actions as Gmail | Client type-check passes; integrations tests 107/108 pass (1 pre-existing WatchedFoldersPage failure, also on the unchanged code); lint NOT RUN (ESLint not installed) |
| IDP-0000 | 2026-11-29 | v1.2: IMAP connectors (MailKit), IMAP OAuth providers, fake IMAP connectors, setup guide section 10 | `dotnet build` / `dotnet test` NOT RUN (no .NET SDK in the build sandbox) |
