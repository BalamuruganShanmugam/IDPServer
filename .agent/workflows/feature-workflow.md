# FEATURE WORKFLOW
## Bold IDP Server Enterprise Feature Delivery Workflow

---

# Purpose

The Feature Workflow governs the implementation of:

```text
New Capabilities

Business Enhancements

Major Functional Features

Platform Features

API Enhancements

Integration Features
```

This workflow ensures complete governance from requirement intake through production readiness.

---

# Applicable Specifications

Examples:

```text
S-001 Document Upload Service
S-002 Document Repository
S-003 Processing Status Tracking
S-004 Classification Service
S-005 Extraction Service
S-006 Review Workflow Service

Future Feature Specifications
```

---

# Workflow

```text
Business Request
↓
requirements-analyst
↓
spec-writer
↓
task-planner
↓
implementer / api-implementer
↓
test-engineer
↓
reviewer
↓
security-auditor
↓
Ready For Merge
```

---

# Agent Responsibilities

## requirements-analyst

Generate:

```text
Capability Analysis

Ownership Analysis

Dependency Analysis

Roadmap Placement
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

Architecture Constraints

Dependencies

API Documentation Requirements
```

Result:

```text
PASS | FAIL
```

---

## task-planner

Generate:

```text
Implementation Plan

Component Reuse Report

Testing Plan

Compliance Requirements

CQRS Design Plan

Database Design Plan

Event Plan
```

Artifact:

```text
.agent/plans/<SPECIFICATION>-IMPLEMENTATION-PLAN.md
```

Result:

```text
READY FOR IMPLEMENTATION

or

BLOCKED
```

---

## implementer / api-implementer

Generate:

```text
Implementation

Domain Logic

CQRS Handlers

Evidence Report

Compliance Report
```

Validate Against:

```text
SERVER-ARCHITECTURE-GUIDELINES.md
CQRS-STANDARDS.md
EFCORE-STANDARDS.md
EVENT-DRIVEN-STANDARDS.md
API-STANDARDS.md
```

Result:

```text
READY FOR TESTING
```

---

## test-engineer

Generate:

```text
Unit Test Report

Integration Test Report

Validation Report

Coverage Report

Regression Report
```

Validate Against:

```text
DEFINITION-OF-DONE.md
```

Result:

```text
PASS | FAIL
```

---

## reviewer

Generate:

```text
Functional Review

Architecture Review

Governance Review

Security Review
```

Validate Against:

```text
Architecture Gates
CQRS Gate
DDD Gate
EF Core Gate
Event-Driven Gate
API Gate
Documentation Gate
```

Result:

```text
APPROVED | REJECTED
```

---

## security-auditor

Generate:

```text
Security Assessment

Compliance Report

Vulnerability Scan

Authorization Review
```

Result:

```text
APPROVED | REJECTED
```

---

# Deliverables

Generate:

```text
Feature Specification

Implementation Plan

Implementation Code

Unit Tests

Integration Tests

Security Assessment

Code Review Approval

Ready For Merge
```

---

# Stop Conditions

```text
Ownership Conflict

Dependency Conflict

Scope Expansion

Architecture Violation

Security Concern
```

---

# Success Criteria

✅ Specification Approved

✅ Implementation Plan Generated

✅ Code Implemented

✅ All Tests Passing

✅ Code Review Approved

✅ Security Approved

✅ All Gates Passing

✅ Ready For Merge

✅ Ready For Production
