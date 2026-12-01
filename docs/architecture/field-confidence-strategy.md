# Field Confidence Strategy

## 1. Purpose

Define the confidence thresholds used by the extraction viewer for metrics and field highlighting.

## 2. Thresholds

- High confidence: 90% and above
- Medium confidence: 75% to 89%
- Low confidence: below 75%

## 3. Visual Rules

- High confidence uses green indicators
- Medium confidence uses orange indicators
- Low confidence uses red indicators

## 4. Metrics Calculation

The extraction viewer should calculate summary counts from the field collection:

- TotalFields = field count
- HighConfidenceFields = count where confidence ≥ 90
- MediumConfidenceFields = count where 75 ≤ confidence < 90
- LowConfidenceFields = count where confidence < 75

## 5. Page Behavior

- metrics must update from the API response only
- no local hardcoded counters are allowed
- empty responses should render zero counts and an empty state
- confidence values must remain accessible to screen readers and keyboard navigation
