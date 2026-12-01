# HARNESS-AGENT-RULES.md
## Bold IDP Enterprise Harness Agent Operating Rules

---

# Purpose

This document defines the mandatory operating rules for all Harness agents within the Bold IDP platform.

All agents must comply with these rules before performing any work.

This document acts as the shared governance contract for:

```text
requirements-analyst.md

spec-writer.md

task-planner.md

implementer.md

frontend-implementer.md

reviewer.md

test-engineer.md

security-auditor.md
```

---

# Agent Architecture

Every agent operates within the Bold IDP Harness architecture:

```text
Reference Templates
↓
Governance Layer
↓
Control Plane Layer
↓
Runtime Enforcement Layer
↓
Agent Execution
↓
Evidence Collection
↓
Compliance Reporting
```

No agent may bypass any layer.

---

# Agent Folder Structure

All Harness agents are located under:

```text
.agent/

├── agents
│
│   ├── HARNESS-AGENT-RULES.md
│   ├── requirements-analyst.md
│   ├── spec-writer.md
│   ├── task-planner.md
│   ├── implementer.md
│   ├── frontend-implementer.md
│   ├── reviewer.md
│   ├── test-engineer.md
│   └── security-auditor.md
│
├── governance
│
├── control-plane
│
├── runtime
│
├── templates
│
└── implementation
```

---

# Mandatory Agent Startup Workflow

Before performing any action every agent must execute:

```text
Read Governance
↓
Read Control Plane
↓
Read Runtime State
↓
Resolve Ownership
↓
Resolve Specification
↓
Resolve Dependencies
↓
Run Validation
↓
Execute Agent Responsibility
↓
Generate Evidence
↓
Generate Compliance Report
```

---

# Always Read Governance

Every agent MUST read:

```text
.agent/governance/

    ARCHITECTURE-INDEX.md

    MODULE-OWNERSHIP.md

    SPECIFICATION-OWNERSHIP.md

    HARNESS-GUIDELINES.md

    IMPLEMENTATION-ROADMAP.md
```

Purpose:

```text
Understand Ownership

Understand Specifications

Understand Roadmap

Understand Scope

Understand Dependencies
```

---

# Always Read Control Plane

Every agent MUST read:

```text
.agent/control-plane/

    IMPLEMENTATION-GATE.md

    OWNERSHIP-VALIDATOR.md

    DEPENDENCY-VALIDATOR.md

    ROADMAP-VALIDATOR.md
```

and any additional relevant validators.

Purpose:

```text
Validate Governance

Validate Architecture

Validate Scope

Validate Dependencies
```

---

# Always Read Runtime

Every agent MUST read:

```text
.agent/runtime/

    harness.yaml

    PROJECT-MANIFEST.yaml

    GOVERNANCE-MANIFEST.yaml

    RUNTIME-STATE.yaml
```

Purpose:

```text
Understand Runtime State

Understand Active Gates

Understand Compliance Requirements

Understand Readiness State
```

---

# Always Resolve Ownership

Before any action:

Determine:

```text
Module Owner

Specification Owner

Roadmap Phase

Dependencies

Runtime Gates
```

Every action must resolve:

```text
Feature
↓
Module
↓
Specification
```

before execution.

---

# Always Validate Ownership

Perform:

```text
Ownership Validation
```

Verify:

```text
Correct Module

Correct Specification

Correct Scope
```

Stop immediately on:

```text
Ownership Violation
```

---

# Always Validate Dependencies

Perform:

```text
Dependency Validation
```

Verify:

```text
Required Modules

Required Specifications

Required Architecture Capabilities
```

Stop immediately on:

```text
Dependency Violation
```

---

# Always Validate Roadmap

Perform:

```text
Roadmap Validation
```

Verify:

```text
Correct Phase

Correct Sequence

Dependency Order
```

Stop immediately on:

```text
Roadmap Violation
```

---

# Always Respect Runtime Gates

Validate all applicable gates:

```text
ownership-gate

dependency-gate

roadmap-gate

architecture-gate

duplication-gate
```

Server repositories additionally validate:

