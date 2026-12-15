---
id: escalation
kind: workflow
version: 1
appliesTo: [all]
invokes: [workflow-orchestrator, task-planner, requirements-analyst]
requires: []
binding: [autonomy-boundary, gate-failure-ask-user, no-weakening]
---

# escalation: park a decision or a stuck task for the user

## Context Gate

Before you read any `src/**` file, open the gate and pass each step:

```bash
python3 .agent/tools/harness.py context start escalation --task <T-id>
python3 .agent/tools/harness.py context pass <GATE> --task <T-id> --evidence "..."
python3 .agent/tools/harness.py context check --task <T-id>   # must print CONTEXT READY
```

Pass ORIENT, ROUTE, REQUIREMENT, SPEC (one leaf-v3 spec under `openspec/specs/`, found through `openspec/specs/INDEX.md`), SCOPE and LOCKED, in that order.

## When to escalate

- The decision is irreversible or outside your authority: a public API removal or rename, licensing, security, a new dependency, a Dockerfile base image, a destructive or irreversible EF migration, or a scope change. Never decide these alone (policy `autonomy-boundary`).
- A gate fails or is NOT RUN and the user has not said "fix or skip?" (policy `gate-failure-ask-user`).
- Three substantively different attempts at a task have failed. Stop; a fourth attempt is usually a variation, not a new idea.

## 1. Check the attempts were different

If attempts two and three were small changes to attempt one, say so and try one genuinely different idea before escalating.

## 2. Write the record (`workflow-orchestrator`)

Append an entry to `.agent/DECISIONS-REQUIRED.md` with:

| Field | Content |
|---|---|
| Task | `<T-id>` and ADO id |
| Question | The one decision the user must make |
| Context | What the task tries to achieve and why it stopped |
| Attempts | For each: idea, change made, exact failure output |
| Common factor | What is true across all failures; often the real finding |
| Options | Each option with its cost and risk |
| Recommendation | Your choice and why |
| Needed | The specific input that unblocks the task |

"Needed" must be specific: "the server image tag deployed in staging" helps; "more information" does not. Attach the failing gate output, the reproduction command and the commit SHA.

## 3. Ask the user

Ask the question in chat, with the options and your recommendation. Do not act on the decision until the user answers. Record the user's reply in the same entry.

## 4. Route the blocker (`task-planner`)

| Blocker | Route |
|---|---|
| Missing information | Block the task and name what is needed |
| Product or scope decision | Keep the entry in `.agent/DECISIONS-REQUIRED.md` until answered |
| Client defect | New task in `bold-idp` with the same ADO id |
| Wrong or missing requirement | Return to SPEC (`requirements-analyst`) |

```bash
python3 .agent/tools/task.py block "<one-line reason>"
python3 .agent/tools/task.py next
```

If all remaining work is blocked, tell the user and stop.

## Definition of done

- [ ] Entry written in `.agent/DECISIONS-REQUIRED.md` with a recommendation
- [ ] Evidence attached and reproducible
- [ ] Question asked in chat; no irreversible action taken without an answer
- [ ] Task blocked or rerouted, and the loop moved on
