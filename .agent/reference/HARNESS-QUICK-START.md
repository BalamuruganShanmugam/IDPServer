# HARNESS QUICK START GUIDE
## Bold IDP Server — Enterprise Autonomous Framework

---

## ⚡ 30-SECOND OVERVIEW

The Bold IDP Server now has a complete **Enterprise Autonomous Harness Framework** enabling:

- 🤖 **Autonomous Workflows** — Feature, bug fix, specification, validation
- 📋 **Automated Planning** — Task planner generates implementation plans
- 🔐 **Governance Enforcement** — 9 runtime gates validate all work
- 📊 **Evidence Tracking** — 7 categories collect compliance artifacts
- 🔄 **Autonomous Recovery** — Resume capability with failure recovery
- 📈 **Enterprise Maturity** — Level 4.6/5 (Enterprise Grade)

---

## 🚀 GETTING STARTED

### For Developers

1. **Read Architecture**
   ```
   .agent/governance/SERVER-ARCHITECTURE-GUIDELINES.md
   ```
   Understanding: Clean Architecture, CQRS, DDD, EF Core, Events

2. **Read Implementation Standards**
   ```
   .agent/governance/CQRS-STANDARDS.md
   .agent/governance/EFCORE-STANDARDS.md
   .agent/governance/EVENT-DRIVEN-STANDARDS.md
   .agent/governance/API-STANDARDS.md
   ```

3. **Start Implementation Workflow**
   ```
   .agent/workflows/feature-workflow.md
   ```

### For Architects

1. **Review Readiness**
   ```
   .agent/SERVER-HARNESS-BOOTSTRAP-READINESS-ASSESSMENT.md
   ```

2. **Check Governance**
   ```
   .agent/governance/
   ```

3. **Review Control Plane**
   ```
   .agent/control-plane/
   ```

### For Managers

1. **Check Enterprise Status**
   ```
   .agent/BOOTSTRAP-COMPLETION-SUMMARY.md
   ```

2. **Monitor Evidence**
   ```
   .agent/evidence/
   ```

3. **Track Metrics**
   ```
   .agent/runtime/EXECUTION-HISTORY.yaml
   ```

---

## 🎯 KEY DIRECTORIES

### Documentation

| Directory | Purpose |
|-----------|---------|
| `.agent/governance/` | 12+ standards docs |
| `.agent/control-plane/` | 9 runtime gates |
| `.agent/agents/` | 11 agent definitions |
| `.agent/workflows/` | 4 workflow definitions |

### Operations

| Directory | Purpose |
|-----------|---------|
| `.agent/runtime/` | State management |
| `.agent/plans/` | Implementation plans |
| `.agent/evidence/` | Compliance artifacts |
| `.agent/quality/` | QA frameworks |

---

## 📚 ESSENTIAL DOCUMENTS

### Architecture & Standards (READ FIRST)

1. **SERVER-ARCHITECTURE-GUIDELINES.md** (10 min read)
   - Clean Architecture layering
   - Unidirectional dependencies
   - Module ownership

2. **CQRS-STANDARDS.md** (10 min read)
   - Command handlers
   - Query handlers
   - MediatR registration

3. **EFCORE-STANDARDS.md** (10 min read)
   - Async-only patterns
   - Query filters
   - Multi-tenancy

4. **EVENT-DRIVEN-STANDARDS.md** (10 min read)
   - Domain events
   - Outbox pattern
   - Background jobs

5. **API-STANDARDS.md** (10 min read)
   - REST design
   - OpenAPI compliance
   - Error handling

### Governance & Rules (READ SECOND)

6. **HARNESS-AGENT-RULES.md** (mandatory)
   - Required agent startup sequence
   - Gate enforcement
   - Compliance requirements

7. **AGENT-MANIFEST.md**
   - Agent registry
   - Entry/exit criteria
   - Responsibility mapping

### Operations & Planning (REFERENCE)

8. **feature-workflow.md**
   - Feature development process
   - Agent responsibilities
   - Gates and validation

