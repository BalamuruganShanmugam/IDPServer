# S005R Enterprise Lifecycle Enhancement
## Ready State Completion, Review Escalation, and Configurable Auto-Completion

### Objective
Implement an enterprise-grade lifecycle workflow that eliminates the current lifecycle dead-end for documents in the Ready state while maintaining strict auditability, authorization, workflow governance, and future integration extensibility.

The implementation must support:
- Straight Through Processing (STP)
- Human Review Escalation
- Explicit Completion Workflow
- Configurable Auto-Completion
- Full Audit Trail
- Server-Driven Actions
- Future ERP Integration Hooks
- Contract-Based Lifecycle Enforcement

This implementation becomes the authoritative workflow model for all document processing.

### Final Approved Lifecycle
#### Existing
```
Processing
├─ Ready
├─ ReviewRequired
└─ Failed

ReviewRequired
├─ Completed
├─ Processing
└─ Failed

Completed
└─ Archived
```

#### Target Lifecycle
```
Processing
├─ Ready
├─ ReviewRequired
└─ Failed

Ready
├─ Completed
├─ ReviewRequired
└─ Failed

ReviewRequired
├─ Completed
├─ Processing
└─ Failed

Completed
└─ Archived
```

### Final Approved Decisions
#### Decision 1
Ready documents must support explicit completion.
```
Ready → Completed
```
via API.

#### Decision 2
Ready documents must support manual review escalation.
```
Ready → ReviewRequired
```
via API.

#### Decision 3
Auto-completion shall be supported through configuration.
Default:
```json
{
  "AutoCompleteReadyDocuments": false
}
```

Behavior:
```
Disabled
--------
Ready waits for explicit Complete action.

Enabled
-------
Ready
↓
Completion Pipeline
↓
Completed
```

#### Decision 4
Server is the only workflow authority.
The client must never infer:
- Lifecycle transitions
- Available actions
- Permissions
- Review eligibility

#### Decision 5
All available actions must be returned by the server.
Example:
```json
{
  "status": "Ready",
  "allowedActions": [
    "Complete",
    "RequestReview"
  ]
}
```

### Implementation Requirements
#### WP-LF-01: Update Lifecycle Rules
Extend lifecycle contract.
Add:
```
Ready → Completed
Ready → ReviewRequired
```

Update:
- `DocumentLifecycleRules`
- `DocumentStateMachine`
- `DocumentLifecycleValidator`

Validation must reject any transition not explicitly allowed.
Return HTTP 409 Conflict for invalid transitions.

#### WP-LF-02: Complete Document API
Create endpoint: `POST /api/documents/{documentId}/complete`

Implement:
- `CompleteDocumentCommand`
- `CompleteDocumentCommandHandler`

Validation:
```
Document exists
Status == Ready
Permission granted
Not archived
```

Transition:
```
Ready → Completed
```

#### WP-LF-03: Completion Pipeline
Introduce reusable completion orchestration.
Create: `IDocumentCompletionPipeline`

Purpose:
- ERP Posting
- Business Validation
- Webhook Invocation
- Future SAP Integration
- Future Oracle Integration
- Future Dynamics Integration

Flow:
```
Ready
↓
Completion Pipeline
↓
Completed
```

Manual and automatic completion must use the same pipeline.
No duplicate logic permitted.

#### WP-LF-04: Request Review API
Create endpoint: `POST /api/documents/{documentId}/request-review`

Request:
```json
{
  "reason": "Manual review required"
}
```

Implement:
- `RequestDocumentReviewCommand`
- `RequestDocumentReviewCommandHandler`

Validation:
```
Document exists
Status == Ready
Reason populated
Permission granted
```

Transition:
```
Ready → ReviewRequired
```

#### WP-LF-05: Review Workspace Creation
Upon successful review request:
Create:
- Review Instance
- Review Workspace
- Review Queue Entry
- Review Assignment
- Review Timeline Entry

Reuse existing review domain.
Must prevent duplicate review creation.
Validation:
```
One active review per document
```

#### WP-LF-06: Workflow Permissions
Add new permission: `Document.Complete`
Use existing: `Review.Manage`, `Review.Approve`, `Document.Archive`

Authorization mapping:
| Action | Permission |
|--------|------------|
| Complete | Document.Complete |
| RequestReview | Review.Manage |
| ApproveReview | Review.Approve |
| Archive | Document.Archive |

