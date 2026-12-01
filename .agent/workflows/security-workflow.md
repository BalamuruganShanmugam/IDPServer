# SECURITY WORKFLOW
## Bold IDP Server Enterprise Security Assessment & Remediation Workflow

---

# Purpose

The Security Workflow governs:

```text
Security Assessments

Vulnerability Remediation

Compliance Verification

Penetration Testing

Threat Modeling

Security Enhancements

Incident Response
```

Examples:

```text
SQL Injection Vulnerability

Authorization Bypass

Data Exposure Risk

Cryptographic Weakness

Authentication Issue

Access Control Violation
```

---

# Workflow

```text
Security Concern
↓
requirements-analyst
↓
security-auditor
↓
implementer / api-implementer
↓
test-engineer
↓
reviewer
↓
security-auditor (verification)
↓
Remediation Complete
```

---

# Agent Responsibilities

## requirements-analyst

Generate:

```text
Threat Assessment

Impact Analysis

Risk Scoring

Remediation Scope

Compliance Implications
```

Validate Against:

```text
OWASP Top 10

CWE Registry

Compliance Requirements

Regulatory Standards
```

---

## security-auditor (Initial)

Assess:

```text
Threat Details

Attack Vectors

Blast Radius

Exploitability

Business Impact
```

Generate:

```text
Security Assessment

Remediation Guidance

Compliance Requirements
```

---

## implementer / api-implementer

Generate:

```text
Security Fix

Code Review

Evidence Report

Compliance Report
```

Validate Against:

```text
OWASP Prevention Standards

CWE Prevention Guidance

Security Best Practices

Compliance Requirements
```

Include:

```text
Input Validation
Authorization Checks
Data Protection
Cryptographic Implementation
Secure Coding Patterns
Error Handling (no information leakage)
Logging (security events)
```

---

## test-engineer

Generate:

```text
Security Test Report

Vulnerability Verification

Attack Vector Testing

Exploit Prevention Confirmation
```

Test For:

```text
Vulnerability Fixed
Prevention Effective
No Regression
Edge Cases Handled
```

---

## reviewer

Validate:

```text
Security Implementation

Architecture Compliance

Governance Compliance

Code Quality

Documentation
```

---

## security-auditor (Verification)

Verify:

```text
Vulnerability Remediated

Prevention Effective

Compliance Achieved

No Residual Risk

Proper Implementation
```

---

# Security Assessment Scope

### Web Application Security

```text
OWASP Top 10
✓ Injection
✓ Authentication
✓ Sensitive Data
✓ XML External Entities
✓ Broken Access Control
✓ Security Misconfiguration
✓ Cross-Site Scripting (XSS)
✓ Insecure Deserialization
✓ Using Components with Known Vulnerabilities
✓ Insufficient Logging and Monitoring
```

### API Security

```text
✓ API Authentication
✓ API Authorization
✓ API Input Validation
✓ Rate Limiting
✓ CORS Configuration
✓ HTTPS Enforcement
✓ Error Handling
✓ Logging
```

### Data Security

```text
✓ Data Encryption (at rest)
✓ Data Encryption (in transit)
✓ PII Protection
✓ Access Control
✓ Audit Trail
✓ Data Retention
```

### Infrastructure Security

```text
✓ Database Security
✓ Secret Management
✓ Network Security
✓ TLS Configuration
✓ Certificate Management
```

---

# Deliverables

Generate:

```text
Security Assessment

Threat Model

Remediation Plan

Security Fix

Security Test Report

Compliance Report

Security Approval
```

Artifacts:

```text
.agent/evidence/security/<ISSUE>-SECURITY-ASSESSMENT.md
.agent/evidence/security/<ISSUE>-REMEDIATION-PLAN.md
.agent/evidence/security/<ISSUE>-TEST-REPORT.md
```

---

# Stop Conditions

```text
Critical Vulnerability Not Remediated

Compliance Violation Persists

Residual Risk

Inadequate Test Coverage

Architecture Violation
```

---

# Success Criteria

✅ Vulnerability Identified

✅ Threat Model Documented

✅ Remediation Plan Approved

✅ Fix Implemented

✅ Security Tests Passing

✅ Vulnerability Verified Fixed

✅ No Residual Risk

✅ Compliance Achieved

✅ Documentation Complete

✅ Security Approval Granted

✅ Ready For Merge

✅ Ready For Production
