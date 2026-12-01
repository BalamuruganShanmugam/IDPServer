# Bold IDP Server Application Architecture

## 1. Purpose

Define the application-layer architecture for the Bold IDP Server foundation scaffold.

## 2. Application Layer Objectives

- implement the use case orchestration model for the POC
- keep business logic separate from transport and infrastructure concerns
- use MediatR to organize commands, queries, and handlers
- apply FluentValidation before handler execution
- keep the implementation ready for later expansion into platform and processing features

## 3. Architectural Pattern

The application layer should follow Clean Architecture principles.

Recommended layering:

- API / presentation
- application
- domain
- infrastructure

## 4. Application Responsibilities

### 4.1 Command Handling

Commands should represent state-changing actions such as upload requests.

### 4.2 Query Handling

Queries should represent read-only access such as processing status, OCR output, extraction output, and dashboard metrics.

Processing status queries must use the shared DocumentStatus, CurrentStage, and Progress lifecycle model.

### 4.3 Validation

Validation rules should be defined separately from handlers and should execute before business logic.

### 4.4 Mapping

The application layer should map transport contracts to internal request models and return response models suitable for the API boundary.

### 4.5 Orchestration

The application layer should coordinate mock processing behavior for the POC and later real service orchestration when the platform expands.

## 5. MediatR Design

### 5.1 Requests

Each use case should be represented by a request object.

### 5.2 Handlers

Each request should have a single handler that owns the use case behavior.

### 5.3 Pipeline Behaviors

Recommended pipeline behaviors:

- validation behavior
- logging behavior
- exception handling behavior
- correlation behavior

## 6. FluentValidation Usage

Validation should be applied to:

- file uploads
- route parameters
- query parameters
- any future body payloads

Validation failures should be returned clearly to the API layer.

## 7. Domain Model Direction

The application should be able to evolve toward a small domain model that includes:

- document
- document status
- document lifecycle model
- OCR result
- extraction result
- dashboard summary

## 8. POC Implementation Behavior

For the POC, the application layer should:

- produce mock processing states using the shared lifecycle model
- keep upload responses limited to ingestion state
- return deterministic OCR and extraction responses
- return stable dashboard counts
- avoid production persistence and external provider coupling

## 9. Cross-Cutting Concerns

### 9.1 Logging

Serilog should capture request and use case execution details.

### 9.2 Error Handling

Unhandled exceptions should be normalized into predictable application responses.

### 9.3 Correlation

Correlation identifiers should flow from the API boundary into the application layer.

## 10. Future Application Expansion

After the POC, this layer can expand into:

- ingestion orchestration
- workflow decisions
- review actions
- extraction orchestration
- integration export orchestration
- audit and reporting use cases

## 11. Success Criteria

- use cases are isolated and testable
- handlers remain simple and maintainable
- validation is centralized
- the POC can be implemented without creating architectural debt at the application boundary