#### WP-LF-07: AllowedActions Infrastructure
Implement centralized action provider.
Create: `IDocumentAllowedActionResolver`

Determine actions using:
- Current State
- Permissions
- Business Rules

Example:
```
Ready
[
  "Complete",
  "RequestReview"
]

ReviewRequired
[
  "ApproveReview",
  "RejectReview"
]

Completed
[
  "Archive"
]
```

#### WP-LF-08: API Contract Enhancements
All document DTOs must include:
```csharp
List<string> AllowedActions
```

Example:
```json
{
  "id": "...",
  "status": "Ready",
  "allowedActions": [
    "Complete",
    "RequestReview"
  ]
}
```

Apply to:
- Document Details
- Document List
- Document Search
- Document Queue APIs

#### WP-LF-09: Audit Trail
Create audit events.

Completion:
```
DocumentCompleted
```

Review Request:
```
DocumentReviewRequested
```

Capture:
- DocumentId
- DocumentName
- PreviousStatus
- NewStatus
- UserId
- Timestamp
- Reason
- CorrelationId

Events must be immutable.

#### WP-LF-10: Timeline Events
Generate timeline entries for:
- Ready → Completed
- Ready → ReviewRequired
- Review Approved
- Review Rejected
- Review Returned To Processing

Timeline data must come exclusively from server.

#### WP-LF-11: Domain Events
Publish:
- `DocumentCompletedEvent`
- `DocumentReviewRequestedEvent`

Register in:
- EventBus
- Outbox Pattern
- Integration Publisher

Support future external subscribers.

#### WP-LF-12: Auto-Completion Configuration
Create: `DocumentLifecycleOptions`

Configuration:
```json
{
  "Lifecycle": {
    "AutoCompleteReadyDocuments": false
  }
}
```

Behavior:
| Value | Behavior |
|-------|----------|
| False | Ready awaits completion request |
| True | Processing → Ready → Completion Pipeline → Completed |

Must use same:
- Validation
- Authorization Context
- Audit
- Events
- Timeline
- Completion Pipeline

No special path implementation.

#### WP-LF-13: Processing Completion Hook
When processing finishes successfully:
- Extraction Success
- Classification Success
- Validation Success
- Business Rules Success

Document enters: Ready

Then evaluate: `AutoCompleteReadyDocuments`

If enabled: Initiate Completion Pipeline
Otherwise: Remain Ready

#### WP-LF-14: Repository Layer Enhancements
Update repositories and projections.
Expose:
- Status
- AllowedActions
- ReviewStatus
- ReviewId
- LastTransitionDate

Optimize queries.
Avoid N+1 loading issues.

#### WP-LF-15: OpenAPI and Swagger
Add:
- `POST /api/documents/{id}/complete`
- `POST /api/documents/{id}/request-review`

Update:
- Swagger
- Contracts
- Api Version Specs
- Examples

#### WP-LF-16: Validation Coverage
Create tests for:

Lifecycle:
- Ready → Completed
- Ready → ReviewRequired
- ReviewRequired → Completed
- ReviewRequired → Processing

Invalid Transitions:
- Completed → ReviewRequired
- Archived → Ready
- Failed → Completed

Authorization:
- Missing Document.Complete
- Missing Review.Manage

Review Creation:
- Single active review
- No duplicates

Auto Completion:
- Enabled
- Disabled
- Pipeline Failure
- Recovery

#### WP-LF-17: Architecture Validation
Verify:
- State Machine Enforced
- No Hardcoded UI Logic
- Server Owns Workflow
- AllowedActions Always Generated
- Audit Events Generated
- Timeline Events Generated
- Outbox Events Generated
- Permissions Enforced
- Completion Pipeline Reused

### Definition of Done
✅ Ready no longer becomes a terminal state
✅ Complete API implemented
✅ RequestReview API implemented
✅ Ready → ReviewRequired supported
✅ Configurable AutoComplete implemented
✅ AutoComplete disabled by default
✅ Shared Completion Pipeline implemented
✅ AllowedActions returned by all document APIs
✅ Review records automatically created
✅ Duplicate review prevention implemented
✅ Full audit trail generated
✅ Timeline events generated
✅ Domain events generated
✅ Authorization enforced
✅ OpenAPI updated
✅ Unit tests passing
✅ Integration tests passing
✅ Architecture tests passing
✅ Production-ready enterprise lifecycle achieved