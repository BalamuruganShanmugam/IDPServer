# S005R Risk Register

| ID | Category | Risk | Sev | Impact | Mitigation | Validation |
|---|---|---|---|---|---|---|
| R1 | Architecture | ~~Vendor `DetectDocumentType` unavailable~~ **Retired by R1**; replaced by dependency on the Normalized Extraction Result mapping quality | Med | Weak mapping starves the rule engine | Adapter mapper tests on real provider JSON samples | WP001A |
| R2 | Lifecycle | Migrating ~12 direct status writers changes behaviour (e.g. retry, re-process, reconciliation) | High | Regressions in S-00DS flows | Transition table mirrors current flows; migrate writer by writer; keep unit tests green per commit | Transition matrix test + existing 480 tests |
| R3 | Lifecycle | Metadata guard throws for documents without metadata (legacy data, tests) | High | Failures in reconciliation paths | Guard applies only to new transitions into Ready/ReviewRequired/Completed; backfill first-run for legacy; reconciliation sets metadata via resolver before transition | Backfill + reconciliation tests |
| R4 | Data integrity | Client behaviour change: `PDFDocument` placeholder replaced by real values | Med | UI filters on old values break | Document in spec §10; coordinate client | Contract test |
| R5 | Data integrity | `Review.SchemaName` snapshot can drift after override | Med | Queue shows stale schema | Update review snapshot in override handler | Override integration test |
| R6 | Performance | Per-page join document↔review if snapshot rejected | Low | Slow queue | Snapshot chosen; no join | Queue test |
| R7 | Performance | Classification adds cost per document | Low | Latency | One call, O(1) resolver | Call-count test |
| R8 | Migration | EF Core absent; logical schema may not match later model | Low | Rework | Additive nullable columns, documented in spec §9 | Review at EF introduction |
| R9 | Backfill | Re-run changes valid records | Med | Data corruption | Select only missing; zero-write second run test | Idempotency test |
| R10 | Backfill | Provider re-run on stored content slow/unavailable | Med | Stalled startup | Batch limit, per-doc try/catch, stored data first, Unknown fallback, flag | Failure-isolation test |
| R11 | Architecture | Duplicate `ResolveDocumentType` helpers remain and diverge | Med | Placeholder leakage | Delete read-path fallbacks in WP002/WP007; architecture rule | Grep + arch test |
| R12 | Lifecycle | D5 (Ready→Completed trigger) undecided | Med | Ready accumulates | Follow spec default; raise as follow-up | Decision log |
| R13 | Architecture | Provider JSON shape drift breaks the Normalized Extraction mapping | Med | Misclassification to Unknown | Adapter-only mapping, sample-based tests, empty-model fallback | WP001A |
| R14 | Architecture | Normalized model too narrow or too wide for future consumers | Med | Redesign | Canonical five members only, additive evolution | WP001A |
| R15 | Quality | Rule-based engine accuracy/confidence calibration (threshold D6) | Med | Wrong or Unknown types | Deterministic rules, tunable `MinConfidence`, labelled sample tests, manual override | WP001B |
| R16 | Architecture | Schema Match Engine / Resolver interfaces over-built before registry exists | Low | Debt | Two thin interfaces, static implementations only, no runtime features | WP003 |
| R17 | Lifecycle | Pipeline reorder (classification after extraction) alters history order and stage telemetry | Med | Consistency validator failures | Update validator and tests in WP001/WP006 together | WP001, WP006 |
| R18 | Architecture | Package model drifts into a runtime registry (scope creep) | Med | Out-of-scope runtime | Contracts, pure factory/validator, static library only; architecture test forbids package controllers/persistence | WP001C |
| R19 | Architecture | `SchemaVersion` vs `PackageVersion` confusion (D8) | Med | Wrong version persisted/compared | Documented meaning; only SchemaVersion on documents; value-rule tests | WP001C, WP001I |
| R20 | Quality | Weak/generic default keywords (tax, tin, return, total, account, statement) cause false positives | Med | Misclassification | Weighted keywords, whole-word match, lone weak term cannot pass threshold, labelled sample tests | WP001E, WP001K |
| R21 | Architecture | Mapping/test/schema definitions disagree (dangling field references) | Med | Broken packages | Cross-reference checks in validator; library passes validator in tests | WP001F, WP001G, WP001J |
| R22 | Governance | Placeholder ERP mappings/tests mistaken for production-ready | Med | Wrong ERP posting later | `placeholder: true` flag, README known-limitations, D9 content review before any execution spec | WP001K |
| R23 | Security | Import attack surface: path traversal, oversized/deep JSON, catastrophic regex (OWASP injection/DoS) | High | DoS or unsafe file handling | Pure in-memory validator, limits, regex timeout, no execution, imported never `System` | WP001J |
| R24 | Governance | System template modification rights not enforceable without package API | Low | Unauthorised change later | Library immutable now; admin-only rule recorded in FR-7O/FR-7N for the future API | spec review |
| R25 | Architecture | Dual sources (code mapping vs library) re-appear | Med | Drift | Resolver/engine read library; equality test; architecture test forbids literals | WP001K, WP003 |
