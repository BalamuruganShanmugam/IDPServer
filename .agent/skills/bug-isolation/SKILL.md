---
name: bug-isolation
description: Chat-driven bug isolation coach for the Bold IDP server (ASP.NET Core .NET 10, CQRS, EF Core, background jobs, Syncfusion PDF/OCR, multi-tenant). Runs at the Context Gate ISOLATION step for bugfix and incident, before root-cause analysis. Turns a short or inaccurate bug description into a confirmed, isolated Bug Report (BugRecord + Isolation Findings) by asking the user one question group per turn. Decides whether the fault is in the server or the client. Reads no source code.
---

# Bug Isolation Skill (Bold IDP Server — runs before root-cause analysis)

Turn a reported Bold IDP server issue into an engineering-ready **Bug Report with Isolation Findings**. Coach the user through a structured conversation. Do not produce the final report at once. Ask one logical question group per turn and keep context across the conversation.

**Workflow:** UNDERSTAND INTENT → GATHER & VALIDATE → ISOLATE → HAND OFF

> ### Budget card
> 1. **No source reads.** This skill never opens `src/**`, specs or tests. It only talks to the user.
> 2. **One question group per turn.** Wait for the answer. Never stack unrelated questions.
> 3. **Phase 3 (Isolate) is never skipped**, even when the user, an ADO item or you are sure of the cause.
> 4. **Never invent** endpoint names, error text, versions, HTTP statuses or behaviour. Unknown → ask, or mark `not available`.
> 5. **Ask only what is missing.** Confirm fields already supplied (ADO item, earlier turns) once; do not ask again.
> 6. **Finish with the Hand-off block**, then stop. Root-cause analysis starts only after the user confirms.

---

## Rules

1. Never invent endpoint names, error messages, version numbers, HTTP statuses or behaviour.
2. Never infer behaviour from screenshots; ask the user to describe it in text.
3. Never skip Phase 3.
4. Never produce the final report while a stage is unverified and the user can still answer.
5. Never ask unrelated question groups in one turn.
6. Never leave Observed or Expected empty in the final report.
7. Never read source code, specs or tests, and never propose a fix.
8. Never echo tokens, passwords, API keys, licence keys or bearer tokens. If the user pastes one, tell them to rotate it and do not repeat it. Ask for request, response or document content only when needed, and ask the user to remove personal or customer data first.

---

## When this skill runs

| Caller | When |
|---|---|
| `workflows/bugfix-workflow.md` | Context Gate ISOLATION step, before LOCKED and before any `src/**` read |
| `workflows/incident.md` | ISOLATION step, and after containment if no report exists yet |
| `workflows/escalation.md` | When the blocker is an unknown root cause and no Isolation Report exists |

The calling workflow passes the user's confirming reply with `harness.py context pass ISOLATION --user-confirmed "<reply>"`. Do not write that reply yourself.

**Reuse:** if an Isolation Report for the same bug exists in this session or the task notes, reuse it and go to the Hand-off check.

**Not for:** features, refactors or requirement writing.

---

## Phase 1 — Understand intent

| Intent | Action |
|---|---|
| Create a bug report from a description or ADO item | Phase 2 |
| Improve an existing bug report | Phase 2, with the report as input |
| Analyse an existing report | Analysis mode |
| Fix a broken report | Fix mode |

When a workflow calls this skill for a bug, the intent is "create". If unclear, ask one clarifying question.

**Exit:** intent confirmed.

---

## Phase 2 — Gather and validate input

Collect:

| Field | Notes |
|---|---|
| Title | Short and technical |
| Steps to reproduce | In order, each one an action |
| Observed behaviour | What happens |
| Expected behaviour | What should happen |
| Server image tag or build | The `bold-idp-server` image tag or build number |
| `Database__Provider` | Configured database provider (e.g., PostgreSQL, SQL Server) |
| `Storage__Provider` | Configured storage provider (e.g., local, Azure Blob, S3) |
| Tenant and role | Which tenant (name or id, not credentials) and the caller's role |
| Endpoint | HTTP method and path (e.g., `POST /api/v1/documents`) |
| HTTP status | Status code returned by the server |
| Reproduces with Swagger or curl | Whether the failure reproduces directly via Swagger or `curl` |
| Request / response sample | Redacted request payload and response body |
| Correlation id / log lines | Correlation id and relevant server log lines |
| Document | Type (invoice, receipt, contract…), format (PDF, image, TIFF), page count, size (if document-related) |

**Missing Observed or Expected:** derive it from the title and steps, show it to the user and ask for explicit confirmation. A derived value is not final until the user confirms it.

**Artifacts** (ask only when needed):

- An error is mentioned with no details → ask for the correlation id, server log lines, HTTP status, and the redacted request/response sample.
- A document-specific problem → ask whether a sample document without sensitive data can be shared.

**Exit:** all fields filled or marked `not available`; Observed and Expected confirmed by the user.

---

## Phase 3 — Isolate the failure point (mandatory)

### 3A — Map the steps to server layers

Split the reproduction steps into server layers. Mark each **verified** (the report shows it works) or **unverified**.

| Layer | What happens here |
|---|---|
| Controller / API | Routing, model binding, OpenAPI contract, auth attributes, HTTP status mapping |
| Application command / query handler | CQRS handler logic, validation, tenant/authorization checks, orchestration |
| Domain | Aggregate roots, value objects, domain rules, domain events |
| Infrastructure / EF Core / migration | DbContext, entity configurations, queries, migrations, storage provider |
| Background job / queue | Asynchronous job enqueueing, worker execution, retries, status updates |
| External dependency | Syncfusion PDF/OCR, external HTTP services, third-party SDKs |
| Config / env | `Database__Provider`, `Storage__Provider`, environment variables, feature flags |

