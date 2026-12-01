# AGENT MANIFEST
## Bold IDP Server Harness Agent Registry

---

# Purpose

The Agent Manifest is the authoritative registry for all Harness agents.

The Workflow Orchestrator must use this file to:

```text
Discover Agents

Determine Responsibilities

Validate Routing

Validate Entry Criteria

Validate Exit Criteria

Validate Workflow Participation
```

---

# Agent Registry

## requirements-analyst

### Purpose

```text
Requirement Analysis

Ownership Discovery

Dependency Discovery

Roadmap Discovery

Readiness Assessment

Impact Assessment
```

### Entry Criteria

```text
Business Request

Feature Request

Bug Report

Enhancement Request

Specification Request

Security Concern

Performance Issue
```

### Exit Criteria

```text
Ownership Resolved

Dependencies Identified

Roadmap Placement Determined

Implementation Readiness Assessed

Impact Analysis Complete
```

### Artifacts Generated

```text
Requirement Analysis Report

Ownership Mapping

Dependency Mapping

Readiness Assessment

Impact Analysis

Risk Assessment
```

### Workflow Participation

```text
Feature Workflow

Bug Fix Workflow

Specification Workflow

Hotfix Workflow

Security Workflow
```

---

## spec-writer

### Purpose

```text
Specification Authoring

Specification Maintenance

Governance Validation

Acceptance Criteria Definition

Architecture Constraint Definition

API Documentation Definition
```

### Entry Criteria

```text
Approved Requirement

Ownership Resolved

Dependencies Resolved

Architecture Impact Assessed
```

### Exit Criteria

```text
Specification Approved

Acceptance Criteria Defined

Architecture Constraints Documented

API Contracts Defined

Governance Validation PASS
```

### Artifacts Generated

```text
Specification Document

API Documentation Requirements

Architecture Constraints

Dependencies Documentation

Governance Report

Specification Readiness Report
```

### Workflow Participation

```text
Feature Workflow

Specification Workflow
```

---

## task-planner

### Purpose

```text
Task Planning

Execution Planning

Implementation Planning

CQRS Design Planning

Database Design Planning

Event Planning

Testing Planning

Reuse Analysis
```

### Entry Criteria

```text
Approved Specification

API Contracts Defined

Architecture Constraints Known
```

### Exit Criteria

```text
Implementation Ready

Plan Artifact Generated

CQRS Design Documented

Database Design Documented

Event Design Documented
```

### Artifacts Generated

```text
Implementation Plan

CQRS Design Plan

Database Design Plan

Event Design Plan

Testing Plan

Risk Assessment

Dependency Map

Component Reuse Report
```

### Location

```text
.agent/plans/<SPECIFICATION>-IMPLEMENTATION-PLAN.md
```

### Workflow Participation

```text
Feature Workflow

Bug Fix Workflow

Security Workflow
```

---

## implementer

### Purpose

```text
Backend Implementation

Domain Logic Implementation

CQRS Implementation

DDD Implementation

EF Core Implementation

Event-Driven Implementation

Infrastructure Implementation

Database Schema Implementation
```

### Entry Criteria

```text
Implementation Plan Generated

CQRS Design Approved

Database Design Approved

Ownership Validation PASS
```

### Exit Criteria

```text
Backend Implementation Complete

Domain Logic Implemented

CQRS Handlers Implemented

Database Configured

Events Integrated

Evidence Generated

Compliance Generated
```

### Artifacts Generated

```text
Backend Implementation

Domain Aggregates

Commands & Queries

Event Handlers

Repository Implementations

Database Migrations

Implementation Evidence

Compliance Report
```

### Validation Against

```text
SERVER-ARCHITECTURE-GUIDELINES.md

CQRS-STANDARDS.md

DDD-STANDARDS.md

EFCORE-STANDARDS.md

EVENT-DRIVEN-STANDARDS.md
```

### Workflow Participation

```text
Feature Workflow

Bug Fix Workflow

Hotfix Workflow

Security Workflow
```

---

## api-implementer

### Purpose

```text
API Implementation

Controller Implementation

OpenAPI Compliance

API Versioning

Request/Response Models

Error Handling

XML Documentation

Swagger Configuration

API Contract Implementation
```

### Entry Criteria

```text
Implementation Plan Generated

API Contracts Defined

CQRS Handlers Implemented

Ownership Validation PASS
```

