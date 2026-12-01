# Work Package WP-S005R-SRV-05: Mapping Artifact Management

## Objective

Implement server-side mapping artifact management capabilities to support individual mapping entry retrieval and update operations as defined in the S-005R specification, including destination system configuration and field transformation rules.

## Specification Coverage

- Section 27: Mapping Tab - Initial State and Add Mapping Dialog
- Section 34: Required APIs - Mapping Endpoints
- Section 32: Validation Framework - Mapping Validation

## Existing Components Impacted

### Domain Layer
- SchemaPackages/MappingDefinition.cs - Enhance with additional mapping entry management
- SchemaPackages/MappingEntryDefinition.cs - Extend with enhanced mapping properties
- SchemaPackages/MappingDestination.cs - Extend with additional destination systems
- SchemaPackages/MappingTransform.cs - Extend with additional transform types
- SchemaPackages/MappingDefinitionChecks.cs - Extend validation rules

### Application Layer
- SchemaPackages/Catalog/SchemaPackageCommands.cs - Extend with mapping-specific commands
- SchemaPackages/SchemaPackageValidator.cs - Extend with mapping-specific validation

### Infrastructure Layer
- ISchemaPackageRepository.cs - Utilize existing repository for mapping updates
- InMemorySchemaPackageRepository.cs - Utilize existing implementation

## APIs Impacted

### Existing APIs (Enhanced)
- `GET /api/schema-packages/{id}/mapping` - Retrieve mapping artifact
- `PUT /api/schema-packages/{id}/mapping` - Update mapping artifact

### New APIs
- `POST /api/schema-packages/{id}/mapping/entries` - Add individual mapping entry
- `DELETE /api/schema-packages/{id}/mapping/entries/{entryId}` - Remove individual mapping entry
- `PATCH /api/schema-packages/{id}/mapping/entries/{entryId}` - Update individual mapping entry properties
- `POST /api/schema-packages/{id}/mapping/destinations` - Add new destination mapping

## DTO Changes

### Extended DTOs
- MappingDefinition - Potentially extend with additional mapping properties
- MappingEntryDefinition - Extend with new properties:
  - SchemaField (string) - Already exists
  - TargetField (string) - Already exists
  - Transform (MappingTransform) - Already exists
  - Placeholder (bool) - Already exists
  - Description (string) - New property for mapping description
  - Condition (string) - New property for conditional mapping
  - DefaultValue (string) - New property for default value when field not found
  - Required (bool) - New property for marking mapping as required

### New DTOs
- AddMappingEntryRequest - DTO for adding new mapping entry
- UpdateMappingEntryRequest - DTO for updating mapping entry properties
- AddMappingDestinationRequest - DTO for adding new destination mapping
- MappingDestinationDto - DTO for mapping destination representation
- MappingTransformDto - DTO for mapping transform representation

## Model Changes

### MappingDestination (Extended)
- Ensure all specification destination systems supported:
  - SAP = 0
  - Dynamics365 = 1
  - NetSuite = 2
  - Oracle = 3
  - Salesforce = 4
  - Custom = 5
- Add new destination systems if needed based on specification requirements

### MappingTransform (Extended)
- Ensure all specification transform types supported:
  - None = 0
  - DateIso = 1
  - Currency = 2
  - Lookup = 3
  - Uppercase = 4
  - Trim = 5
  - Custom = 6
- Add new transform types if needed based on specification requirements:
  - Lowercase = 7
  - ProperCase = 8
  - DateFormat = 9
  - NumberFormat = 10

### MappingEntryDefinition (Extended)
- Add support for mapping description
- Add support for conditional mapping
- Add support for default values
- Add support for required flag
- Add validation for enhanced mapping properties

## Service Changes

### Extended Services
- MappingDefinitionChecks - Extend with validation for new mapping entry types
- SchemaPackageValidator - Extend with mapping-specific validation rules

### New Services
- MappingEntryManagementService - Dedicated service for mapping entry-level operations
- MappingValidationService - Service for validating mapping properties
- MappingDestinationValidationService - Service for validating destination mappings