9. **SERVER-HARNESS-BOOTSTRAP-READINESS-ASSESSMENT.md**
   - Framework readiness
   - Component status
   - Enterprise maturity

---

## 🔍 QUICK REFERENCE

### Clean Architecture Layers

```
API Layer (Controllers)
    ↓
Application Layer (Commands/Queries via MediatR)
    ↓
Domain Layer (Entities, Value Objects, Domain Events)
    ↓
Infrastructure Layer (EF Core, Repositories)
    ↓
Shared Kernel (Common types)

✅ Dependencies flow DOWN only (unidirectional)
✅ Never call Infrastructure from Domain
✅ Never call Domain directly from API
```

### CQRS Pattern

```
Command (Modify State)
  ↓
  1. Validate via FluentValidation
  2. Load aggregate via Repository
  3. Invoke domain method
  4. Persist via SaveChangesAsync
  5. Record domain events to outbox
  6. Return result

Query (Retrieve Data - NO side effects)
  ↓
  1. Build IQueryable
  2. Apply filters/sorting
  3. Execute via ToListAsync
  4. Project to DTO
  5. Return immediately
```

### Multi-Tenancy

```
✅ TenantId in all aggregates
✅ Query filter at DbContext level
✅ ViewerContextResolver extracts from claims
✅ Tenant propagated to all commands/queries
❌ Never allow cross-tenant access
```

### Domain Events

```
Create Aggregate → AddDomainEvent() → SaveChangesAsync()
                                           ↓
                                    Record to Outbox
                                           ↓
                                    Background Job
                                           ↓
                                    Publish Event
                                           ↓
                                    Event Handler
```

### API Response

```
✅ 200 OK — GET succeeded
✅ 201 Created — POST succeeded (include Location header)
✅ 204 No Content — DELETE succeeded (no body)
❌ 400 Bad Request — Invalid input
❌ 404 Not Found — Resource missing
❌ 422 Unprocessable — Validation error
❌ 500 Server Error — Unexpected failure
```

---

## 🛠️ COMMON TASKS

### Create a New Feature

1. **Understand Requirement**
   - Document business value
   - Identify boundary context

2. **Write Specification**
   - Use template: `.agent/templates/spec.md`
   - Include XML documentation requirements

3. **Get Specification Approved**
   - Route through spec-writer agent
   - Validate with governance

4. **Generate Implementation Plan**
   - Task planner reads specification
   - Creates `<FEATURE>-IMPLEMENTATION-PLAN.md`

5. **Implement Feature**
   - Follow SERVER-ARCHITECTURE-GUIDELINES.md
   - Create Command/Query handlers
   - Add domain logic
   - Write tests

6. **Code Review**
   - Reviewer checks gates
   - Validates architecture
   - Checks documentation

7. **Merge & Deploy**
   - Evidence collected
   - Compliance verified

### Add a New Query

1. Create Query class in `Application/Queries/`
   ```csharp
   public class GetDocumentsQuery : IRequest<PaginatedList<DocumentDto>>
   {
       public required string TenantId { get; init; }
       public int Page { get; init; } = 1;
       public int PageSize { get; init; } = 20;
   }
   ```

2. Create QueryHandler
   ```csharp
   public class GetDocumentsQueryHandler : IRequestHandler<GetDocumentsQuery, PaginatedList<DocumentDto>>
   {
       public async Task<PaginatedList<DocumentDto>> Handle(GetDocumentsQuery request, CancellationToken cancellationToken)
       {
           // Implement query logic (no state changes)
           var query = _repository.AsQueryable()
               .Where(d => d.TenantId == TenantId.Parse(request.TenantId));
           
           // Pagination, filtering, projections
           
           return result;
       }
   }
   ```

3. Add to Controller
   ```csharp
   [HttpGet]
   public async Task<ActionResult<PaginatedList<DocumentDto>>> GetDocuments(
       [FromQuery] int page = 1,
       CancellationToken cancellationToken = default)
   {
       var query = new GetDocumentsQuery { TenantId = context.TenantId, Page = page };
       var result = await _mediator.Send(query, cancellationToken);
       return Ok(result);
   }
   ```

### Add a New Command