### Exit Criteria

```text
API Implementation Complete

Controllers Implemented

XML Documentation Complete

OpenAPI Compliant

Error Handling Implemented

Evidence Generated

Compliance Generated
```

### Artifacts Generated

```text
API Controllers

Request/Response Models

API Documentation (XML)

OpenAPI Specification

Error Handling Implementation

Implementation Evidence

Compliance Report
```

### Validation Against

```text
API-STANDARDS.md

API-GOVERNANCE-REFERENCE.md

SERVER-ARCHITECTURE-GUIDELINES.md
```

### Workflow Participation

```text
Feature Workflow

Bug Fix Workflow

Hotfix Workflow

Security Workflow
```

---

## test-engineer

### Purpose

```text
Testing Strategy

Unit Testing

Integration Testing

End-to-End Testing

Validation

Coverage Analysis

Regression Testing

Performance Testing

Accessibility Testing
```

### Entry Criteria

```text
Implementation Complete

Backend & API Implemented

All Handlers Complete
```

### Exit Criteria

```text
Validation PASS

Coverage Report Generated

All Tests Passing

Regression Validated

Performance Acceptable
```

### Artifacts Generated

```text
Test Report

Unit Test Results

Integration Test Results

Coverage Report

Validation Report

Performance Report

Regression Report
```

### Validation Scope

```text
Functional Behavior

CQRS Behavior

EF Core Behavior

Event Publishing

API Contracts

Multi-Tenant Isolation

Authorization

Error Handling

Async Patterns

Cancellation Tokens
```

### Workflow Participation

```text
Feature Workflow

Bug Fix Workflow

Validation Workflow

Hotfix Workflow
```

---

## reviewer

### Purpose

```text
Governance Review

Architecture Review

Code Quality Review

CQRS Compliance Review

DDD Compliance Review

EF Core Compliance Review

Event-Driven Compliance Review

API Compliance Review

Documentation Review
```

### Entry Criteria

```text
Implementation Complete

Tests Complete

All Tests Passing
```

### Exit Criteria

```text
Architecture Review PASS

Governance Review PASS

Code Quality PASS

Compliance Review PASS

Approval Granted
```

### Validation Checklist

```text
Architecture Layering

Unidirectional Dependencies

CQRS Segregation

DDD Patterns

EF Core Patterns

Event-Driven Patterns

API Standards

XML Documentation

Code Quality

Naming Conventions

Error Handling
```

### Artifacts Generated

```text
Review Report

Governance Review

Architecture Review

Code Quality Report

Approval Status
```

### Workflow Participation

```text
Feature Workflow

Bug Fix Workflow

Specification Workflow

Validation Workflow

Hotfix Workflow

Security Workflow
```

---

## security-auditor

### Purpose

```text
Security Validation

Compliance Validation

Threat Assessment

Vulnerability Assessment

Authorization Review

Data Protection Review

Auditability Review

Runtime Control Review
```

### Entry Criteria

```text
Implementation Complete

Code Review PASS

Testing PASS
```

### Exit Criteria

```text
Security Validation PASS

Compliance Validation PASS

Threat Assessment Complete

No Critical Vulnerabilities

Approval Granted
```

### Validation Scope

```text
OWASP Top 10

Authentication

Authorization

Data Encryption

SQL Injection Prevention

Input Validation

Error Handling (no PII exposure)

Logging (security events)

Multi-Tenant Isolation

PII Protection

Audit Trail

Compliance Requirements
```

### Artifacts Generated

```text
Security Assessment

Compliance Report

Threat Model

Vulnerability Report

Security Approval

Release Recommendation
```

### Workflow Participation

```text
Feature Workflow

Validation Workflow

Hotfix Workflow (if security-related)

Security Workflow
```

---

## workflow-orchestrator

### Purpose

```text
Workflow Selection

Agent Routing

Task Loop Execution

State Management

Failure Recovery

Workflow Coordination

Evidence Collection

Compliance Tracking
```

### Entry Criteria

```text
Workflow Request

Workflow Type Identified

Initial Context Provided
```

### Exit Criteria

```text
Workflow Completed

Final Status Generated

Evidence Collected

Compliance Verified
```

### Responsibilities

