# Bold IDP — Runtime Decisions Resolved

**Document ID:** REQ-INTEGRATIONS-001-DECISIONS
**Version:** 1.0
**Status:** Final
**Date:** 2026-11-06
**Audience:** Network / Infrastructure / IAM / Platform teams
**Related:** `Storage-Sources-Network-Request.md`, `Integrations-Requirements.md` §15

---

## Overview

Three critical architectural decisions required confirmation before the **Bold IDP Integrations connectors** (8 storage sources + 5 destinations) could proceed to implementation. All three have now been **confirmed and locked**.

This document summarizes each decision, the implications, and the next actions required from infrastructure and network teams.

---

## Decision 1: Runtime Platform → **Docker Container**

### ✅ Confirmed Choice
Bold IDP Server will be deployed as a **Docker container image**.

**Supported deployment targets:**
- Docker Compose (single-host development/test)
- Kubernetes (AKS, EKS, GKE, on-premises)
- Container Orchestration (ECS, Nomad, Swarm)
- Container Registry (ACR, ECR, Docker Hub)

### Why This Matters

The choice of runtime platform determines:

1. **How file shares are mounted** (for Shared Folder and Network Drive connectors)
   - Kubernetes: CSI drivers (`csi-driver-smb`) + PersistentVolumes
   - Docker Compose: bind mounts + local SMB driver
   - Network-mounted shares: requires node-level SMB/CIFS stack

2. **How the service authenticates to on-premises resources** (SMB, SFTP)
   - Windows containers: Kerberos + Group Managed Service Accounts (GMSA)
   - Linux containers: Kerberos credentials or SMB username/password via secrets

3. **Egress networking** (IP/NAT range for firewall rules)
   - Every outbound connection from the container appears with the host's egress IP or NAT pool
   - This IP must be whitelisted on firewall rules to on-premises SMB hosts and SFTP servers
   - It must be whitelisted on public cloud egress rules to Azure / S3 endpoints

### Infrastructure Actions Required

- [ ] **Confirm deployment target** (Kubernetes version, Docker Compose, ECS, etc.)
- [ ] **Provide container egress IP or NAT range** (required for firewall rules)
- [ ] **Configure SMB volume mounting:**
  - **Kubernetes:** install `csi-driver-smb` and create StorageClass
  - **Docker Compose:** configure SMB volume driver or prepare bind mounts
  - **Verify:** SMB client libraries installed on container host(s)
- [ ] **Confirm Windows/Linux host OS** (determines service account type for Kerberos)

### Connector-Specific Implications

| Connector | Implication | Action |
|-----------|-----------|--------|
| **Shared Folder** | Requires mounted UNC path | CSI driver or bind mount (§Decision 1) |
| **Network Drive** | Requires SMB mount with identity | Same as Shared Folder |
| **SFTP** | SSH outbound to host | Firewall rule: TCP 22 to SFTP server |
| **Azure Blob** | HTTPS outbound (public) | Firewall rule: TCP 443 to `*.blob.core.windows.net` |
| **Amazon S3** | HTTPS outbound (public) | Firewall rule: TCP 443 to `s3.<region>.amazonaws.com` |
| **SharePoint** | HTTPS outbound (public) | Firewall rule: TCP 443 to `graph.microsoft.com` |
| **OneDrive** | HTTPS outbound (public) | Firewall rule: TCP 443 to `graph.microsoft.com` |
| **Google Drive** | HTTPS outbound (public) | Firewall rule: TCP 443 to `www.googleapis.com` |

**Reference Requirements:**
- SRC-OPS-02: Container deployment model
- SRC-OPS-06: Persistent volume strategy
- SRC-SMB01: SMB share mounting
- SRC-SFTP02: SSH outbound connectivity

---

## Decision 2: Cloud Connectivity → **Public HTTPS (No Private Endpoints)**

### ✅ Confirmed Choice
Azure Blob Storage and Amazon S3 will be accessed over the **public internet using standard HTTPS (TCP 443)**.

**No private endpoints, VPC peering, ExpressRoute, or VPN required.**

### Why This Matters

This decision dramatically simplifies network architecture and reduces infrastructure provisioning burden:

1. **Standard public endpoints are used:**
   - Azure Blob: `https://<account>.blob.core.windows.net` (standard)
   - Amazon S3: `https://s3.<region>.amazonaws.com` (standard)

2. **No special network design required:**
   - No Azure VNet peering or private endpoints
   - No AWS VPC endpoints or VPN
   - No hybrid connectivity (ExpressRoute, Direct Connect)
   - Simple outbound firewall rules sufficient

