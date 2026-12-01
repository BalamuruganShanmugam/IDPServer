# SPECIFICATION-OWNERSHIP

## Purpose

Maps the current specification sources to the repository surface.

## Canonical specifications

- docs/brd/Business-Requirements.md
- docs/hlr/Phase0-Platform-Foundation-HLR.md
- docs/hlr/Phase1-Core-IDP-HLR.md
- docs/harness/Product-Vision-Harness.md
- docs/harness/Phase-0-Platform-Foundation-Harness.md
- docs/harness/Phase-1-Core-IDP-Harness.md
- openspec/architecture/Architecture-Principles.md
- openspec/architecture/Server-Solution-Architecture.md
- openspec/architecture/Api-Architecture.md
- openspec/architecture/Application-Architecture.md
- openspec/architecture/Infrastructure-Architecture.md
- openspec/architecture/Server-Project-Structure.md
- openspec/phase0/Phase-0-Platform-Foundation.md
- openspec/phase1/Phase-1-Core-IDP.md

## Specification usage rules

- one feature maps to one owning specification
- overlapping topics must resolve to a canonical owner
- duplicated descriptions should be merged into the owning spec
- implementation notes must not redefine governance rules

## Current mapping notes

- repository, processing, extraction, and review work currently live in the Application and API codepaths.
- security and tenant boundaries are described in the product and harness documents, but runtime enforcement is not yet generated.
- the empty SPECIFICATION-OWNERSHIP-REFERENCE template is a blocking documentation gap.
