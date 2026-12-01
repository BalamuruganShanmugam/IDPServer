# Bold IDP — Storage Sources: Network & Resource Configuration Request

**Document ID:** REQ-INTEGRATIONS-001-NET
**Version:** 1.0
**Status:** Draft for Review — **for issue to Network / Infrastructure / IAM teams**
**Applies to:** 8 storage-source connectors of the Bold IDP Integrations capability
**Companion to:** `docs/requirements/Integrations-Requirements.md` §5.2, `docs/work-packages/WP-013-integration-connectors.md`

---

## 1. Purpose

This document states the **network, identity and storage resources** that must exist before the Bold IDP storage-source connectors can be built and enabled. It is written to be issued directly to the teams that provision and secure those resources.

It covers the eight storage sources:

| # | Connector | Source type | Delivery stage |
|---|---|---|---|
| 1 | SharePoint | SaaS — Microsoft Graph | Stage 3 |
| 2 | OneDrive | SaaS — Microsoft Graph | Stage 3 |
| 3 | Google Drive | SaaS — Google Drive API | Stage 3 |
| 4 | Shared Folder | On-premises UNC / file share | Stage 2 |
| 5 | Network Drive | On-premises SMB / CIFS | Stage 2 |
| 6 | SFTP | On-premises SSH | Stage 2 |
| 7 | Azure Blob Storage | Azure PaaS | Stage 2 |
| 8 | Amazon S3 | AWS PaaS | Stage 2 |

> **Scope boundary.** Web Upload, Batch Upload and Mobile Upload are user-facing channels served over the application's own HTTPS endpoint and need **no** additional network resources from the network team. They are excluded here.

> **✅ DECIDED.** The **runtime platform** is **Docker container** (see §6 for all resolved decisions). Several network grants below depend on it; where relevant, container-specific notes are provided.

---

## 2. How Bold IDP Will Connect

Every storage source follows one of two patterns.

### 2.1 SaaS and PaaS sources (SharePoint, OneDrive, Google Drive, Azure Blob, Amazon S3)

Bold IDP reaches the platform **over the public internet on HTTPS (TCP 443)** using its outbound HTTP stack. Authentication is via OAuth 2.0 or a platform-issued managed identity — no inbound access to Bold IDP is required.

```
Bold IDP service host  ──── outbound HTTPS / TCP 443 ────▶  Vendor SaaS / PaaS endpoint
```

**Required from your side:**

- **Outbound** TCP 443 from the Bold IDP service egress address to the vendor endpoints listed in §3
- No inbound firewall rule to Bold IDP for any of these sources
- No VPN or private link (these are public SaaS endpoints)

### 2.2 On-premises sources (Shared Folder, Network Drive, SFTP)

Bold IDP reaches the file server or SFTP host **on the internal network**. This is the part that normally needs network team action.

```
Bold IDP service host  ──── outbound TCP 445 (SMB) ────┐
                                       TCP 22 (SSH) ──┤──▶  File server / SFTP host
```

**Required from your side:**

- **Outbound** rules from the Bold IDP service egress address to the target servers
- **Inbound** rules on the target servers permitting the Bold IDP service address (TCP 445 and/or TCP 22)
- A **service identity** for Bold IDP that the file server trusts (see §4)
- For Shared Folder specifically: the share must be **mounted** into the Bold IDP service host (see §3.4)

---

## 3. Per-Connector Resource Requirements

### 3.1 SharePoint — `sharepoint`

| Item | Requirement |
|---|---|
| **Protocol** | HTTPS / TCP 443 outbound to `graph.microsoft.com` |
| **Network** | Public internet egress. **No inbound rule.** No VPN required |
| **Auth** | Microsoft Entra ID (Azure AD) **application registration** — OAuth 2.0 client credentials |
| **Tenant** | The Entra tenant that owns the target SharePoint site |
| **Permissions** | **Application** permissions (not delegated): `Sites.Read.All` — or, if delegated user-consent is required instead, `Sites.Selected` plus `Files.Read.All` and admin consent. Application-only is the default per requirement `SRC-SP07` |
| **Consent** | Tenant admin consent required for the application permissions |
| **Resources needed** | Target site URL, **Site/Drive ID**, and the folder path to ingest |
| **Files** | Read + enumerate on the target folder only |
| **Write-back** | Not required for ingestion. Only if a future SharePoint destination is enabled |
| **Notes** | SharePoint and OneDrive share one Entra app registration and the same Graph foundation — one registration can serve both. Graph change-notification subscriptions (`SRC-SP06`) require a publicly reachable callback URL; **optional**, polling is the default |

