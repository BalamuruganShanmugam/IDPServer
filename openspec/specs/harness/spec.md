# Delivery Harness (server) - Spec & Debugging Map

Spec format: leaf-v3
Specification ID: HARNESS
Domain: harness
Repository: server (client counterpart: bold-idp `openspec/specs/harness/spec.md`)
Status: IMPLEMENTED
Work item: ADO 273473

> **Last updated:** 2026-12-14
> **Analyzed files:** `.agent/harness.yaml`, `.agent/tools/harness.py`, `.agent/tools/task.py`, `.agent/tools/context_gate.py`, `.agent/tools/parsers.py`, `scripts/check-vulnerable-packages.sh`, `scripts/check-image-smoke.sh`, `Dockerfile`, `.dockerignore`
> **Feature routing:** harness and delivery tooling only. It does not own product behaviour under `src/**`.

### Index

| § | Section | Contents |
|---|---|---|
| 1 | Purpose | What the harness owns |
| 2 | Runtime State | Evidence, lock and context files |
| 3 | How It Should Work | Requirements `R1`-`R11` |
| 4 | How It Actually Works | Flows `F1`-`F6` |
| 5 | Where to Start Debugging | Symptom to entry point |
| 6 | Public API | Commands and files other tools rely on |
| 7 | Testing Checklist | Proof for `R1`-`R11` |
| 8 | Change History | Spec revisions |
| 9 | Files, Dependencies & Invariants | Files, tools, invariants |

---

## 1. Purpose

The harness decides whether a change in the server repository is verified. An agent or a developer runs real tools through `harness.py`. The tool output, not a narrated claim, decides pass or fail. `task.py done` refuses a task without passing evidence, without a test change for a product change, or without an update to the one linked spec.

It owns the gate contract (`.agent/harness.yaml`), the gate runner, the Context Gate, spec navigation through `openspec/specs/INDEX.md` and the evidence files. It does not ship in the server Docker image and does not change product behaviour.

---

## 2. Runtime State

| File | Written by | Read by | What it means |
|---|---|---|---|
| `.agent/evidence/<task>/gate-summary.json` | `harness.py gate run` | `task.py done`, `task.py info` | Verdict of the last gate run for the task, with commit and tree fingerprint |
| `.agent/evidence/<task>/<gate>.log` | `harness.py gate run` | people, agents | Full command output of one gate |
| `.agent/evidence/<task>/trx/` | `03-test` | `trx` parser, `ctx.py test` | VSTest results |
| `.agent/evidence/context/<task>.json` | `harness.py context pass` | `context check`, `task.py done` | Which Context Gate steps passed; the SPEC evidence is the repo-relative leaf path |
| `.agent/harness.lock` | `harness.py lock` | `doctor`, `validate` | Tool versions, gate ids, config hash, repo fingerprint |
| `.agent/HARNESS-LOCK.json` | `harness.py cp-lock` | `harness.py verify` | SHA-256 of every control-plane file, skill, PR template and harness tool |

---

## 3. How It Should Work (Requirements)

