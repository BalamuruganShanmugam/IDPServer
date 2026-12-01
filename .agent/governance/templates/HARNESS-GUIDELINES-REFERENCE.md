# HARNESS-GUIDELINES-REFERENCE.md
## Bold IDP Enterprise Harness Governance Reference

---

# Purpose

This document serves as the canonical reference for generating:

```text
HARNESS-GUIDELINES.md
```

It defines:

```text
Module Routing

Specification Routing

Ownership Rules

AI Agent Behavior

Conflict Resolution

Implementation Governance

Architecture Navigation
```

This document is intended for:

```text
Harness

Copilot

AI Agents

Contributors

Architects

Developers
```

---

# Design Principles

The Harness governance model follows:

```text
Single Source Of Truth

Clear Ownership

No Duplicate Specifications

No Duplicate Responsibilities

Discoverable Architecture

Enterprise Scalability

Future Module Expansion
```

---

# Architecture Navigation Rules

Before implementing any feature:

```text
1. Read Architecture Index

2. Read Module Ownership

3. Read Specification Ownership

4. Determine Responsible Module

5. Determine Responsible Specification

6. Validate Feature Scope

7. Implement Within Ownership Boundaries
```

---

# Required Reading Order

Every AI Agent must read:

```text
ARCHITECTURE-INDEX.md

↓

MODULE-OWNERSHIP.md

↓

SPECIFICATION-OWNERSHIP.md

↓

IMPLEMENTATION-ROADMAP.md

↓

Target Specification
```

before implementation.

---

# Architecture Routing Matrix

---

# Async Processing Changes

Primary Specification:

```text
S-003A
```

Module Owner:

```text
Processing Module
```

Examples:

```text
Queued

Processing

ReviewRequired

Progress

Polling

Status

Lifecycle

Processing Workspace

Automatic Transition
```

Do NOT Route To:

```text
Repository

Review Workflow

Validation
```

---

# Repository Changes

Primary Specification:

```text
S-003R
```

Module Owner:

```text
Documents Module
```

Examples:

```text
Repository Grid

Repository Columns

Repository Search

Repository Filters

Repository Navigation

Document Discovery

Export

Repository UX
```

Do NOT Route To:

```text
Review Queue

Review Workspace
```

---

# Review Experience Changes

Primary Specification:

```text
S-004R
```

Module Owner:

```text
Review Module
```

Examples:

```text
Needs Review Queue

In Review Queue

Approved Queue

Rejected Queue

Review Workspace

Review UX

Validation UI
```

Do NOT Route To:

```text
Documents Module

Processing Module
```

---

# Schema Management Changes

Primary Specification:

```text
S-003B
```

Module Owner:

```text
Schema Management Module
```

Examples:

```text
Document Types

Schema Registry

Schema Models

Schema Versions

Field Definitions
```

---

# Validation Changes

Primary Specification:

```text
S-003C
```

Module Owner:

```text
Validation Module
```

Examples:

```text
Validation Rules

Required Fields

Confidence Validation

Validation States

Validation Results
```

---

# Review Decision Engine Changes

Primary Specification:

```text
S-003D
```

Module Owner:

```text
Review Decision Engine Module
```

Examples:

```text
Auto Approval

Review Routing

Decision Policies

Review Reasons

Threshold Evaluation
```

---

# Review Workflow Changes

Primary Specification:

```text
S-004
```

Module Owner:

```text
Review Workflow Module
```

Examples:

```text
Approve

Reject

Save Draft

Review Lifecycle

Review Status

Review Actions
```

---

# Batch Processing Changes

Primary Specification:

```text
S-005
```

Module Owner:

```text
Batch Processing Module
```

Examples:

```text
Batch Upload

Batch Monitoring

Batch Results

Bulk Processing

Bulk Actions
```

---

# Monitor Changes

Primary Specification:

```text
S-006
```

Module Owner:

```text
Monitor Module
```

Examples:

```text
Processing Metrics

Review Metrics

Queue Metrics

Operational Dashboard

System Health
```

---

# Analytics Changes

Primary Specification:

```text
S-007
```

Module Owner:

```text
Analytics Module
```

Examples:

```text
Reports

Dashboards

Review Analytics

Extraction Accuracy

Trend Analysis

Productivity Metrics
```

---

# Administration Changes

Primary Specification:

```text
S-008
```

Module Owner:

```text
Administration Module
```

Examples:

```text
Users

Roles

Permissions

Feature Flags

Settings

Tenant Configuration
```

