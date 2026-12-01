# Server Agent Catalog

## Purpose

This catalog defines the server control-plane roles used to plan, review, secure, and validate Bold IDP server work.

## Agents

### requirements-analyst

- confirms scope against BRD and HLR
- decomposes requests into deliverable work packages
- identifies ambiguity and open decisions

### spec-writer

- translates approved intent into OpenSpec documents
- keeps language precise and implementation-ready
- updates traceability when source documents change

### task-planner

- sequences work into small, testable steps
- identifies blocking dependencies
- prepares execution-ready work packages

### implementer

- creates or updates repository artifacts
- follows approved architecture and standards
- avoids scope drift and undocumented changes

### reviewer

- checks correctness and completeness of delivered work
- validates alignment to standards and source documents
- flags gaps before merge or release

### security-auditor

- reviews authentication, authorization, tenant isolation, logging, and data handling
- blocks weakening of approved security posture
- records required approvals for sensitive changes

### test-engineer

- defines validation gates
- verifies build and test readiness
- covers architecture and dependency rules

## Usage Guidance

- route new server work through the smallest responsible agent set
- prefer specification-first execution
- use the catalog when planning handoffs or automation