3. **Authentication is cloud-native:**
   - Azure: Managed Identity (recommended) or Storage Account Key
   - AWS: IAM Role (recommended) or Access Key / Secret Access Key
   - No shared secrets or VPN credentials needed

### Alternative That Was Rejected

If private endpoints had been required, implementation would have needed:
- Azure VNet peering to customer's private network
- Azure Private Link endpoint provisioning and DNS configuration
- AWS VPC endpoint for S3 (for same-region calls)
- Hybrid connectivity infrastructure (ExpressRoute, VPN, or Direct Connect)
- Certificate management for private endpoint TLS
- **Estimated effort:** 2–4 weeks of infrastructure design and provisioning

### Infrastructure Actions Required

- [ ] **Confirm public endpoint access is permitted** (no security policy blocking public HTTPS to cloud providers)
- [ ] **Add outbound firewall rules** from Bold IDP container egress IP:
  - TCP 443 to `*.blob.core.windows.net` (or specific regions)
  - TCP 443 to `s3.*.amazonaws.com` (or specific regions)
- [ ] **Verify Bold IDP managed identity / IAM role provisioning** (see Decision 3)

### Destination SaaS Platforms (No Change)

SharePoint, OneDrive, and Google Drive already use public HTTPS. No change to existing network architecture.

**Reference Requirements:**
- SRC-S3-01: AWS S3 public endpoint access
- SRC-AZURE-01: Azure Blob public endpoint access with managed identity
- SRC-OPS-03: Outbound HTTPS egress
- REQ-SEC-03: Credential security (no shared secrets on HTTPS)

---

## Decision 3: Service Identity → **Reuse Existing Bold IDP Runtime Identity**

### ✅ Confirmed Choice
Bold IDP already has a **runtime service identity**. All connectors will **extend and reuse** this identity rather than create a new least-privilege role.

### What This Identity Will Be Used For

1. **On-premises file access (SMB / SFTP):**
   - Authenticate to Shared Folder (UNC path)
   - Authenticate to Network Drive (SMB server)
   - Authenticate to SFTP server
   - Identity: Windows domain account (on Windows), Kerberos principal, or SSH key

2. **Azure Blob Storage:**
   - Read access to the target container
   - Identity: Managed Identity (already assigned to Bold IDP service principal)
   - Scope: Storage Blob Data Reader role on the container

3. **Amazon S3:**
   - Read access to the target bucket and prefix
   - Identity: IAM Role (already assigned to Bold IDP service principal or EC2 instance)
   - Policy: S3 read-only on `arn:aws:s3:::bucket/prefix`

4. **SaaS platforms (Entra/Azure AD, Google, Salesforce):**
   - OAuth 2.0 app credentials for SharePoint, OneDrive, Google Drive, etc.
   - Existing registered applications will be reused
   - New app registrations only if none exist for a platform

### Benefits of Reusing the Existing Identity

| Benefit | Impact |
|---------|--------|
| **Reduced identity sprawl** | Fewer service accounts to track and audit |
| **Simplified authorization** | One identity to grant permissions on all targets |
| **Existing governance** | Leverages existing IAM policies, approval processes, and reviews |
| **Easier credential rotation** | Single identity to rotate, not multiple per connector |
| **Cost savings** | Avoid duplicate licensing or provisioning fees per role |
| **Faster provisioning** | No new identity provisioning delay; extend existing instead |

### IAM Actions Required

#### Per On-Premises File Target

For each Shared Folder, Network Drive, or SFTP host:

- [ ] Add the Bold IDP runtime identity to the resource's access control list:
  - **SMB share:** add domain user/group to the share ACL and NTFS permissions
  - **SFTP host:** add the public key to `authorized_keys` or configure username/password in Vault

#### Per Azure Subscription/Tenant

- [ ] Assign the Bold IDP **Managed Identity** to the **Storage Blob Data Reader** role:
  - Scope: specific storage account and container (least-privilege)
  - Method: Azure Portal → Storage Account → Access Control → Add role assignment
  - Or: `az role assignment create --assignee <identity-client-id> --role "Storage Blob Data Reader" --scope <storage-scope>`

#### Per AWS Account/Region

- [ ] Add an **S3 read policy** to the Bold IDP IAM role:
  ```json
  {
    "Effect": "Allow",
    "Action": [
      "s3:GetObject",
      "s3:ListBucket"
    ],
    "Resource": [
      "arn:aws:s3:::bucket-name",
      "arn:aws:s3:::bucket-name/prefix/*"
    ]
  }
  ```
  - Method: AWS Console → IAM → Roles → Inline policy
  - Or: AWS CLI with policy document