| ID | Intent | When | Must end with |
|---|---|---|---|
| **R1** | Inner lane runs the fast checks | `gate run --lane inner` | Gates run in this order: `00-restore`, `01-build` (`-warnaserror`, `errors == 0`), `02-lint` (`dotnet format --verify-no-changes`), `03-test` (`tests > 0 and failed == 0`), `04-harness-verify`, `07-vulnerable-packages` (`vulnerable == 0`). Docker gates do not run |
| **R2** | Outer lane checks the image | `gate run --lane outer` or `--lane all --scope full` | `05-docker-build` runs before `06-image-smoke` (`/health/live` and `/health/ready`). Both are blocking |
| **R3** | Stop on first blocking failure | A blocking gate fails and `--keep-going` is not set | Later gates are listed as not run. The agent asks the user to fix or skip (`policies/gate-failure-ask-user.md`) |
| **R4** | A missing tool is never a pass | The gate's tool is not on PATH | Verdict `error`, shown as `NOT RUN`, with the install hint. Without Docker the verdict is `partial` |
| **R5** | Context before source | `harness.py context start <type> --task <id>` | Steps `ORIENT > ROUTE > REQUIREMENT > SPEC > ISOLATION\|SCOPE > LOCKED` pass in order before `src/**` is read. ISOLATION (bugfix, incident) needs `REGRESSION: <test path>::<test name>`; SCOPE needs `TESTS: <test path>[, ...]` (`existing` only for refactor, dependency-upgrade, escalation). Both need the user's reply |
| **R6** | INDEX navigation | SPEC step | The path must be a `Citable specs` row of `openspec/specs/INDEX.md` and leaf-v3. Task-spec copies (`FEAT-`, `BUG-`, `TASK-` folders), `Not specs` and `Not citable` paths are refused with the right choice. A new, untracked leaf needs `--user-confirmed` |
| **R7** | Verify covers spec navigation | `harness.py verify` (gate `04-harness-verify`) | Fails on a missing INDEX, a dangling INDEX path, a non-leaf-v3 citable spec, a duplicate spec id, an unlisted `spec.md` or a task-spec copy under `openspec/specs/` |
| **R8** | Lock coverage | `harness.py verify` | Any edit to `.agent/tools/*.py`, `.agent/skills/<name>/SKILL.md`, `.agent/pr-templates/*.md` or a top-level control-plane file fails as `modified since lock` until `harness.py cp-lock` |
| **R9** | Tests with every feature and bug fix | `task.py done` for a feature, bugfix or incident that changed a product file under `src/` | Refused when no test file changed (`tests/**/*.cs` counts). `--override` does not skip it; only `--approved-by "<name>"` (journalled) |
| **R10** | Spec sync in the linked spec only | `task.py done` for the same tasks | Refused unless the spec recorded at SPEC was updated, kept leaf-v3, and has an `# Implementation Log` row for the task; refused when another `openspec/specs/**/spec.md` changed or a new spec is not the linked, indexed one |
| **R11** | Done needs full evidence | `task.py done` | Refused unless the last run covers every gate, passes, matches HEAD and the working tree, and `03-test` passed. `--override` cannot skip failing tests |

---

## 4. How It Actually Works (Data Flows)

### F1 - Inner lane

1. `harness.py gate run --lane inner --task <id>` loads `harness.yaml` and selects the inner gates in contract order.
2. Each gate runs its `command` from the repository root with its `timeoutSeconds`.
3. The parser (`exitcode`, `msbuild`, `trx`, `regex`) turns the output into metrics. The threshold decides pass or fail.
4. The runner writes `<gate>.log` and `gate-summary.json`. Outer gates appear under `gatesNotRun`, so the verdict is `partial`.

### F2 - Full verification

`harness.py gate run --lane all --scope full --task <id>` runs the inner gates, then `05-docker-build` (`docker build -f Dockerfile -t bold-idp-server:harness .`), then `06-image-smoke` (`scripts/check-image-smoke.sh`). The verdict is `pass` only when every gate passed.

### F3 - Context Gate

`harness.py context start <type>` prints the routed workflow, its binding policies, `policies/context-before-source.md` and the line `openspec/specs/INDEX.md  (choose the one leaf spec for this task here)`. `context pass` validates each step (`context_gate.py`, byte-identical to the client).

### F4 - Spec navigation

`openspec/specs/INDEX.md` has three tables: `## Citable specs`, `## Not citable` and `## Not specs`. `context_gate.load_spec_index` parses them; the SPEC step and `verify` both use it.

### F5 - Control-plane verify

`harness.py verify` checks file hashes against `HARNESS-LOCK.json`, cross-references in frontmatter, Context Gate routing, spec navigation, gate scripts and state files.

### F6 - Done

`task.py done` checks, in order: Context Gate ready, the test gate passed, a test changed (R9), the linked spec is in sync and is the only spec changed (R10), passing and fresh evidence, risk-gated paths.

---

## 5. Where to Start Debugging (Entry Points)

| Symptom | Start at | Flow |
|---|---|---|
| A gate shows `NOT RUN` | `<gate>.log`, then the gate's `installHint` (the .NET 10 SDK for `dotnet`) | F1 |
| `04-harness-verify` fails with "modified since lock" | `harness.py verify` output. Review the diff, then `harness.py cp-lock` | F5 |
| `04-harness-verify` fails in `-- spec navigation --` | The named path and `openspec/specs/INDEX.md` | F4 |
| SPEC step refused | The refusal names the spec to use instead | F3, F4 |
| `07-vulnerable-packages` fails with `NU1900` | NuGet is unreachable; the audit could not run | F1 |
| `task.py done` refuses with "stale" | Re-run the gates after the last edit | F1, F6 |

---

## 6. Public API

