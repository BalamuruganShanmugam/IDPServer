# Extraction Metadata Contract

## 1. Purpose

Define how native extraction metadata is represented across persistence and viewer contracts.

## 2. Native Syncfusion Metadata

Native metadata must be stored without transformation when available.

Accepted forms include:

- bounding boxes
- polygons
- regions
- coordinates
- OCR positional metadata

## 3. Confidence Models

- Field confidence is persisted on the field record.
- Document confidence is persisted on the extraction session.
- Confidence source must be retained if supplied by the extraction engine.

## 4. Coordinate Models

- Use the native payload shape returned by the extraction engine.
- Do not recalculate or normalize geometry.
- Do not infer geometry from field text.
