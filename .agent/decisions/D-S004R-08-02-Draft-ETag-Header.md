# D-S004R-08-02 — ETag header on the draft response

Status: APPROVED. Spec: §2.2, §2.3, §4.1.1. Resolves WP-S004R-08 gate finding R7 (second part).

## Decision
`POST /reviews/{id}/draft` returns `ETag: "<rowVersion>"` in addition to `rowVersion` in the body. The ETag is the transport form of `rowVersion` (same opaque value, quoted per HTTP). The body value is authoritative; the header is a convenience for clients/proxies, consistent with the workspace response (§2.2, §4.1.1).

## Client expectations
- Send the last seen `rowVersion` (body or ETag value without quotes) in the next mutating request body. `If-Match` is NOT read by the server in Phase 1; the body field is the only concurrency input.
- Approve and reject are terminal and return no ETag/rowVersion.
- Lock/unlock responses carry no ETag; clients obtain the new rowVersion from the next draft/workspace response.

## OpenAPI notes
Document the `ETag` response header on the draft 200 response (string, quoted rowVersion). No request header is added.