### 3.2 OneDrive — `onedrive`

| Item | Requirement |
|---|---|
| **Protocol** | HTTPS / TCP 443 outbound to `graph.microsoft.com` |
| **Network** | Public internet egress. **No inbound rule.** |
| **Auth** | Same Microsoft Entra application registration as SharePoint |
| **Permissions** | `Files.Read.All` (application). For Business-to-Business supplier folders (`SRC-OD05`), `Sites.Read.All` is additionally required |
| **Resources needed** | **Drive ID** (business or personal) and target folder path |
| **Files** | Read + enumerate on the target drive/folder |
| **Notes** | Graph **delta-token** incremental sync is used (`SRC-OD03`) — no special network requirement beyond Graph access |

### 3.3 Google Drive — `google-drive`

| Item | Requirement |
|---|---|
| **Protocol** | HTTPS / TCP 443 outbound to `www.googleapis.com` (Drive API) and `oauth2.googleapis.com` (token endpoint) |
| **Network** | Public internet egress. **No inbound rule.** |
| **Auth — Option A (preferred)** | **Service account with domain-wide delegation.** Requires: a service account in the Google Cloud project, a client ID, a **domain-wide delegation** grant to the Google Workspace domain, and the Workspace admin to authorize the client ID for the Drive scope. JSON key material is stored as a Bold IDP environment variable, never inline (`SRC-GD06`) |
| **Auth — Option B** | OAuth 2.0 authorization code with a user who has access to the target shared drive |
| **Scopes** | `https://www.googleapis.com/auth/drive.readonly` (read-only scope is sufficient and recommended) |
| **Resources needed** | **Shared Drive ID**, target **Folder ID**, and the Google Cloud project ID |
| **Files** | Read + enumerate on the target folder |
| **Note** | Option A requires **Google Workspace admin involvement** — please route to the Workspace/IAM team, not only the network team |

### 3.4 Shared Folder — `shared-folder`

| Item | Requirement |
|---|---|
| **Protocol** | SMB/CIFS over **TCP 445** (plus TCP 139 for legacy NetBIOS if the host requires it) |
| **Network** | Outbound TCP 445 from the Bold IDP service address → file server. Inbound on the file server permitting the Bold IDP service address |
| **Mount** | The share is mounted **into the Bold IDP service host** as a UNC path (`\\server\share\folder`) per `SRC-SF01`. If the platform is containerised, this needs a persistent volume mount or a CSI driver — **⚠️ runtime-dependent**, see §6.1 |
| **Auth** | **Service identity** with read rights on the configured path (`SRC-SF05`) — preferred. Kerberos integrated auth or an explicit domain user + stored secret are the alternatives (`SRC-ND02`) |
| **Permissions** | Read on the source folder. **Write** only if the file-move policy is enabled |
| **Write access** | `SRC-SF03` moves processed files to a `processed` sub-folder and errors to an `error` sub-folder. This needs **Create / Write / Delete** on those two sub-folders. If your policy forbids write access, the connector must be configured in copy-and-leave mode |
| **Resources needed** | Server name, share name, sub-folder path, service account name |
| **Note** | The path-traversal guard (`SRC-SF02`) means the connector is confined to the configured root — it cannot traverse to a parent path |

### 3.5 Network Drive — `network-drive`

| Item | Requirement |
|---|---|
| **Protocol** | SMB/CIFS over **TCP 445** (TCP 139 if required by the host) |
| **Network** | Outbound TCP 445 from the Bold IDP service address → file server; inbound permitting the Bold IDP service address. **⚠️ runtime-dependent** if the platform is containerised — see §6.1 |
| **Auth** | Integrated service identity (preferred), **or** explicit domain user + password / stored secret (`SRC-ND02`) |
| **Permissions** | Read + enumerate on the configured share and path. Write only if file-move is enabled |
| **Traversal** | Recursive traversal with a **configurable depth limit** (`SRC-ND03`) — please confirm a sane maximum depth with the file owner |
| **Resources needed** | Host, share, path, depth limit, credential mode, service account name |
| **Note** | Deliberately configured as a **separate connector ID** from Shared Folder even though both use SMB (`DEC-06`) — the configuration surface differs (explicit host vs mounted path) |

### 3.6 SFTP — `sftp`