1. Create Command class
2. Create CommandValidator (FluentValidation)
3. Create CommandHandler
4. Add Domain Logic to Aggregate
5. Record Domain Event
6. Add Controller Action
7. Write Tests

---

## 🎓 LEARNING PATH

### Beginner (1-2 weeks)

- [ ] Read SERVER-ARCHITECTURE-GUIDELINES.md
- [ ] Read CQRS-STANDARDS.md
- [ ] Read one existing handler implementation
- [ ] Complete a simple feature

### Intermediate (2-4 weeks)

- [ ] Read EFCORE-STANDARDS.md
- [ ] Read EVENT-DRIVEN-STANDARDS.md
- [ ] Implement feature with domain events
- [ ] Add background job handler

### Advanced (4+ weeks)

- [ ] Read API-STANDARDS.md
- [ ] Contribute to API versioning
- [ ] Enhance validation pipeline
- [ ] Mentor other developers

---

## ✅ VALIDATION CHECKLIST

Before committing code, verify:

### Architecture Gate ✅

- [ ] No inner layer depends on outer layer
- [ ] All domain logic in Domain layer
- [ ] All CQRS handlers delegate to domain
- [ ] All EF Core in Infrastructure layer

### CQRS Gate ✅

- [ ] Commands and queries segregated
- [ ] Queries return DTOs
- [ ] Command handlers modify state
- [ ] Query handlers don't modify state

### DDD Gate ✅

- [ ] Business rules in aggregates
- [ ] Aggregates enforce invariants
- [ ] Value objects immutable
- [ ] Domain events for state changes

### EF Core Gate ✅

- [ ] All queries async
- [ ] Cancellation tokens included
- [ ] No lazy loading
- [ ] No sync-over-async

### Event-Driven Gate ✅

- [ ] Domain events for state changes
- [ ] Events recorded in outbox
- [ ] Background job publishes events
- [ ] Event handlers stateless

### API Gate ✅

- [ ] XML documentation present
- [ ] ProducesResponseType attributes
- [ ] ProblemDetails for errors
- [ ] OpenAPI compliant

### Documentation Gate ✅

- [ ] XML comments on all public types
- [ ] Properties documented
- [ ] Parameters documented
- [ ] Returns documented

---

## 🔐 SECURITY CHECKLIST

- [ ] No PII in logs
- [ ] Tenant filtering enforced
- [ ] Role-based access control
- [ ] Authorization checks in handlers
- [ ] No SQL injection
- [ ] Input validation on all endpoints
- [ ] CORS configured properly

---

## 📞 SUPPORT & CONTACT

### Documentation

- **Architecture Questions** → SERVER-ARCHITECTURE-GUIDELINES.md
- **CQRS Questions** → CQRS-STANDARDS.md
- **Database Questions** → EFCORE-STANDARDS.md
- **Event Questions** → EVENT-DRIVEN-STANDARDS.md
- **API Questions** → API-STANDARDS.md

### Workflow

- **Feature Development** → .agent/workflows/feature-workflow.md
- **Bug Fixes** → .agent/workflows/bugfix-workflow.md
- **Specifications** → .agent/workflows/specification-workflow.md

### Reference

- **All Standards** → .agent/governance/
- **All Agents** → .agent/agents/
- **All Workflows** → .agent/workflows/
- **All Templates** → .agent/templates/

---

## 🎯 SUMMARY

**The Bold IDP Server is now ready for:**

✅ Autonomous feature development  
✅ Continuous governance enforcement  
✅ Enterprise-grade compliance  
✅ Scalable multi-tenant operations  
✅ Event-driven architecture  
✅ CQRS-based command handling  
✅ DDD principles throughout  
✅ Complete auditability  

**Start with**: `SERVER-ARCHITECTURE-GUIDELINES.md`  
**Then read**: `CQRS-STANDARDS.md`  
**Finally implement**: Your first feature following `feature-workflow.md`

---

## 🚀 YOU'RE READY!

The harness is fully operational. Begin your first autonomous workflow with confidence.

**Welcome to Enterprise-Grade Development.**
