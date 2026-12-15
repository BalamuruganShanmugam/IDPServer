---
id: test-first
kind: policy
version: 1
appliesTo: [feature, bugfix, incident, refactor, api-change, performance, security, test-backfill, dependency-upgrade, escalation]
---

# Test First — Bold IDP

Restates `AGENTS.md` rule 5: write tests first, from the requirement and the openspec spec, not from reading the code. How the harness checks it:

## Name the tests at the Context Gate

- **Bugfix, incident:** the ISOLATION evidence carries `REGRESSION: <test path>::<test name>`. The file need not exist yet.
- **Every other type:** the SCOPE evidence carries `TESTS: <test path>[, <test path>…]`. `TESTS: existing` is allowed only for `refactor`, `dependency-upgrade` and `escalation`.

A test path is a client test (`*.test.*` / `*.spec.*` with `[cm]?[jt]sx?`, `/__tests__/`, `src/test/`, `/test-utils/`), a server test (`tests/**/*.cs`) or a harness self-test (`.agent/tools/tests/test_*.py`).

## Write and run them in order

- **Bugfix:** run the regression test before the fix and show it failing, then after the fix and show it passing. Put both `python3 .agent/tools/ctx.py test` summaries in the task report.
- **Feature:** write the tests named at SCOPE from the requirement and the spec before the implementation.

## Done

When a `feature`, `bugfix` or `incident` task changed a product file under `src/` and no test file, `task.py done` refuses:

`REFUSED: <id> cannot be done - no test was added or changed for this <type> (<n> product file(s) under src/ changed).`

`--override` does not skip it. Only a named human may accept it with `--approved-by "<name>"`, which is journalled.

Honest limit: the harness checks that a test changed and that the evidence names tests. It cannot prove the test was written or failed first; that stays this workflow rule, with the recorded output.
