# BUG FIX WORKFLOW
## Bold IDP Server Enterprise Defect Resolution Workflow

---

# Purpose

The Bug Fix Workflow governs:

```text
API Issues

Functional Defects

Regression Defects

Production Issues

Performance Issues

Stability Issues

Data Access Issues
```

Examples:

```text
Query Handler Error

Command Handler Failure

EF Core Configuration Issue

Event Publishing Failure

API Response Error

Multi-Tenant Access Issue

Async/Await Deadlock
```

---

# Workflow

```text
Defect Report
↓
requirements-analyst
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

# Notes

Specification updates are not normally required.

Use spec-writer only when:

```text
Acceptance Criteria Changes

Ownership Changes

Behavior Changes

Architecture Changes

API Contract Changes
```

---

# Agent Responsibilities

## requirements-analyst

Generate:

```text
Root Cause Analysis

Impact Analysis

Reproduction Steps

Scope Assessment
```

---

## task-planner

Generate:

```text
Fix Plan

Testing Strategy

Regression Prevention Plan

Rollback Plan
```

---

## implementer / api-implementer

Generate:

```text
Root Cause Fix

Evidence Report

Regression Validation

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

---

## test-engineer

Generate:

```text
Root Cause Verification

Regression Test Report

Coverage Report

Fix Validation
```

---

## reviewer

Generate:

```text
Code Review

Architecture Compliance

Governance Review
```

---

## security-auditor

Generate:

```text
Security Assessment (if applicable)

Compliance Report
```

---

# Deliverables

Generate:

```text
Root Cause Analysis

Fix Plan

Evidence Report

Regression Validation

Compliance Report

Test Report

Code Review Approval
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

✅ Root Cause Identified

✅ Fix Implemented

✅ Regression Safe

✅ Ownership Compliant

✅ All Tests Passing

✅ Security Approved

✅ Ready For Merge

✅ Ready For Production
