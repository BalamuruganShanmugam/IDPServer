# S-009-IMPL Client (bold-idp): implementation spec

Version 1.0 · 2026-11-24 · Counterpart: `bold-idp-server/openspec/specs/integrations/S-009-IMPL/README.md`

This spec adds the screens for three document intake sources. Every file is given in full, so the work is copying, not designing. The server side must be done with its own S-009-IMPL spec; the screens call its API.

| Feature | Screens | Behaviour spec (created in Part 6) |
| --- | --- | --- |
| Gmail and Microsoft 365 email intake (with Microsoft read-only mode) | Integrations › Email sources: list, add/edit dialog with popup sign-in, test connection, activity | `openspec/specs/integrations/S-009C/spec.md` |
| Watched folder (local) | Integrations › Watched folders: list, add/edit dialog with Browse and Test folder, folder activity | `openspec/specs/integrations/S-009D/spec.md` |
| Shared | Integrations card buttons, breadcrumb on Integrations sub-pages, `.button.primary` style | — |

## 1. Starting point

Use the repository as it was **before** these features. Check all of these before you start. If any check fails, stop and report it; do not continue.

1. The folders `src/modules/integrations/email` and `src/modules/integrations/folders` do **not** exist.
2. `src/modules/integrations/deliveries/DeliveriesPage.tsx` and `src/modules/integrations/pages/IntegrationsPage.tsx` exist.
3. `src/styles/global.css` contains this line exactly once: `.integrations-card__footer { margin: auto 0 0; padding-top: 14px; }`
4. `src/services/apiClient.ts` exports `requestJson` and `ApiError`; `src/shared/components/StateViews.tsx` exports `EmptyState`, `ErrorState`, `LoadingState`.

No npm package change is needed.

## 2. Rules for the implementing agent

1. Follow this repository's `AGENTS.md` process (task id, branch `IDP-<ID>`, Context Gate) before touching `src/**`.
2. Do the parts in order, Part 1 to Part 6, and the files inside each part in order.
3. **CREATE**: make the file (and any missing folders) and write the content exactly as given: every line, same names, same order, same comments. Do not shorten, summarise, reformat, change imports, or write `...`.
4. **REPLACE**: the file exists; replace its whole content with the content given.
5. **EDIT**: find the quoted text (it appears exactly once), then replace it or insert next to it as the step says. Change nothing else in that file. If the text is not found exactly once, stop and report.
6. Do not change any file that is not listed. Do not "fix" or "improve" anything.
7. Each CREATE or REPLACE states the expected number of lines. After writing a file, check its line count matches. A shorter file means content was lost: write it again.
8. Do not run checks between parts. Part 1 imports modules that later parts create.

## 3. Parts

| Part | File | Content | Files |
| --- | --- | --- | --- |
| 1 | `part-01-wiring-and-shared.md` | 6 edits (API routes, route constants, routes, styles, Deliveries header, spec index) + breadcrumb + Integrations page and its test | 9 |
| 2 | `part-02-email-core.md` | Email flag, rules, API client, hooks, sign-in popup helper, styles | 6 |
| 3 | `part-03-email-ui.md` | Email source dialog and page | 2 |
| 4 | `part-04-email-tests.md` | Email tests | 3 |
| 5 | `part-05-watched-folders.md` | Watched folders module | 7 |
| 6 | `part-06-folder-tests-and-specs.md` | Folder tests, S-009C and S-009D specs | 4 |

Total: 23 new files, 2 replaced files and 6 edited files.

## 4. Verify

```powershell
npm run type-check
npx vitest run src/modules/integrations
npm run test:run
```

- `type-check` must report no errors.
- `vitest run src/modules/integrations` must pass every test file under that folder. The 6 new or replaced test files (in `email`, `folders` and `pages`) hold 41 tests; the existing Deliveries tests must also still pass.
- `npm run test:run` must keep all existing tests passing.
- `npm run lint`: at the time of writing the repository has no ESLint package installed and its config file is named `eslintrc.json` (no leading dot), so this command cannot run with or without this change. Record it as `NOT RUN`, never as `PASS`.
- If a check fails, compare the file named in the first error with its part, line by line. The usual cause is a file that was not copied completely. Do not redesign code.
- Following the repo rules, if a gate fails or cannot run, stop and ask the user.

## 5. Spec sync

Part 6 creates `openspec/specs/integrations/S-009C/spec.md` and `S-009D/spec.md`. Add one row at the end of each `# Implementation Log` table with your task id, today's date, `S-009-IMPL applied` and your gate results.

## 6. Configuration (not code)

- The client calls the server at `VITE_BOLD_IDP_API_BASE_URL` (default `https://localhost:56432`). The client's address must be in the server's `Cors:AllowedOrigins`.
- Feature flags (both on unless set to `false`): `VITE_BOLD_IDP_EMAIL_SOURCES_ENABLED`, `VITE_BOLD_IDP_WATCHED_FOLDERS_ENABLED`.
- The client holds no secrets. Whether sign-in is real, simulated or read-only comes from the server (`GET /api/v1/email-sources/settings`).

## 7. Manual check

1. `npm run dev`, open Integrations. The Sources card shows **Open Email sources** (blue) and **Open Watched folders** (outlined).
2. Email sources: **Add email source** opens the dialog. With the server in Fake mode, a yellow "Simulated" note shows and any address can be signed in.
3. Watched folders: with no `FolderIntake:AllowedRoots` on the server, the page shows "not configured" and Browse is disabled; with a root set, Browse lists it.
4. Sub-pages show the breadcrumb **Integrations › <page>** above the title.

## 8. Commit

`<ID>: S-009-IMPL email sources and watched folders screens`
