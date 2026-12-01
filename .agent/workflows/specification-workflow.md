# SPECIFICATION WORKFLOW
## Bold IDP Server Enterprise Specification Governance Workflow

---

# Purpose

The Specification Workflow governs:

```text
New Specifications

Specification Refinements

Architecture Changes

Ownership Changes

API Contract Changes

Data Model Changes

Governance Changes

Roadmap Changes
```

---

# Workflow

```text
Requirement Request
↓
requirements-analyst
↓
spec-writer
↓
reviewer
↓
Specification Approved
```

---

# Agent Responsibilities

## requirements-analyst

Generate:

```text
Capability Analysis

Ownership Analysis

Dependency Analysis

Roadmap Alignment

Architecture Impact Assessment
```

Validate Against:

```text
ARCHITECTURE-INDEX.md
MODULE-OWNERSHIP.md
SPECIFICATION-OWNERSHIP.md
IMPLEMENTATION-ROADMAP.md
```

Result:

```text
PASS | FAIL
```

---

## spec-writer

Generate:

```text
Specification

Acceptance Criteria

Dependencies

Runtime Requirements

API Documentation Requirements

CQRS Design Guidance

Data Model Design Guidance

Event Design Guidance
```

Validate Against:

```text
spec.md template
API-GOVERNANCE-REFERENCE.md
SERVER-ARCHITECTURE-GUIDELINES.md
```

Include:

```text
XML Documentation Requirements

API Contract Specification

Database Schema Specification

Domain Event Specification

Testing Strategy
```

Result:

```text
PASS | FAIL
```

---

## reviewer

Validate:

```text
Architecture Alignment

Ownership Correctness

Governance Compliance

Compliance Requirements

Completeness

Clarity

Feasibility
```

Against:

```text
SERVER-ARCHITECTURE-GUIDELINES.md
CQRS-STANDARDS.md
EFCORE-STANDARDS.md
EVENT-DRIVEN-STANDARDS.md
API-STANDARDS.md
```

Result:

```text
APPROVED | REJECTED
```

---

# Deliverables

Generate:

```text
Approved Specification

Governance Report

Readiness Assessment

Architecture Alignment Report
```

Artifacts:

```text
.agent/evidence/specifications/<SPECIFICATION>.md
```

---

# Stop Conditions

```text
Ownership Conflict

Duplicate Specification

Architecture Conflict

Roadmap Conflict

Feasibility Concerns

Governance Violation
```

---

# Success Criteria

✅ Specification Approved

✅ Governance Approved

✅ Architecture Approved

✅ Ownership Confirmed

✅ Dependencies Mapped

✅ Ready For Planning
