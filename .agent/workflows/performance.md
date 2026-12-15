---
id: performance
kind: workflow
version: 1
appliesTo: [all]
invokes: [requirements-analyst, implementer, test-engineer, reviewer]
requires: [definition-of-done]
binding: [spec-before-code, no-weakening, gate-failure-ask-user, spec-sync]
---

# performance: latency, throughput, database queries and memory

## Context Gate

Before you read any `src/**` file, open the gate and pass each step:

```bash
python3 .agent/tools/harness.py context start performance --task <T-id>
python3 .agent/tools/harness.py context pass <GATE> --task <T-id> --evidence "..."
python3 .agent/tools/harness.py context check --task <T-id>   # must print CONTEXT READY
```

Pass ORIENT, ROUTE, REQUIREMENT, SPEC (one leaf-v3 spec under `openspec/specs/`, found through `openspec/specs/INDEX.md`), SCOPE and LOCKED, in that order.

## The rule this workflow enforces

Measure before you optimise, and measure again after. Without numbers, a change with no effect looks the same as an improvement.

## 1. Measure the baseline

Record in the task log before you change anything:

- The metric: request latency, throughput, query count or time per request, allocations, or heap growth.
- The current value, taken from a tool: request timings, `dotnet-counters`, a BenchmarkDotNet result, or EF query logs.
- The workload, precise enough to repeat: endpoint, tenant, row count, payload size and image tag.
- At least three runs, so you can see the variance.

## 2. Profile to find the cause

Use `dotnet-counters`, EF query logs and request timings to find where the time or memory goes. State it as a share: "70% of the request time is one N+1 query" can be acted on; "the endpoint is slow" cannot.

## 3. Set the target

Write a number and the reason for it, for example "p95 of the list endpoint under 300 ms so the client screen loads in under 1 s". A target gives the work a stopping point.

## 4. Optimise one change at a time (`implementer`)

Measure after each change. Try the cheaper fixes first: remove unneeded work, fix N+1 queries, add `AsNoTracking` for reads, add or fix indexes, cache stable results, then micro-optimise only if needed. Index changes need a reversible EF migration. Do not add a dependency for this without asking the user.

## 5. Verify

Measure the metric the same way as the baseline. Then run:

```bash
python3 .agent/tools/harness.py gate run --lane inner --task <T-id>
```

Correctness gates must still pass, including `03-test`; this is where speed-for-correctness trades hide. If any gate fails or is NOT RUN, stop and ask the user "fix or skip?" (policy `gate-failure-ask-user`).

## 6. Review and close (`reviewer`)

Record baseline, target and result next to each other in the spec's `# Implementation Log` row (policy `spec-sync`). Run `python3 .agent/tools/task.py done`. Naming: branch `IDP-<ID>`, commit `<ID>: <summary>`, PR title `Bug(<ID>): ...` or `Feature(<ID>): ...`.

## Definition of done

- [ ] Baseline measured and recorded before any change
- [ ] Cause found by profiling and stated as a share
- [ ] Target stated as a number with a reason
- [ ] Result measured the same way as the baseline
- [ ] Inner lane passes
