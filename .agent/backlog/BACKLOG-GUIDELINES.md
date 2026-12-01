````markdown
# Backlog Governance Guidelines

## Creation rules

Create a backlog item when **all** hold:

```text
Validation Result = PASS
AND a Specification Gap exists (Implemented != Specification)
AND the gap is Non-Blocking
```

### Blocker (never backlogged; fails the workflow)

Feature unusable; workflow broken; security violation; governance violation; compliance violation; acceptance-criteria failure preventing delivery.

### Non-Blocker (backlogged)

Enhancement; optional UX improvement; future optimization; reporting feature; additional filtering; future operational capability.

If classification is uncertain, treat it as a blocker and escalate (autonomy-boundary policy). Never silently ignore a gap.

## Identifier standard

`<Specification>-HF-<NNN>` (HF = Harness Follow-up). NNN is a zero-padded sequence per specification, starting at 001, never reused. Examples: `S-003R-HF-001`, `S-003R-HF-002`, `S-004-HF-001`, `T-XXXX-HF-001`.

Item artifacts are stored as `.agent/backlog/items/<ID>.md`. `.agent/backlog/` is outside the duplication gate's scan roots (governance, control-plane, runtime, docs, openspec, src), so item files do not collide with specification identifiers. Do not copy item files into those roots.

## Lifecycle

```text
Open -> Planned -> In Progress -> Completed
  \____________________________-> Cancelled
```

Each transition updates `Last Updated` in the item and the row in `BACKLOG.md`. Cancelled requires a reason in the item.

## Traceability

Specification gap -> backlog item -> registry row -> evidence reports -> Backlog workflow task -> completion evidence. Every item records its source workflow and specification; every registry row maps to exactly one item file.

## Evidence

Reports are written to `.agent/evidence/backlog/` (see its README).

````