## Repository Changes

### ISchemaPackageRepository
- Utilize existing SaveAsync method for mapping updates
- No changes required to interface

### InMemorySchemaPackageRepository
- Utilize existing implementation for mapping updates
- No changes required to implementation

## Storage Changes

### Existing Storage
- Mapping artifacts continue to be stored as part of SchemaPackage serialization
- No changes required to storage mechanisms
- Version control maintained through existing package versioning

## Validation Rules

### Extended Validation Rules
- Mapping Entry Validation:
  - SchemaField: Required, must exist in package schema (case-insensitive)
  - TargetField: Required, max 100 characters
  - Transform: Must be supported transform type
  - Placeholder: Boolean value
  - Description: Optional, max 500 characters
  - Condition: Valid expression when provided, max 1000 characters
  - DefaultValue: Optional, max 500 characters
  - Required: Boolean value
- Mapping Destination Validation:
  - Destination: Must be supported destination system
  - Entries: Must contain at least one mapping entry
- Schema Reference Validation:
  - Each entry's SchemaField must exist in the schema
- Target Field Validation:
  - TargetField must not be empty
  - TargetField must conform to destination system naming conventions

### Existing Validation (Maintained)
- Mapping structure validation
- Schema field reference validation
- Destination system validation

## Acceptance Criteria

1. GET /api/schema-packages/{id}/mapping endpoint returns complete mapping artifact
2. PUT /api/schema-packages/{id}/mapping endpoint updates complete mapping artifact with validation
3. Individual mapping entry management endpoints implemented:
   - POST /api/schema-packages/{id}/mapping/entries for adding mapping entries
   - DELETE /api/schema-packages/{id}/mapping/entries/{entryId} for removing mapping entries
   - PATCH /api/schema-packages/{id}/mapping/entries/{entryId} for updating mapping entries
   - POST /api/schema-packages/{id}/mapping/destinations for adding destination mappings
4. Enhanced mapping entry validation implemented for all new properties
5. Schema field reference validation for mapping entries
6. Target field validation including naming conventions
7. Mapping transform validation including supported transform types
8. Conditional mapping validation including expression syntax
9. Default value validation for mapping entries
10. Required mapping flag validation
11. Mapping destination validation including supported destination systems
12. Enhanced mapping validation integrated with existing package validation
13. Version control maintained through existing package versioning system
14. Unit tests implemented for all new mapping management functionality
15. Integration tests implemented for all mapping API endpoints
16. Validation tests implemented for all new validation rules
17. Backward compatibility maintained with existing mapping operations

## Dependencies

1. WP-S005R-SRV-00 Current Implementation Analysis completed
2. WP-S005R-SRV-01 Package Metadata & Catalog Model implemented
3. WP-S005R-SRV-03 Schema Artifact Management implemented
4. Existing schema package infrastructure available
5. S-005R specification requirements understood

## Risks

### Technical Risks
1. **Complex Mapping Entry Implementation** - Risk of complexity in implementing and validating complex mapping entries
2. **Validation Performance Impact** - Risk of performance degradation with enhanced mapping validation rules
3. **Destination System Integration Complexity** - Risk of complexity in implementing destination system mappings without actual integrations

### Business Risks
1. **Increased API Complexity** - Risk of overly complex API surface with individual mapping entry management endpoints
2. **Data Integrity Concerns** - Risk of data integrity issues with granular mapping entry updates
3. **User Experience Impact** - Risk of poor user experience if mapping entry validation is too restrictive

## Out Of Scope

1. UI implementation for Mapping Tab and Add Mapping Dialog
2. Client-side validation implementation
3. Integration with external ERP systems
4. Advanced mapping comparison or diff capabilities
5. Mapping version history or rollback functionality
6. Multi-language mapping labels or descriptions
7. Mapping entry-level permissions or access control
8. Mapping visualization or diagramming capabilities
9. Automated mapping suggestions
10. Mapping entry testing or simulation capabilities