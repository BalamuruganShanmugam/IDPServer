# Bold IDP Server Phase 1 Core IDP Harness

Version: 1.0  
Status: Draft for Review  
Purpose: Define the harness structure for Phase 1 core document intelligence delivery, workflow execution, integration, and reporting.

## 1. Document Purpose

This document defines the harness for Phase 1 of the Bold IDP Server platform.

Phase 1 delivers the first production-ready document intelligence backend release, building on the Phase 0 foundation to provide ingestion, OCR orchestration, classification, extraction, validation, review support, workflow management, integrations, dashboards, and reporting.

## 2. Phase 1 Objective

Deliver an enterprise-ready core IDP backend that can intake documents, process them intelligently, manage exceptions, support approvals, and export trusted business data into downstream systems.

## 3. Phase 1 Scope Summary

### 3.1 In Scope

- document ingestion APIs
- document repository services
- OCR processing orchestration
- document classification orchestration
- data extraction orchestration
- validation engine
- human review support APIs
- workflow management
- enterprise integrations
- dashboards and analytics data services
- reporting APIs
- security controls for processing activities

### 3.2 Out of Scope

- advanced conversational AI
- contract intelligence assistants
- BPMN designer
- process mining
- on-premise deployment
- industry solution packs beyond the initial release scope

## 4. Phase 1 Harness Principles

### 4.1 Accuracy Driven

The harness must promote high-quality data capture and validation.

### 4.2 Exception Aware

Documents that cannot be processed automatically must move into controlled review flows.

### 4.3 Workflow Centric

Business processing must be governed by explicit workflow states and decisions.

### 4.4 Integration Ready

Approved data must be exportable to enterprise systems with traceability.

### 4.5 Measurable

Processing performance, accuracy, and throughput must be measurable at every step.

## 5. Functional Harness Areas

### 5.1 Document Ingestion

#### Purpose

Accept documents through supported channels and prepare them for processing.

#### Harness Controls

- single file upload
- multi-file upload
- drag and drop upload
- email ingestion
- shared folder ingestion
- SharePoint ingestion
- REST API submission

#### Validation Controls

- file type validation
- file size validation
- virus scan validation
- file corruption validation
- duplicate detection

#### Metadata Capture

- upload date
- upload source
- file name
- file size
- uploaded by
- tenant

### 5.2 Document Repository

#### Purpose

Store and manage documents and related processing artifacts.

#### Harness Controls

- original document storage
- OCR result storage
- extracted data storage
- workflow history storage
- version management
- search and retrieval
- archival and retention

#### Operational Expectations

- documents must remain retrievable
- version history must remain intact
- search results must be returned quickly and reliably

#### Repository Grid Fields

- document name
- document type
- document status
- current stage
- progress
- upload date
- created by
- confidence

### 5.3 OCR Processing

#### Purpose

Transform document images into machine-readable content.

#### Harness Controls

- multi-page OCR
- rotated document handling
- scanned document handling
- confidence scoring
- OCR provider abstraction

#### Provider Direction

- primary: Syncfusion Smart Extraction Engine or approved equivalent
- secondary: Azure Document Intelligence or approved equivalent

#### Operational Expectations

- OCR should support structured output generation
- confidence metrics must be available for downstream decisions

### 5.4 Document Classification

#### Purpose

Identify document type and route documents appropriately.

#### Harness Controls

- automated classification
- confidence scoring
- manual override
- threshold-based routing

#### Supported Types

- invoice
- purchase order
- receipt
- bank statement
- KYC document
- application form

#### Operational Expectations

- high-confidence classifications may proceed automatically
- low-confidence classifications must require review
- classification must update the shared CurrentStage value rather than creating a separate status model

### 5.5 Extraction Engine

#### Purpose

Extract structured business fields from the source document.

#### Harness Controls

- header field extraction
- line-item extraction
- table extraction
- repeating section extraction

#### Document Families

- invoice
- purchase order
- receipt
- bank statement
- KYC

#### Operational Expectations

- extraction output must include confidence values
- fields must be traceable back to document evidence
- extraction must update the shared CurrentStage value rather than creating a separate status model

### 5.6 Validation Engine

#### Purpose

Validate extracted data before it enters workflow or integration stages.

#### Harness Controls

- mandatory field checks
- format checks
- business rule checks
- cross-system checks

#### Validation Outcomes