| Surface | Contract |
|---|---|
| `harness.py gate run --lane inner\|outer\|all --scope diff\|full --task <id> [--gate <id>] [--keep-going]` | Exit 0 only when the verdict is `pass` |
| `harness.py validate`, `lock`, `doctor`, `verify`, `cp-lock`, `tier`, `explain`, `gate list` | As in the client harness |
| `harness.py context start\|pass\|check\|status` | As in F3 |
| `task.py add\|next\|verify-submit\|review\|done\|doctor` | As in F6 |
| `openspec/specs/INDEX.md` | Three tables, backticked repo-relative paths (F4) |
| `gate-summary.json` | Keys `task`, `commit`, `tree`, `lane`, `scope`, `verdict`, `gatesNotRun`, `gates[]` with `id` and `verdict` |

---

## 7. Testing Checklist

| Proof | Requirement |
|---|---|
| `gate list` shows 6 inner and 2 outer gates in the order of R1 and R2 | R1, R2 |
| A run without Docker shows `05-docker-build` and `06-image-smoke` as `NOT RUN` and the verdict `partial` | R4 |
| `context start` for all 10 types prints the gate order and existing references | R5 |
| `.agent/tools/tests/test_context_gate.py`, `test_spec_index.py` | R5, R6 |
| `.agent/tools/tests/test_verify_spec_navigation.py` | R7, R8 |
| `.agent/tools/tests/test_task_done.py` | R9, R10, R11 |
| Task loop dry run in a `/tmp` clone: `add`, `next`, Context Gate, inner lane, `verify-submit`, `review`, `done` | R9, R10, R11 |

---

## 8. Change History

| Date | Change |
|---|---|
| 2026-12-14 | First version: gates `00`-`07`, Context Gate, INDEX navigation, done rules and lock coverage (TASK-0001, ADO 273473) |

---

## 9. Files, Dependencies & Invariants

### Main files

- `.agent/harness.yaml` - the gate contract
- `.agent/tools/harness.py`, `parsers.py`, `hyaml.py` - engine
- `.agent/tools/task.py`, `context_gate.py`, `ctx.py` - task state, Context Gate, test summary
- `.agent/tools/tests/` - harness self-tests (`python3 -m unittest discover -s .agent/tools/tests`)
- `scripts/check-vulnerable-packages.sh`, `scripts/check-image-smoke.sh`
- `openspec/specs/INDEX.md` - spec navigation

### Depends on

Python 3, the .NET 10 SDK, NuGet access for `00-restore` and `07-vulnerable-packages`, Docker Engine for the outer lane, and git.

### Invariants

- A gate without `command`, `parser` and `threshold` is not a gate. `validate` fails on it.
- `NOT RUN` is never `PASS`.
- Thresholds only move up.
- `context_gate.py` is byte-identical in the client and the server. `TEST_GATE_ID` is `03-test` here and `04-tests` in the client.

### Environment notes

The cloud sandbox has `python3` but no `python`, no Docker, and no `dotnet` until the .NET 10 SDK is installed (`dotnet-install.sh --channel 10.0 --install-dir $HOME/.dotnet`, then add it to PATH). Outer-lane gates run on CI or a Docker host.

**Known issue (0001, December 2026).** On Windows the harness check reports every locked file as removed, although none changed. It passes on Linux. Judge this gate on CI; do not renew the lock from a Windows computer.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-14 | TASK-0001 | ADO 273473 | feature | Created the server harness spec with the INDEX navigation, SPEC-gate, done and lock-coverage rules | All |
| 2026-10-22 | BUG-0022 | AB#571874 | bugfix | Set manually added table row cell confidence to 0m in ReviewRowEditor.Build | ReviewDraftCommands |
| 2026-12-23 | 0001 | 0001 | bugfix | Tests that need a PostgreSQL server (`BOLDIDP_TEST_POSTGRES`) are reported as skipped when it is not set, not as passed (`PostgresFact`, `PostgresTheory`) | Implementation Log |
| 2026-12-23 | 0001 | 0001 | bugfix | Unstable tests: every test host keeps its intake settings in its own temporary folder; the review lock counter tests, the response time test and the column rename tests on real databases never run beside other tests. No limit or assertion was relaxed | Implementation Log |
| 2026-12-23 | 0001 | 0001 | bugfix | Secret scan: example passwords in documents and comments are placeholders, and the design-time SQL Server connection uses Windows sign-in. No exception was added | Implementation Log |
| 2026-12-23 | 0001 | 0001 | chore | Lint: four test files formatted with `dotnet format` | Implementation Log |
| 2026-12-23 | 0001 | 0001 | docs | Known issue: the harness check fails on Windows for every locked file although none changed (`harness.py` compares paths with `\` to paths with `/`, and hashes files with CRLF line endings). `harness.py` and its lock are not changed; reported to the harness owner. Tests can also run against SQL Server with `BOLDIDP_TEST_SQLSERVER` (`SqlServerFact`) | Environment notes |