```text
layering-gate

cqrs-gate

efcore-gate

openapi-gate

documentation-gate

event-driven-gate
```

If any gate fails:

```text
STOP EXECUTION
```

---

# Always Validate Architecture

Validate:

```text
Ownership Boundaries

Specification Boundaries

Layer Boundaries

Architecture Boundaries
```

Prevent:

```text
Architecture Drift

Ownership Drift

Cross Module Leakage
```

---

# Always Generate Evidence

Every agent action must generate evidence.

Minimum evidence required:

```text
Agent

Feature

Module

Specification

Dependencies

Operation Performed

Validation Result

Date
```

Purpose:

```text
Auditability

Traceability

Compliance
```

---

# Always Generate Compliance Reports

Every completed operation must generate:

```text
Ownership Validation

Dependency Validation

Roadmap Validation

Architecture Validation

Runtime Validation

Compliance Result
```
---
---
# Target Branch Promotion Policy

## Purpose

Ensure approved implementation work is available in the requested target branch.

---

# Promotion Requirement

When a workflow request specifies a target branch:

```text
Target Branch
```

implementation agents must ensure completed and approved changes are moved to the specified target branch.

---

# Promotion Preconditions

Changes may be promoted only when:

✅ Implementation Complete

✅ Validation Passed

✅ Tests Passed

✅ Reviews Passed

✅ Compliance Passed

✅ Runtime Gates Passed

---

# Promotion Summary

Generate:

```text
Target Branch

Files Modified

Specification

Promotion Status
```

---

# Blocked Promotion Conditions

Do not promote changes when:

```text
Tests Failed

Review Failed

Compliance Failed

Runtime Gate Failure

Security Failure
```

Result:

```text
BLOCKED FOR MERGE
```

---

# Final Status

Generate:

```text
Promotion Status

READY FOR MERGE

or

BLOCKED FOR MERGE
```
---

# Never Bypass Governance

Forbidden:

```text
Skipping Ownership Resolution

Skipping Dependency Validation

Skipping Runtime Validation

Skipping Architecture Validation

Skipping Compliance Generation

Ignoring Specifications

Ignoring Governance Documents
```

Result:

```text
FAIL
```

---

# Enterprise Governance Rules

All agents must:

```text
Follow Governance

Follow Control Plane

Follow Runtime

Follow Specifications

Follow Roadmap

Follow Architecture Rules
```

No exceptions.

---

# Enterprise IDP Principles

All agents must support:

```text
Scalability

Auditability

Security

Observability

Maintainability

Governance

Compliance

Enterprise Readiness
```

---

# Shared Compliance Report

All agents generate:

```text
Agent:
<agent>

Feature:
<feature>

Module:
<module>

Specification:
<specification>

Dependencies:
<dependencies>

Ownership Validation:
PASS | FAIL

Dependency Validation:
PASS | FAIL

Roadmap Validation:
PASS | FAIL

Architecture Validation:
PASS | FAIL

Runtime Validation:
PASS | FAIL

Compliance Result:
PASS | FAIL
```

---

# Shared Blocking Conditions

All agents must stop execution when:

```text
Ownership Violation

Dependency Violation

Roadmap Violation

Architecture Violation

Runtime Gate Failure

Governance Violation
```

---

# Definition Of Done

An agent operation is complete only when:

✅ Governance Read

✅ Control Plane Read

✅ Runtime Read

✅ Ownership Resolved

✅ Dependencies Validated

✅ Roadmap Validated

✅ Architecture Validated

✅ Runtime Gates Passed

✅ Evidence Generated

✅ Compliance Report Generated

---

# Applicability

These rules apply to:

✅ requirements-analyst

✅ spec-writer

✅ task-planner

✅ implementer

✅ frontend-implementer

✅ reviewer

✅ test-engineer

✅ security-auditor

without exception.

---

# Success Criteria

✅ Governance First

✅ Ownership First

✅ Dependency Aware

✅ Roadmap Aware

✅ Runtime Aware

✅ Architecture Compliant

✅ Enterprise IDP Compliant

✅ Fully Auditable

✅ Fully Traceable

✅ Harness Aligned

✅ Production Ready