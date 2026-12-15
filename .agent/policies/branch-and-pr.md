---
id: branch-and-pr
kind: policy
version: 1
appliesTo: [all]
---

# Branch and PR Standard — Bold IDP

Restates `AGENTS.md` rule 10. No new rules.

- Branch `IDP-<ID>`.
- Commit `<ID>: <summary>`.
- PR title `Bug(<ID>):` or `Feature(<ID>):`.
- PR body = the matching template in `.agent/pr-templates/` (`bug.md` or `feature.md`), as-is, with every section filled.
- `<ID>` = the ADO work item id or tracking issue (digits).
- Create PRs with the cloud agent's built-in integration.

## Preset workspace branch

A Bold Create workspace pushes only its preset branch (`bc/<task>-<slug>`) and refuses others. There the `IDP-<ID>` branch rule is met by the commit and PR title format; the agent does not create or push another branch.
