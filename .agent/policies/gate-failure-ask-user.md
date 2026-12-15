---
id: gate-failure-ask-user
kind: policy
version: 1
appliesTo: [all]
---

# Gate Failure → Ask the User — Bold IDP

When any gate fails or cannot run, the agent stops and asks the user. It never fixes,
skips or weakens anything on its own.

## Unit tests (`03-test` gate)

`python .agent/tools/harness.py gate run --lane all --task <T-id>` runs `dotnet test`
(`.agent/runtime/tests-gate.yaml`) and reads the trx result. It passes only when at least one
test ran, zero tests failed or errored, and `dotnet test` exited 0.

If it does not pass, the harness prints **ASK THE USER NOW** with the failing tests. Then:

1. Relay the printed question to the user verbatim: *"N unit test(s) failed. Should I fix them? (yes / no)"*
2. Wait for the reply. Do not change code before it arrives.
3. **Yes** → fix the product code, then re-run the gate. If tests still fail, ask again.
4. **No** → stop. The task stays not done. Record the decision in the task's `## Log`.
5. After 3 failed runs (`loop.verifyRetryLimit`), do not attempt another fix; ask the user how to proceed.

## Never

- Delete, skip (`[Fact(Skip = ...)]`), focus or comment out a test.
- Change a test's expected value so it matches wrong behaviour.
- Lower the gate threshold or disable the gate (policy: no-weakening).
- Report tests as passed when the gate says FAIL or NOT RUN.

## Done

`task.py done` refuses while the `03-test` gate is not PASS for the current commit.
`--override` does not bypass this. Only a human can accept failing tests, with
`--approved-by "<name>"`, which is journalled.
