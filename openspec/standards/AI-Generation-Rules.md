# Bold IDP Server AI Generation Rules

## 1. Purpose

Define rules for AI-assisted document generation and implementation support.

## 2. Rules of Engagement

- do not invent scope beyond BRD and HLR documents
- do not weaken tenant isolation or security requirements
- do not create public APIs, schemas, or integrations without explicit specification
- record unresolved issues in .agent/DECISIONS-REQUIRED.md
- preserve existing naming and architectural direction unless the spec changes it

## 3. Required Behaviors

- prefer traceable, incremental changes
- keep generated content aligned with the current phase
- ask for approval when a change affects security, licensing, scope, or public contracts
- use the specification documents as the primary source of truth

## 4. Output Expectations

- generate implementation details only when the specification is sufficient
- call out assumptions explicitly
- keep output consistent with tenant-aware and audit-first design
