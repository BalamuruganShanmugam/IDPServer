---
id: autonomy-boundary
kind: policy
version: 1
appliesTo: [all]
---

# Autonomy Boundary — Bold IDP Server

## Decide alone

The agent may decide alone on:

- internal naming
- document structure
- non-public task decomposition
- markdown organization
- local refactors that do not change business scope

## Assume, pin, record

If the product documents are silent but the choice is local and reversible, the agent may:

1. choose a reasonable default
2. write the assumption into the relevant spec or context file
3. add a pinning test or traceability note when implementation exists
4. record the assumption in PROJECT-STATE.md

## Park for a human

Park the decision when it affects any of the following:

- scope expansion beyond the BRD or HLR
- authentication or authorization weakening
- tenant isolation
- SSO or MFA policy changes
- audit retention or compliance posture
- integration contracts or public APIs
- licensing or vendor lock-in concerns
- data export behavior
- workflow approval rules
- any irreversible platform decision

## Prime directive

Never block the whole project on a single question. Park the question, mark the affected tasks blocked, and continue with the next ready item.