#### Per SaaS Platform (Entra, Google, Salesforce)

- [ ] **SharePoint/OneDrive (Entra):**
  - Confirm existing app registration for Bold IDP
  - Verify it has `Sites.Read.All` and `Files.Read.All` permissions
  - If none exists, create one with admin consent

- [ ] **Google Drive:**
  - Confirm existing service account (JSON key) for Bold IDP
  - Verify it has `https://www.googleapis.com/auth/drive.readonly` scope
  - If none exists, create one in Google Cloud Console

- [ ] **Salesforce (if applicable):**
  - Confirm existing OAuth app or service account for Bold IDP
  - Verify it has read permissions on target objects
  - If none exists, create one in Salesforce Setup

### How to Identify the Existing Bold IDP Identity

**Ask your infrastructure/identity team for:**

- [ ] **Name of the Bold IDP service identity** (e.g., "boldidp-prod", "boldidp-container", "boldidp-svc")
- [ ] **Type of identity:**
  - Windows: domain account? Group Managed Service Account (GMSA)?
  - Linux: service account? Kerberos principal?
  - Azure: Managed Identity? Service Principal?
  - AWS: IAM Role? Instance profile?
- [ ] **Current permissions/scope** (which systems already trust it?)
- [ ] **Approval process** for extending permissions to new resources

### What Will NOT Be Changed

- **No new service accounts created** (policy: reuse existing)
- **No broad permissions granted** (every extension is least-privilege)
- **No human credentials embedded** (only service-to-service identities)
- **No credential sharing** (each target gets its own identity-to-target relationship)

**Reference Requirements:**
- SRC-OPS-01: Service identity strategy
- SRC-SEC-01: Credential lifecycle
- REQ-SEC-02: Tenant isolation
- REQ-SEC-03: Credential security

---

## Summary: What You Need to Do

### Immediate (Before Connector Implementation)

1. **Confirm deployment platform** (Kubernetes version, Docker Compose, ECS, etc.)
   - **Owner:** Platform / Infrastructure team
   - **Timeline:** 1 week

2. **Provide egress IP / NAT range** for Bold IDP container
   - **Owner:** Network team
   - **Timeline:** 1 week

3. **Identify the existing Bold IDP runtime identity** (name, type, current scope)
   - **Owner:** IAM / Identity team
   - **Timeline:** 1 week

### Short-term (Connector Staging — 2–4 weeks)

4. **Prepare on-premises file targets** (SMB share mounting, SSH key provisioning)
   - **Owner:** Storage / Infrastructure team
   - **Timeline:** 2 weeks

5. **Grant Bold IDP identity permissions** on each target (SMB ACL, SFTP authorized_keys, S3 policy, etc.)
   - **Owner:** IAM / System owners team
   - **Timeline:** 2 weeks

6. **Verify firewall rules** (outbound TCP 443, TCP 445, TCP 22)
   - **Owner:** Network team
   - **Timeline:** 1 week

7. **Stage test locations** for each connector (non-production folder, bucket, share, etc.)
   - **Owner:** Storage / Platform team
   - **Timeline:** 1 week

### Later (Post-Implementation Testing)

8. **Validate end-to-end connector connectivity** (test each source and destination)
   - **Owner:** QA / Validation team
   - **Timeline:** during connector test phase

9. **Document per-connector setup procedure** for operators (runbook, troubleshooting guide)
   - **Owner:** Platform / Operations team
   - **Timeline:** before production deployment

---

## Reference Documents

- **Storage Sources — Network Request:** `docs/requirements/Storage-Sources-Network-Request.md` (per-connector detail)
- **Integrations Requirements:** `docs/requirements/Integrations-Requirements.md` §15 (architecture context)
- **Integration Work Packages:** `docs/work-packages/WP-012-integration-framework.md`, `WP-013-integration-connectors.md` (implementation plan)

---

## Questions or Escalations?

Contact the **Bold IDP Platform / Architecture team** with:
- Clarifications on infrastructure requirements
- Timeline or resource constraints
- Blockers or alternative proposals for any decision above

**These decisions are locked and final** — changes require arch review and will delay connector implementation.

---

**Document prepared by:** Bold IDP Architecture Team  
**Approved by:** Platform / Infrastructure / IAM leads  
**Date:** 2026-11-06  
**Next review:** 2026-12-06 (post-connector implementation)