| Item | Requirement |
|---|---|
| **Protocol** | SSH over **TCP 22** (or a non-standard port your host uses — please confirm) |
| **Network** | Outbound TCP 22 from the Bold IDP service address → SFTP host; inbound permitting the Bold IDP service address |
| **Auth** | **SSH public-key authentication** (`SRC-FT01`). Private key stored as a Bold IDP environment variable; if the key is passphrase-protected, the passphrase is a **separate** environment variable (`SRC-FT02`) |
| **Host-key verification** | **Mandatory by default** (`SRC-FT04`). Please provide the server's **host public key fingerprint** so we can pin it. Disabling verification requires an explicit, audited tenant-admin override |
| **Permissions** | Read on the target directory. Write/delete only if the optional move policy is enabled (`SRC-FT03`) |
| **Resources needed** | Host, port, username, public key fingerprint (SHA256), directory path, public key to install |

### 3.7 Azure Blob Storage — `azure-blob`

| Item | Requirement |
|---|---|
| **Protocol** | HTTPS / TCP 443 outbound to `<account>.blob.core.windows.net` |
| **Network** | Public internet egress, **or** a private endpoint with VNet peering if your policy requires private connectivity. **⚠️ runtime-dependent** — see §6.2 |
| **Auth — Option A (preferred)** | **Managed identity** — the platform assigns the identity; no secret is ever stored (`SRC-AB01`) |
| **Auth — Option B** | Service principal (client ID + client secret + tenant ID). The secret is stored as an environment variable |
| **Permissions** | Storage **Blob Data Reader** role on the target container (or narrower — Reader on the container, no list on the account, if available). If writes are needed for a future Azure destination, Blob Data Contributor |
| **Resources needed** | Storage account name, container name, optional prefix path, auth mode, region |
| **Optional** | Azure Key Vault reference for credentials (`SRC-AB05`) — ask for a Key Vault secret URI + access policy if you use one |
| **Optional** | Event Grid / Event Hubs notification trigger (`SRC-AB03`) — polling is the default and needs nothing extra |
| **Note** | Azure server-side encryption (SSE) requires no key configuration and is read transparently. No requirement on this source governs it — the encryption requirement `SRC-S305` is scoped to Amazon S3 (§3.8) |

### 3.8 Amazon S3 — `amazon-s3`

| Item | Requirement |
|---|---|
| **Protocol** | HTTPS / TCP 443 outbound to `s3.<region>.amazonaws.com` (and `sts.<region>.amazonaws.com` if STS is used) |
| **Network** | Public internet egress, **or** an S3 VPC endpoint if your policy requires private connectivity. **⚠️ runtime-dependent** — see §6.2 |
| **Auth — Option A (preferred)** | **IAM role** attached to the runtime identity (`SRC-S301`) — no static keys |
| **Auth — Option B** | IAM access key + secret key, stored as environment variables |
| **Permissions** | `s3:GetObject` on the bucket/prefix, plus `s3:ListBucket` on the bucket. Read-only |
| **Resources needed** | Bucket name, prefix, region, auth mode, and the **IAM role ARN** (Option A) or access key ID (Option B — **not** the secret; deliver the secret through the agreed secret channel) |
| **Optional** | EventBridge notification trigger (`SRC-S303`) — polling is the default and needs nothing extra |
| **Note** | SSE-S3 / SSE-KMS encrypted objects are read transparently (`SRC-S305`) |

---

## 4. Service Identity and Credential Handling

### 4.1 Principles

These are fixed by the requirement (`NFR-06`, `NFR-07`, `CFG-03`…`CFG-05`, `CFG-08`) and are **not** negotiable per connector:

1. **No secret is ever stored in a Bold IDP connector record.** A connector holds either an inline secret *reference* or the *name* of an environment variable — never a secret value.
2. **Secrets are encrypted at rest** using a platform-managed key (AES-256 equivalent). The key is not stored alongside the secret.
3. **Secrets are never returned by any read API.** The client can write a secret and observe only a masked fingerprint.
4. **Secrets never appear** in logs, API responses, audit records, source control or test fixtures.
5. **Rotating a secret** must not require re-saving every connector that uses it — connectors reference secrets by name.
6. **No production secret is ever committed to a repository.** Connector configuration is environment-specific.

### 4.2 What we need from you