- passed
- warning
- failed

#### Operational Expectations

- validation rules must be configurable
- failures must be logged and routed to review

### 5.7 Human Review Support

#### Purpose

Allow users to review, correct, and approve processed document data.

#### Harness Controls

- document viewer support
- OCR content view
- extracted fields view
- modify, accept, reject, and reprocess actions
- review queue
- exception queue
- rejected queue

#### Operational Expectations

- review activity must be auditable
- confidence indicators must be visible
- corrections must persist correctly

### 5.8 Workflow Management

#### Purpose

Orchestrate document state changes through processing, review, approval, and export.

#### Harness Controls

- straight-through processing
- human review workflow
- approval workflow
- escalation rules
- SLA tracking
- notifications for workflow events

#### Workflow States

- registered
- queued
- OCRProcessing
- OCRCompleted
- ClassificationProcessing
- ClassificationCompleted
- ExtractionProcessing
- ExtractionCompleted
- ValidationRequired
- Approved
- ReviewRequired
- Completed
- Failed

#### Operational Expectations

- routing rules must be traceable
- workflow history must be retained
- the workflow model must align with the shared DocumentStatus and CurrentStage lifecycle model

### 5.9 Enterprise Integration

#### Purpose

Send approved data into downstream enterprise systems.

#### Harness Controls

- data mapping
- retry logic
- manual retry
- error handling
- integration audit trail

#### Supported Targets

- SAP
- Microsoft Dynamics 365
- Salesforce
- SharePoint
- REST APIs
- database targets

#### Operational Expectations

- requests and responses must be traceable
- integration failures must be recoverable

### 5.10 Dashboards and Analytics

#### Purpose

Provide visibility into operational and executive performance.

#### Harness Controls

- operational dashboard
- management dashboard
- executive dashboard
- near real-time refresh
- exportable views

#### Metrics

- documents received
- documents processing
- documents completed
- exceptions
- pending approvals
- STP rate
- accuracy metrics
- throughput trends

### 5.11 Reporting

#### Purpose

Support operational, accuracy, workflow, and compliance reporting.

#### Harness Controls

- processing reports
- queue reports
- rejection reports
- OCR reports
- classification reports
- extraction reports
- SLA reports
- audit reports

#### Operational Expectations

- reports must respect role-based access
- export should be controlled and auditable

## 6. Phase 1 Architecture Harness

### 6.1 Ingestion Architecture

- channel adapters
- validation pipeline
- duplicate detection layer
- metadata persistence

### 6.2 Processing Architecture

- OCR service abstraction
- classification service abstraction
- extraction service abstraction
- validation rules engine

### 6.3 Review Architecture

- work queue model
- reviewer action capture
- document evidence display
- correction persistence

### 6.4 Workflow Architecture

- state machine or workflow engine
- SLA monitoring
- escalation processing
- notification events

### 6.5 Integration Architecture

- mapping layer
- external connector layer
- retry and error handling
- integration audit store

### 6.6 Insight Architecture

- dashboard data model
- KPI aggregation
- reporting dataset generation

## 7. Non-Functional Harness Requirements

### 7.1 Availability

Target availability: 99.5%.

### 7.2 Performance

- backend API response under 3 seconds for standard operations
- average processing time under 5 minutes where applicable

### 7.3 Scalability

- support 10,000+ documents per day
- support 500 concurrent users
- support tenant growth and burst processing

### 7.4 Reliability

- retry support
- failure recovery
- backup support
- recovery observability

### 7.5 Security

- tenant isolation
- RBAC enforcement
- API security
- session security
- encryption in transit and at rest
- audit logging

### 7.6 Maintainability

- modular architecture
- provider abstraction
- configuration-driven workflows
- traceable business rules

## 8. Business Outcome Mapping

### 8.1 Automation

Reduce manual handling through automated document understanding and routing.

### 8.2 Accuracy

Increase the quality of extracted data and reduce rework.

### 8.3 Efficiency

Decrease processing and review cycle times.

### 8.4 Enterprise Readiness

Enable secure downstream integrations and governance.

## 9. Success Metrics

- OCR accuracy above 90%
- classification accuracy above 90%
- extraction accuracy in the target range of 85% to 95%
- STP rate of 50% to 70% in Phase 1
- document processing throughput of 10,000+ per day
- review and approval SLAs met
- platform availability at 99.5%
