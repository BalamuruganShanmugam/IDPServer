# Extraction Confidence Model

## 1. Purpose

Define how extraction confidence is represented, classified, and consumed across the platform.

## 2. Verified Behavior

The current mapping layer surfaces confidence into the API contract and uses it for viewer presentation.

## 3. Confidence Semantics

Confidence is treated as a numeric value in the range expected by the public API contract.

The viewer can classify confidence into presentation bands:

- High: 90 and above
- Medium: 75 to 89
- Low: below 75

## 4. Current Source of Truth

The current mapping logic can derive confidence from:

- detailed extracted field confidence
- OCR confidence when detailed confidence is absent

## 5. Documentation Rules

- Do not assume all engine outputs will include the same confidence granularity.
- Do not assume confidence alone is enough for review highlighting.
- Do not infer geometry or verification state from confidence.

## 6. Downstream Use

Confidence is used for:

- field sorting
- low-confidence highlighting
- review prioritization
- verification gating