---

# Integrations Changes

Primary Specification:

```text
S-009
```

Module Owner:

```text
Integrations Module
```

Examples:

```text
ERP

CRM

Webhook

Connector Framework

External Integrations
```

---

# Security & Audit Changes

Primary Specification:

```text
S-010
```

Module Owner:

```text
Security & Audit Module
```

Examples:

```text
Authentication

Authorization

Audit Logging

Security Policies

Compliance Controls
```

---

# Notifications Changes

Primary Specification:

```text
S-011
```

Module Owner:

```text
Notifications Module
```

Examples:

```text
Review Notifications

Email Notifications

System Alerts

Assignment Notifications
```

---

# Platform / Production Hardening Changes

Primary Specification:

```text
S-012
```

Module Owner:

```text
Platform Module
```

Examples:

```text
Caching

Observability

Scalability

Reliability

Performance

Localization
```

---

# Future AI & Model Management Changes

Reserved Specification:

```text
S-013
```

Module Owner:

```text
AI & Model Management Module
```

Examples:

```text
Prompt Templates

Prompt Versions

Provider Registry

AI Models

Model Configuration

Model Evaluation
```

---

# Future Audit & Compliance Changes

Reserved Specification:

```text
S-014
```

Module Owner:

```text
Audit & Compliance Module
```

Examples:

```text
Audit History

Compliance Reports

Activity Tracking

Review Audit Trail
```

---

# Future Shared Platform Services

Reserved Specification:

```text
S-015
```

Module Owner:

```text
Core Platform Services
```

Examples:

```text
Shared APIs

Cross-Module Services

Localization

Caching Strategies

Observability Services
```

---

# Client vs Server Ownership

---

# Client Owns

```text
UI

UX

Presentation

State Management

Routing

Navigation

Responsive Design

User Interaction
```

---

# Server Owns

```text
Business Logic

Workflow Logic

Decision Logic

Validation Logic

Data Persistence

Domain Rules
```

---

# Shared Contracts Own

```text
DTOs

Contracts

Enums

Request Models

Response Models
```

---

# Specification Resolution Rules

When multiple specifications contain similar content:

Use:

```text
Canonical Owner Wins
```

---

# Example

Feature:

```text
Repository Search
```

Found In:

```text
S-003A

S-003R
```

Owner:

```text
S-003R
```

---

# Example

Feature:

```text
Approve
```

Found In:

```text
S-004R

S-004
```

Owner:

```text
S-004
```

---

# Specification Ownership Priority

```text
Module Ownership

↓

Specification Ownership

↓

Architecture Index

↓

Implementation Notes
```

---

# Conflict Resolution Rules

If ownership appears unclear:

```text
1. Check MODULE-OWNERSHIP.md

2. Check SPECIFICATION-OWNERSHIP.md

3. Check ARCHITECTURE-INDEX.md

4. Escalate To Architecture Review
```

---

# Governance Rules

## Rule 1

Never create duplicate ownership.

---

## Rule 2

Never implement outside the owning module.

---

## Rule 3

Never duplicate specifications when extending functionality.

---

## Rule 4

Every new module must be added to:

```text
Architecture Index

Module Ownership

Specification Ownership

Implementation Roadmap

Harness Guidelines
```

before implementation begins.

---

# Feature Creation Rules

Every new feature must define:

```text
Module Owner

Specification Owner

Client Ownership

Server Ownership

Dependencies
```

before implementation.

---

# AI Agent Behavior Rules

Before modifying code:

```text
Determine Module

↓

Determine Specification

↓

Determine Ownership

↓

Validate Scope

↓

Implement
```

---

# Prohibited Behaviors

Do NOT:

```text
Implement Features Without Ownership

Create Duplicate Specs

Mix Repository And Review Responsibilities

Place Business Logic In Client

Place UI Logic In Server

Ignore Architecture Index
```

---

# Enterprise IDP Principles

Harness must enforce:

```text
Separation Of Concerns

Module Isolation

Clear Ownership

Scalable Architecture

Future Expandability

Discoverability
```

---

# Success Criteria

✅ Single Source Of Truth

✅ Complete Routing Coverage

✅ Module Ownership Enforcement

✅ Specification Ownership Enforcement

✅ No Duplicate Responsibilities

✅ No Architecture Ambiguity

✅ Supports Current Modules

✅ Supports Future Modules

✅ Enterprise Governance Ready

✅ Harness Ready For Large Scale Development