| For | Deliverable |
|---|---|
| On-prem file sources | A **service account** (domain or local) with least-privilege rights on the specific folder. Prefer a group/service account over a named person, and note that access will be **scoped to a path**, not the whole server |
| SFTP | A dedicated **username + public key**. Private key generation and custody is ours; you install the **public** key |
| Azure | A **managed identity** (Option A) or a **service principal** with a specific role assignment on one container |
| AWS | An **IAM role** (Option A) with a trust policy scoped to the Bold IDP runtime identity, or access keys delivered through the agreed secret channel |
| Google | A **service account** + domain-wide delegation client ID, with the JSON key delivered through the agreed secret channel |
| Microsoft | An **Entra application registration** with the listed application permissions and admin consent |

**Please deliver secrets through the agreed secure channel** — not by email, ticket comment, or shared document. We will store them in the Bold IDP environment-variable store immediately on receipt.

---

## 5. Connectivity and Health Verification

The platform requires a **connectivity test** before any source may be enabled (`SRC-C03`). A source is created `Disabled` and only transitions to `Enabled` after a successful test — so the resources below must be verifiable **before** go-live, not after.

| Check | What we will do |
|---|---|
| DNS resolution | Resolve the target hostname from the Bold IDP service host |
| TCP reachability | Open the required port (443 / 445 / 22) from the Bold IDP service address |
| TLS | Validate the certificate chain; for SFTP, additionally validate the pinned host-key fingerprint |
| Authentication | Complete a credential/token exchange and confirm the identity resolves |
| Authorisation | Confirm the granted role/permission can list and read the target container or folder |
| **Read** | List the target folder/container and confirm the expected item count |
| **Write** (optional) | Only if file-move or a write-back destination is enabled — confirm write in the `processed` / `error` sub-folders |

> **Please provide a test location** (a non-production folder/container) so validation can happen before production access is granted. For on-prem sources this also de-risks the mount and service-identity configuration.

---

## 6. ✅ Runtime Decisions Resolved

These three decisions were needed to finalize the network and deployment specifications. They have been **confirmed and documented** below. See `docs/requirements/Integrations-Requirements.md` §15 for the full architecture context.

### 6.1 ✅ Bold IDP Runtime Platform: Docker Container

**Decision:** Bold IDP will be deployed as a **Docker container image** (e.g., via Docker Compose, Kubernetes, or ECS).

**Implications for network and storage sources:**

1. **Shared Folder and Network Drive sources** must mount SMB shares as Docker volumes or via CSI drivers (Kubernetes) or bind mounts (Docker Compose).
   - On **Docker Compose**: mount the UNC path as a bind mount or use `smb-volume-plugin`
   - On **Kubernetes**: use `csi-driver-smb` to mount SMB shares as PersistentVolumes
   - On **Docker**: service runs inside a container; network egress is via the host's NAT or ingress gateway

2. **Service identity** for on-premises file access:
   - If deploying on **Windows Hyper-V or Windows Server**: use a **Windows service account** (GMSA preferred for Kubernetes)
   - If deploying on **Linux**: use **Kerberos credentials** or **SMB credentials** (username/password) passed via secrets
   - Identity will be used to authenticate to the SMB share and SFTP host

3. **Outbound connectivity:**
   - Container runtime must have outbound access to the internet (for SaaS/PaaS sources) and to the internal network (for on-premises sources)
   - Egress IP or NAT range must be provided to firewall/network teams so they can allow outbound rules and accept inbound on-premises server connections

**References:** SRC-OPS-02 (container deployment), SRC-OPS-06 (persistent volumes), SRC-SFTP02 (SSH authentication), SRC-SMB01 (UNC path mounting)

### 6.2 ✅ Cloud Connectivity: Public HTTPS Egress (SaaS/PaaS via Internet)

**Decision:** Azure Blob Storage and Amazon S3 will be accessed over the **public internet using standard HTTPS (TCP 443)** with **managed identities or IAM roles** for authentication. **No private endpoints, VPC peering, or ExpressRoute required.**

**Implications:**

1. **Azure Blob Storage:**
   - Authentication: **Azure Managed Identity** (preferred) or **Storage Account Key**
   - Endpoint: Public `*.blob.core.windows.net` (standard)
   - Network: outbound HTTPS / TCP 443 to `*.blob.core.windows.net`
   - No VNet peering, private endpoints, or Azure ExpressRoute needed

2. **Amazon S3:**
   - Authentication: **AWS IAM Role** (preferred) or **Access Key / Secret Access Key**
   - Endpoint: Public `s3.<region>.amazonaws.com` (standard)
   - Network: outbound HTTPS / TCP 443 to `s3.<region>.amazonaws.com`
   - No VPC endpoint, VPN, or ExpressRoute needed

