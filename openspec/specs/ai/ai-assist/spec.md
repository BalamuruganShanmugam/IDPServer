# AI Assistance

Spec format: leaf-v3
Specification ID: SV-AI
Domain: ai
Repository: server
Status: AS-BUILT (product approval of the leaf is pending)

Optional language model for classification and extraction. Off until a tenant administrator turns it on. Code: `src/BoldIdp.Application/Ai/`, `src/BoldIdp.Infrastructure/Ai/`, `AiSettingsController`. Client: C-ADMIN section "AI".

## 1. Settings

`GET`/`PUT /ai/settings`, `POST /ai/settings/test`, `POST /ai/settings/models`, `GET /ai/usage`; `Admin.Ai.Manage`.

- Providers: OpenRouter, OpenAI, Azure OpenAI (needs a deployment), Google Gemini, Custom (OpenAI-compatible; key optional). All use `OpenAiCompatibleClient`.
- AI can be turned on, or stay on after a change of provider, URL, deployment, model or key, only when the last connection test passed for exactly these values (stored fingerprint).
- The key is encrypted, or a reference `env:NAME`. It is never returned.
- `env:NAME` is looked up under the document tenant, but environment variables are stored under the integrations tenant, so a saved variable is not found (SG-03).
- Usage is counted per day, provider and model.

## 2. Classification

Asked only when the rules say Unknown or are below the threshold: the package's own escalation threshold when enabled, else 0.75. The answer is limited to the enabled document types or "None of these".

| Answer | Result |
|---|---|
| A type | that type with confidence 0.80, or the rules' confidence when higher and equal in type |
| None of these, error, timeout | the rules' result stays and the document goes to review |

Only the first 40,000 characters are sent. The per-type `neverSendToAi` setting was removed; every enabled type is offered.

## 3. Extraction

Asked for header fields that are empty, ambiguous or below their threshold, and for tables with no rows or weak cells. Confident values are not sent for checking or replaced.

- Every answer must be found in the document (`AiGrounding`): exact in the cited line 1.00, loose 0.90, another line on the page 0.80, else rejected. The stored value is the document's own text and position.
- Without token probabilities the model score is 0.95.
- Totals are compared with table sums, and quantity x rate with amount; a mismatch caps confidence at 0.50.
- Table cells are filled only when the number of rows matches; at most 200 rows per table.
- Long documents are split at 400,000 characters.
- Any failure keeps the rules' result and forces a review.

## 4. Masking

Off by default. On replaces values of fields marked Sensitive with placeholders before extraction text is sent, and puts them back locally. Limits: only values the rules already found, three characters or longer. Classification text is sent before a schema is known, so masking does not cover it.

History records provider, model and counts, never the text or values.

## Acceptance Criteria

- AC-1 With AI off no request leaves the server.
- AC-2 No value is stored that does not occur in the document.
- AC-3 An AI failure never fails the document.

Tests: `tests/BoldIdp.UnitTests/Ai/`.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | First version, written from the source at commit 6f0fd84. No code change. Tests NOT RUN | All |
| 2026-12-29 | T-remove-never-send-ai | not assigned | feature | Removed `neverSendToAi` from classifier.json: a document type can no longer be kept out of AI. Tests NOT RUN | 2 |
