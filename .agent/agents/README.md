# Bold IDP Harness Agent Usage Guide

## Purpose

This document defines the standard workflow for using Harness agents within the Bold IDP platform.

All development, bug fixes, enhancements, specifications, testing, reviews, and audits must be executed through the appropriate Harness agent.

This workflow ensures:

```text
Governance Compliance

Ownership Compliance

Specification Compliance

Dependency Compliance

Architecture Compliance

Runtime Compliance

Enterprise IDP Governance
```

---

# Harness Architecture

All agents operate within the Bold IDP Harness architecture:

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

Every agent must follow:

```text
HARNESS-AGENT-RULES.md
```

---

# Agent Workflow

The standard workflow is:

```text
requirements-analyst
↓
spec-writer
↓
task-planner
↓
implementer OR frontend-implementer
↓
test-engineer
↓
reviewer
↓
security-auditor
```

---

# Agent Selection Matrix

| Scenario | Agent |
|-----------|-----------|
| New Requirement | requirements-analyst |
| New Specification | spec-writer |
| Task Breakdown | task-planner |
| Backend Feature | implementer |
| Frontend Feature | frontend-implementer |
| Testing | test-engineer |
| Functional Review | reviewer |
| Security Audit | security-auditor |

---

# General Invocation Rules

Every agent invocation should include:

```text
Agent

Task

Target Specification

Expected Deliverables
```

All agents automatically:

```text
Read Governance

Read Control Plane

Read Runtime

Resolve Ownership

Validate Dependencies

Validate Roadmap

Run Runtime Gates

Generate Evidence

Generate Compliance Report
```

---

# New Requirement Analysis

## Agent

```text
requirements-analyst
```

## Usage

```text
Agent:
requirements-analyst

Task:
Analyze:

<business request>

Generate:

Module Ownership

Specification Ownership

Dependencies

Roadmap Placement

Risk Analysis

Implementation Readiness

Follow HARNESS-AGENT-RULES.
```

---

## Example

```text
Agent:
requirements-analyst

Task:

Analyze:

Implement AI-Powered Document Classification

Generate:

Ownership

Specification

Dependencies

Roadmap Placement

Follow HARNESS-AGENT-RULES.
```

---

# Specification Creation

## Agent

```text
spec-writer
```

## Usage

```text
Agent:
spec-writer

Task:

Create Specification For:

<capability>

Generate:

Full Specification

Acceptance Criteria

Dependencies

Roadmap Placement

Runtime Gates

Follow HARNESS-AGENT-RULES.
```

---

## Example

```text
Agent:
spec-writer

Task:

Create Specification For:

Enterprise Search Platform

Generate:

Complete Specification

Acceptance Criteria

Dependencies

Runtime Gates
```

---

# Task Planning

## Agent

```text
task-planner
```

## Usage

```text
Agent:
task-planner

Task:

Create Implementation Plan For:

<specification>

Generate:

Task Breakdown

Execution Order

Dependencies

Validation Requirements
```

---

## Example

```text
Agent:
task-planner

Task:

Create Implementation Plan For:

S-018 Enterprise Search Platform
```

---

# Frontend Feature Implementation

## Agent

```text
frontend-implementer
```

## Usage

```text
Agent:
frontend-implementer

Task:

Implement:

<feature>

Specification:

<specification>

Generate:

Evidence Report

Compliance Report

Follow HARNESS-AGENT-RULES.
```

---

## Example

```text
Agent:
frontend-implementer

Task:

Implement Repository Search Enhancements

Specification:

S-003R Repository Experience

Generate:

Evidence Report

Compliance Report
```

---

# Backend Feature Implementation

## Agent

```text
implementer
```

## Usage

```text
Agent:
implementer

Task:

Implement:

<feature>

Specification:

<specification>

Generate:

Evidence Report

Compliance Report

Follow HARNESS-AGENT-RULES.
```

---

## Example

```text
Agent:
implementer

Task:

Implement Validation Rules Engine

Specification:

S-003C Validation Foundation

Generate:

Evidence Report

Compliance Report
```

---

# Bug Fix Workflow

Use the same implementer agent.

---

## Frontend Bug Fix

```text
Agent:
frontend-implementer

Task:

Fix:

<bug description>

Generate:

Root Cause Analysis

Evidence Report

Compliance Report
```

---

## Backend Bug Fix

```text
Agent:
implementer

Task:

Fix:

<bug description>

Generate:

Root Cause Analysis

Evidence Report

Compliance Report
```

---

# Testing

## Agent

```text
test-engineer
```

## Usage

```text
Agent:
test-engineer

Task:

Validate:

<implementation>

Generate:

Coverage Report

Functional Validation

Compliance Validation

Runtime Validation
```

---

## Example

```text
Agent:
test-engineer

Task:

Validate:

Repository Search Enhancements

Generate:

Coverage Report

Compliance Report
```

---

# Functional Review

## Agent

```text
reviewer
```

## Usage

```text
Agent:
reviewer

Task:

Review:

<implementation>

Generate:

PASS

PASS WITH RISKS

FAIL

Follow HARNESS-AGENT-RULES.
```

---

## Example

```text
Agent:
reviewer

Task:

Review:

Validation Rules Engine Implementation
```

---

# Security Audit

## Agent

```text
security-auditor
```

## Usage

```text
Agent:
security-auditor

Task:

Audit:

<implementation>

Generate:

Security Findings

Compliance Findings

Risk Classification

Follow HARNESS-AGENT-RULES.
```

---

## Example

```text
Agent:
security-auditor

Task:

Audit:

Authentication Module
```

---

# Example End-To-End Workflow

## Request

```text
Implement Repository Search Improvements
```

---

## Step 1

```text
Agent:
requirements-analyst
```

Output:

```text
Module Ownership

Specification Ownership

Dependencies

Roadmap Placement
```

---

## Step 2

```text
Agent:
spec-writer
```

Output:

```text
Specification Updates

Acceptance Criteria

Runtime Gates
```

---

## Step 3

```text
Agent:
task-planner
```

Output:

```text
Implementation Tasks

Execution Order

Validation Plan
```

---

## Step 4

```text
Agent:
frontend-implementer
```

Output:

```text
Feature Implementation

Evidence Report

Compliance Report
```

---

## Step 5

```text
Agent:
test-engineer
```

Output:

```text
Coverage Report

Validation Report
```

---

## Step 6

```text
Agent:
reviewer
```

Output:

```text
PASS

PASS WITH RISKS

FAIL
```

---

## Step 7

```text
Agent:
security-auditor
```

Output:

```text
Security Findings

Compliance Findings

Risk Assessment
```

---

# Mandatory Rules

All agents must:

✅ Read Governance

✅ Read Control Plane

✅ Read Runtime

✅ Follow HARNESS-AGENT-RULES

✅ Validate Ownership

✅ Validate Dependencies

✅ Validate Roadmap

✅ Respect Runtime Gates

✅ Generate Evidence

✅ Generate Compliance Reports

---

# Prohibited Actions

Agents must NEVER:

```text
Implement Outside Ownership

Bypass Runtime Gates

Ignore Dependencies

Ignore Governance

Ignore Specifications

Ignore Compliance Reporting
```

---

# Success Criteria

✅ Governance Compliant

✅ Ownership Compliant

✅ Dependency Compliant

✅ Roadmap Compliant

✅ Architecture Compliant

✅ Runtime Compliant

✅ Fully Auditable

✅ Fully Traceable

✅ Enterprise IDP Compliant

✅ Harness Compliant

✅ Production Ready