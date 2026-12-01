# S005R Schema Package Foundation Gap Assessment (Refinement R2)

Produced before any spec, planning or work package edit. Documentation only; no code or runtime change.

Inputs reviewed: `spec.md` (post-R1), `planning.md`, `workpackages/*`, `architecture-impact-assessment.md`, and the refinement brief describing the client Schema Catalog / Schema Package Workspace. **The client Schema Management Specification is not present in this repository** (search for "schema package"/"Schema Catalog" returned no match); client alignment is therefore assessed against the brief and recorded as assumption A-R2-1.

## 1. Ownership analysis
| Concern | Owner | Today | Gap |
|---|---|---|---|
| Package generation, template generation, validation, versioning, persistence, execution | Server | none | No package model, factory, validator or library |
| Rendering, editing, import/export UX, administration UX | Client | n/a | None server-side; server must return complete package definitions so the client never fabricates structure |
| Classification keywords/threshold | Today hard-coded inside the rule-based engine (WP001B) | duplicated knowledge | Must come from one source (ClassifierDefinition) |
| Document type -> schema name mapping | Static resolver (WP003) | second copy of System package identity | Must be derived from the System Package Library |

## 2. Gaps
| ID | Gap | Impact | Resolution in R2 |
|---|---|---|---|
| P1 | No `SchemaPackage` aggregate, `PackageId`, `PackageVersion` | Schema Administration has nothing to administer | FR-7B, FR-7M contracts (WP001C) |
| P2 | No Schema, Classifier, Mapping, Test, Documentation definition contracts | Client cannot render or edit; registry would need redesign | FR-7D..FR-7H (WP001D) |
| P3 | No system package library; default fields/keywords/thresholds undefined | Resolver and engine would invent defaults | FR-7C, FR-7O (WP001K) |
| P4 | No package factory | Client would generate structure | FR-7I, FR-7J (WP001I) |
| P5 | No import validation rules | Unsafe or malformed packages | FR-7L (WP001J) |
| P6 | Two sources of truth risk: resolver mapping, engine rules and library | Drift, duplicate responsibility | Library is the single source; resolver and engine consume it (see 3) |
| P7 | Threshold conflict: D6 global 0.5 vs package default 0.70 | Ambiguous Unknown behaviour | Two-level rule in FR-7E (D7) |
| P8 | `SchemaVersion` vs `PackageVersion` undefined | Version confusion in persistence and history | FR-7M defines both (D8) |
| P9 | No governance for who may change system templates; no tenant story | Security / access-control gap | FR-7O governance contract, tenant-scoped future sources (D9) |
| P10 | Package events/API not reserved | Later breaking changes | FR-7N and event reservations |
| P11 | Several default keywords are weak or ambiguous (`tax`, `tin`, `return`, `total`, `account`, `statement`) | False-positive classification | Whole-word, case-insensitive matching; weak keywords carry lower weight; calibration is a WP001B/WP001K test concern |
| P12 | Zip/JSON import attack surface (path traversal, oversized or deeply nested JSON) | Security (OWASP) | Safety rules in FR-7L |

## 3. Conflicts and architecture debt
1. **Execution wording.** The brief says "Server Executes" and also forbids package execution runtime. Resolved: S005R defines contracts, a pure in-memory factory, pure validator and a static library. Mapping/test execution, registry loading and persistence of packages are future specs.
2. **Single source of truth.** Without correction, FR-6 table, engine keyword rules and library would be three copies. R2 makes the System Package Library authoritative; `ISchemaResolver` (static) and the rule-based engine read it. Impact: WP001K precedes WP001B and WP003 in the order.
3. **Persistence.** "Server persists" packages, but no persistence layer exists (in-memory, no EF Core). Resolved: logical model only (spec §9); the system library is immutable code-defined data; mutable package storage is a future spec.
4. **Vendor lock-in:** none introduced; package contracts contain no provider types.
5. **CQRS:** factory, validator and library are command-side/pure; no query handler calls them. A future package query API reads persisted packages only.

## 4. Future alignment
| Future | Alignment |
|---|---|
| Schema Registry | Replaces the library behind `ISchemaPackageSource` with persisted, versioned packages; `SchemaMetadata` unchanged |
| Validation rules / review rules | Added as new optional definition parts of the package (additive), never fields on the existing contracts |
| Dynamic forms | Render from `SchemaDefinition` display order and types |
| Workflow routing | Reads persisted classification and schema metadata |
| AI classification | Uses `ClassifierDefinition` LLM escalation settings (contract-only now) |
| Marketplace/Git | `SchemaSource` and `PackageMetadata.Source` reserved values |

## 5. Verdict
Gaps P1-P12 are all addressable at contract level without runtime registry. Proceed with spec refinement R2. Recommended work package impact: see `work-package-impact-report.md` section R2.