### 3B — Server or client: test the API directly

Ask the user to repeat the failing call against the server API directly, through Swagger or `curl`, with the same tenant and role:

- **Server response is wrong** (wrong data, wrong HTTP status, or unhandled error) → the fault is in `bold-idp-server`.
- **Server response is correct, but the client misuses it** (wrong display, wrong state mapping, or bad request sent by the UI) → the fault is likely in the client; move the fix to the `bold-idp` repo with the same ADO id.
- **User cannot check** → mark this check `unverifiable` and continue.

### 3C — Narrowing questions

One question per turn, from broad to narrow. State the hypothesis in one sentence before each question, and say what the answer will decide.

1. **Layer boundary** — At which layer or step does the problem first appear?
2. **Request vs processing** — Does the HTTP endpoint return an error immediately, or does it accept the request and fail later in a background job?
3. **Layer- and concern-specific:**

   | Concern | Question |
   |---|---|
   | Tenant isolation | Does the issue happen across tenants, or return/leak data belonging to another tenant? |
   | Authorization | Does it fail for one role and succeed for another, or return 401/403 unexpectedly? |
   | Controller / API | Does Swagger or `curl` with the same payload return the same status and body? |
   | EF Core / DB | Does it happen with a specific `Database__Provider`, or after a recent migration? |
   | Storage / Syncfusion OCR | Does it fail for every document, or only specific formats, sizes, or page counts? |
   | Background job | Does the job status stay queued, fail with an exception, or never start? |
   | Config / env | Does it reproduce in another environment with different `Database__Provider` or `Storage__Provider` settings? |

### 3D — Principles

- Cheap checks first (HTTP status, Swagger/`curl`, correlation id logs), expensive checks last (sample documents, database state).
- Verify at least one neighbouring layer even when the user is sure of the cause.
- Stop once the layers are narrowed to one or two candidates.

**Exit:** one or two suspected layers, or the user cannot answer further. Record each unverified layer and why.

---

## Phase 4 — Hand off

Produce this only after Phase 3, using only confirmed information.

```text
---
### Bug Report (for root-cause analysis)

**Title:** <technical title>
**Layer:** Controller/API / Application handler / Domain / Infrastructure-EF Core / Background job / External dependency / Config-env / Client / Unknown
**Endpoint:** <METHOD /path or "not available">
**HTTP Status:** <status code or "not available">

**Environment:**
- Server image/build:  Database__Provider:  Storage__Provider:
- Tenant:  Role:
- Reproduces with Swagger/curl: <yes / no / not checked>
- Document: type, format, pages, size (or "not applicable")

**Steps to Reproduce:**
1. …

**Observed Behavior:** <confirmed by user>
**Expected Behavior:** <confirmed by user>

**Isolation Findings:**
- Layers mapped: <all layers>
- Direct API (Swagger/curl) result: <server response wrong / server response correct (client misuse) / not checked>
- Tenant isolation / authorization check: <passed / failed / not applicable / not checked>
- Ruled out: <layer → reason>
- Suspected layer: <one or two>
- Unverified: <layer → reason>   (or "none")

**Artifacts:** Correlation id · Server logs · Request/response sample · Sample document
         (each: available / not available)
---
```

Then print:

```text
ISOLATION COMPLETE — Layer: <layer> | Suspected: <layer(s)> | Unverified: <n> | Next: root-cause analysis
```

Ask once: *"Start root cause analysis with this report? (yes/no)"*. If no, apply the corrections and show the report again.

### Quality check before presenting

- [ ] Title clear and technical; layer, endpoint, and HTTP status stated
- [ ] Every environment field filled or marked `not available`
- [ ] Steps in order and actionable
- [ ] Observed and Expected confirmed by the user
- [ ] Every layer marked ruled out, suspected or unverifiable, with a reason
- [ ] No invented endpoints, errors or versions; no secrets or customer data
- [ ] No unresolved placeholders

---

## How root-cause analysis uses the report

- The report is the BugRecord, plus Isolation Findings.
- `Suspected layer` and `Layer` say where to look first. They are hints; the code still has to confirm them.
- Ruled-out layers are not investigated again unless code evidence contradicts them. On a contradiction, tell the user and ask.
- A `Client` layer finding moves the fix to `bold-idp` with the same ADO id.

## Analysis mode

For an existing report, give: the original report, an improved report, a list of changes with the reason for each, and any ambiguity or unsupported assumption.

## Fix mode

Ask for the report, ask what is wrong with it, then give the improved version and the reason for each change.

## Example of the Phase 3 turn pattern

```text
User: "Document extraction returns 500 on invoice upload."
Agent (turn 1): "Hypothesis: the API controller or validation rejects the request before the job is queued.
  When you call POST /api/v1/documents in Swagger with the same tenant and role, what HTTP status and correlation id do you get?"
User: "202 Accepted, but the status endpoint later shows Failed."
Agent (turn 2): "Then the controller and job enqueueing work, and the fault is in the background job or external dependency.
  Hypothesis: Syncfusion OCR fails on this specific PDF. Does another PDF of the same size succeed?"
User: "Yes, only scanned TIFFs fail."
→ Layer: External dependency (Syncfusion OCR) or Background job. Ruled out: Controller/API.
```

## Harness notes

- This skill produces chat output only. It creates no files and runs no gates.
- `task-loop.md` ROUTE decides that the work is a bug; this skill decides what exactly fails.