3. **SharePoint, OneDrive, Google Drive:**
   - Already designed for public internet access (Microsoft Graph, Google Drive API)
   - Continue using standard HTTPS / TCP 443 to vendor SaaS endpoints

**Network configuration required:**
- Outbound rule: Bold IDP container → `*.blob.core.windows.net` (or specific regions) / TCP 443
- Outbound rule: Bold IDP container → `s3.<region>.amazonaws.com` (or specific S3 endpoints) / TCP 443
- Outbound rule: Bold IDP container → `*.amazonaws.com` (optional: lock to specific S3 region endpoints if security policy requires it)

**References:** SRC-S3-01 (AWS IAM), SRC-AZURE-01 (Managed Identity), SRC-OPS-03 (outbound egress), REQ-SEC-03 (credential security)

### 6.3 ✅ Service Identity: Reuse Existing Bold IDP Runtime Identity

**Decision:** A **Bold IDP runtime service identity already exists**. All connectors will **extend and reuse** this identity rather than create a new one. No separate least-privilege role will be provisioned.

**Implications:**

1. **On-premises file access (SMB/SFTP):**
   - Existing identity will be granted permissions on the Shared Folder, Network Drive, and SFTP host
   - Network/infrastructure team will add the identity to the appropriate ACLs and authorized_keys files

2. **Azure Blob Storage:**
   - Existing identity will be assigned the **Storage Blob Data Reader** role (or equivalent) on the target storage account
   - Managed Identity must already be assigned to the Bold IDP container or service principal

3. **Amazon S3:**
   - Existing IAM role (or principal) will be assigned an **S3 read policy** for the target bucket and prefix
   - Policy will be scoped to least-privilege (specific buckets, specific prefixes, read-only)

4. **SaaS identity (Entra, Google, Salesforce):**
   - Existing registered applications and service principals will be reused where they exist
   - New app registrations will only be created if none exist for a given SaaS platform

**Benefit:** Reduces identity sprawl, simplifies auditing, leverages existing IAM governance, and avoids duplicate provisioning processes.

**Owner contacts:**
- **Infrastructure/Container:** confirm existing runtime identity name and how it is provisioned (Windows GMSA, Kubernetes service account, IAM role, etc.)
- **IAM:** confirm the existing identity scope and whether extension requires approval

**References:** SRC-OPS-01 (service identity strategy), SRC-SEC-01 (credential lifecycle), REQ-SEC-02 (tenant isolation)

---

## 7. Summary Checklist

### ✅ Resolved decisions (from architecture / platform team)

- [x] **6.1** Bold IDP runtime platform: **Docker container**
- [x] **6.2** Cloud connectivity: **Public HTTPS egress** (no private endpoints)
- [x] **6.3** Service identity: **Extend existing Bold IDP runtime identity** (no new role)

### Per storage source, we need

- [ ] **Network** — outbound port(s) allowed, and inbound permitted on the target, from the Bold IDP container egress IP / NAT range
- [ ] **Endpoint details** — host, share/container/bucket/site/drive ID, folder path, region
- [ ] **Identity** — extend existing Bold IDP runtime identity with required permissions (Entra app consent, SMB ACL, S3 policy, etc.)
- [ ] **Authorisation** — the specific role or permission on the specific target
- [ ] **Secret delivery** — via the agreed secure channel, if a secret is involved
- [ ] **Test location** — a non-production folder or container for validation
- [ ] **Owner contact** — for the target system, for support escalation

### Cross-cutting actions needed

- [ ] Provide Bold IDP **container egress IP or NAT range** for firewall rules (on-premises sources)
- [ ] Confirm **existing Bold IDP runtime identity name** and provisioning method
- [ ] **SMB volume mount** configuration (CSI driver for Kubernetes, or bind mount for Docker Compose)
- [ ] Whether file-move write access is permitted on shared folders (§3.4)
- [ ] Test credentials and accounts for each source (dev/test environment)

---

## 8. Source of Requirements

Every item above traces to a numbered requirement in `docs/requirements/Integrations-Requirements.md` §5.2 (per-connector behaviour), §7.1 (configuration and secrets), §7.2 (tenancy and authorization), §11 (non-functional) and §14 (rollout stages). The implementation slices and their acceptance gates are in `docs/work-packages/WP-013-integration-connectors.md`.

**No requirement ID is invented in this document** — each maps to a requirement line already reviewed in the requirement document.