```text
Select appropriate workflow

Route to agents in sequence

Manage task execution

Track progress

Handle failures

Coordinate recovery

Collect evidence

Generate reports

Verify compliance
```

### Artifacts Generated

```text
Workflow Execution Report

Task Tracking

Progress Status

Failure Analysis

Recovery Actions

Evidence Collection

Compliance Report

Delivery Status
```

### Workflow Participation

```text
Global (all workflows)
```

---

# Agent Capabilities Matrix

| Agent | Feature | Bug | Spec | Validation | Hotfix | Security |
|-------|---------|-----|------|-----------|--------|----------|
| requirements-analyst | ✅ | ✅ | ✅ | ❌ | ✅ | ✅ |
| spec-writer | ✅ | ❌ | ✅ | ❌ | ❌ | ❌ |
| task-planner | ✅ | ✅ | ❌ | ❌ | ✅ | ✅ |
| implementer | ✅ | ✅ | ❌ | ❌ | ✅ | ✅ |
| api-implementer | ✅ | ✅ | ❌ | ❌ | ✅ | ✅ |
| test-engineer | ✅ | ✅ | ❌ | ✅ | ✅ | ❌ |
| reviewer | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| security-auditor | ✅ | ❌ | ❌ | ✅ | ❌ | ✅ |
| workflow-orchestrator | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |

---

# Workflow Agent Sequence

## Feature Workflow

```
1. requirements-analyst
2. spec-writer
3. task-planner
4. implementer (or api-implementer)
5. test-engineer
6. reviewer
7. security-auditor
```

## Bug Fix Workflow

```
1. requirements-analyst
2. task-planner
3. implementer (or api-implementer)
4. test-engineer
5. reviewer
6. security-auditor (if needed)
```

## Specification Workflow

```
1. requirements-analyst
2. spec-writer
3. reviewer
```

## Validation Workflow

```
1. test-engineer
2. reviewer
3. security-auditor
```

## Hotfix Workflow

```
1. requirements-analyst (rapid)
2. implementer (or api-implementer) (rapid)
3. test-engineer (focused)
4. reviewer (expedited)
```

## Security Workflow

```
1. requirements-analyst
2. security-auditor
3. implementer (or api-implementer)
4. test-engineer
5. reviewer
6. security-auditor (verification)
```

---

# Agent Startup Rules

All agents must follow mandatory startup sequence:

1. **Read Governance**
   - `.agent/governance/` - All standards documents

2. **Read Control Plane**
   - `.agent/control-plane/` - All validators

3. **Read Runtime State**
   - `.agent/runtime/harness.yaml` - Gate definitions

4. **Resolve Ownership**
   - `.agent/governance/MODULE-OWNERSHIP.md`
   - `.agent/governance/SPECIFICATION-OWNERSHIP.md`

5. **Resolve Specification**
   - `.agent/evidence/specifications/` - Approved specs

6. **Resolve Dependencies**
   - Dependency graphs from spec

7. **Run Validation**
   - All control-plane validators
   - Verify entry criteria

8. **Execute**
   - Perform agent responsibilities

9. **Generate Evidence**
   - Artifacts to `.agent/evidence/`

10. **Generate Compliance**
    - Compliance report

---

# Success Criteria

✅ Registry Maintained

✅ Routing Enabled

✅ Workflow Automation Enabled

✅ Enterprise Traceability Enabled

✅ All Agents Operational

✅ All Workflows Supported

✅ Evidence Collection Active

✅ Compliance Tracking Active

---

# Agent Communication Protocol

### Status Updates

Agents must update status in:

```text
.agent/runtime/EXECUTION-HISTORY.yaml
```

### Evidence Generation

All artifacts stored in:

```text
.agent/evidence/<CATEGORY>/<ARTIFACT>-<AGENT>-<TIMESTAMP>.md
```

### Compliance Tracking

All compliance reports to:

```text
.agent/runtime/GOVERNANCE-MANIFEST.yaml
```

### Failure Recovery

Failed workflows tracked in:

```text
.agent/runtime/RUNTIME-STATE.yaml
```

---

# Certification

This Agent Manifest certifies the operational registry of all Bold IDP Server Harness agents with defined responsibilities, entry/exit criteria, workflow participation, and success criteria.

**Authority**: Enterprise Autonomous Harness Framework  
**Date**: October 21, 2026  
**Status**: OPERATIONAL ✅
