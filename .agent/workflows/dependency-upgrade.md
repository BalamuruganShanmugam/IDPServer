---
id: dependency-upgrade
kind: workflow
version: 1
appliesTo: [all]
invokes: [implementer, test-engineer, security-auditor, reviewer]
requires: [definition-of-done, security-review, release-readiness]
binding: [autonomy-boundary, no-weakening, gate-failure-ask-user, spec-sync]
---

# dependency-upgrade: change a package or base image version

## Context Gate

Before you read any `src/**` file, open the gate and pass each step:

```bash
python3 .agent/tools/harness.py context start dependency-upgrade --task <T-id>
python3 .agent/tools/harness.py context pass <GATE> --task <T-id> --evidence "..."
python3 .agent/tools/harness.py context check --task <T-id>   # must print CONTEXT READY
```

Pass ORIENT, ROUTE, REQUIREMENT, SPEC (one leaf-v3 spec under `openspec/specs/`, found through `openspec/specs/INDEX.md`), SCOPE and LOCKED, in that order.

## 1. Classify the upgrade

| Class | Response |
|---|---|
| Security patch | Do first; usually mechanical |
| Routine patch or minor | Group several in one task |
| Major version | Its own task, with a migration plan |
| .NET major or EF Core major | Its own task; tell the user it is a project event |
| New dependency | Ask the user first (policy `autonomy-boundary`) |
| Dockerfile base image (`mcr.microsoft.com/dotnet/sdk:10.0`, `mcr.microsoft.com/dotnet/aspnet:10.0`) | Needs the user's approval before the change |

For a new dependency, give the user its purpose, why existing code or packages cannot do it, its licence, maintenance activity and size.

## 2. Read the changelog

Read the release notes for every version between the current and the target, not just the target. Record breaking changes that affect this server in the task log. Inferring a migration from the new API misses behaviour changes.

## 3. Upgrade

- Related NuGet packages stay on one matching version (for example all `Microsoft.EntityFrameworkCore.*` packages). A partial upgrade causes errors that look like application bugs.
- One package, or one matched set, per commit, with the updated `.csproj` or `Directory.Packages.props` in the same commit.
- `security-auditor` checks `dotnet list package --vulnerable --include-transitive` output for new advisories.
- An EF Core upgrade needs a check that existing migrations still apply and stay reversible.

## 4. Verify the whole server

A dependency can affect any code path, so run full verification, including the Docker gates:

```bash
python3 .agent/tools/harness.py gate run --lane inner --task <T-id>
python3 .agent/tools/harness.py gate run --lane all --scope full --task <T-id>
```

The inner lane runs 00-restore, 01-build, 02-lint, 03-test and 04-harness-verify. Full verification adds 05-docker-build and 06-image-smoke. If any gate fails or is NOT RUN, stop and ask the user "fix or skip?" (policy `gate-failure-ask-user`).

Also check for new build warnings, obsolete API warnings and growth in the image size.

## 5. Close

Add the spec `# Implementation Log` row (policy `spec-sync`) and run `python3 .agent/tools/task.py done`. Naming: branch `IDP-<ID>`, commit `<ID>: <summary>`, PR title `Feature(<ID>): ...` or `Bug(<ID>): ...`.

## Definition of done

- [ ] Changelogs read for every version in between; breaking changes recorded
- [ ] Related NuGet packages on one version
- [ ] Base image and new dependency changes approved by the user
- [ ] No new advisories from `dotnet list package --vulnerable --include-transitive`
- [ ] Inner lane and full verification pass, including Docker gates
