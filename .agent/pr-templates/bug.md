<!-- PR title: Bug(<ID>): <summary>   (policy: branch-and-pr) -->

## Summary

<The bug, its confirmed root cause (ISOLATION) and the fix, in two or three sentences.>

## Work item

<ADO work item or tracking issue: <ID> and link.>

## Spec

- Leaf: `openspec/specs/<domain>/.../spec.md` (the `Citable specs` row of `openspec/specs/INDEX.md` passed at the SPEC step)
- Implementation Log row: `| <date> | <task> | <ID> | bugfix | <what changed> | <sections> |`

## Tests

<The regression test (`REGRESSION: <test path>::<test name>` from ISOLATION), with the `ctx.py test` summary failing before the fix and passing after it.>

## Gate evidence

<Verdict per gate from `.agent/evidence/<task>/gate-summary.json`: `pass`, `fail` or `NOT RUN` with reason.>

## Notes for reviewers

<Decisions, risks, follow-up tasks.>
