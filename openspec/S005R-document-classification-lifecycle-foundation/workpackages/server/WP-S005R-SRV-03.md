# Work Package WP-S005R-SRV-03: Schema Artifact Management

## Objective

Enhance server-side schema artifact management capabilities to support individual artifact retrieval and update operations as defined in the S-005R specification, ensuring robust validation and version control.

## Specification Coverage

- Section 25: Schema Tab - Initial State and Add Field Dialog
- Section 34: Required APIs - Schema Endpoints
- Section 32: Validation Framework - Schema Validation

## Existing Components Impacted

### Domain Layer
- SchemaPackages/SchemaDefinition.cs - Enhance with additional field validation
- SchemaPackages/FieldDefinition.cs - Potentially extend with new field properties
- SchemaPackages/SchemaDefinitionChecks.cs - Extend validation rules

### Application Layer
- SchemaPackages/Catalog/SchemaPackageCommands.cs - Extend with schema-specific commands
- SchemaPackages/Catalog/SchemaCatalog.cs - Potentially update DTO mappings
- SchemaPackages/SchemaPackageValidator.cs - Extend with schema-specific validation

### Infrastructure Layer
- ISchemaPackageRepository.cs - Utilize existing repository for schema updates
- InMemorySchemaPackageRepository.cs - Utilize existing implementation

## APIs Impacted

### Existing APIs (Enhanced)
- `GET /api/schema-packages/{id}/schema` - Retrieve schema.json artifact
- `PUT /api/schema-packages/{id}/schema` - Update schema.json artifact

### New APIs (Potentially)
- `POST /api/schema-packages/{id}/schema/fields` - Add individual field to schema
- `DELETE /api/schema-packages/{id}/schema/fields/{fieldId}` - Remove individual field from schema
- `PATCH /api/schema-packages/{id}/schema/fields/{fieldId}` - Update individual field properties

## DTO Changes

### Extended DTOs
- SchemaDefinition - Potentially extend with additional field properties
- FieldDefinition - Potentially extend with new properties:
  - DisplayName (string)
  - Description (string)
  - Required (bool) - Already exists
  - DataType (FieldDataType) - Already exists
  - Pattern (string) - Already exists
  - AllowedValues (IReadOnlyList<string>) - Already exists
  - DisplayOrder (int) - Already exists
  - Hints (IReadOnlyList<string>) - Already exists

### New DTOs
- AddFieldRequest - DTO for adding new field to schema
- UpdateFieldRequest - DTO for updating field properties
- FieldDefinitionDto - Enhanced DTO for field representation in APIs

## Model Changes

### SchemaDefinition (Potentially Extended)
- Ensure compatibility with specification field types:
  - String
  - Number
  - Currency
  - Date
  - Boolean
  - Address
  - Array
  - Object
  - Table

### FieldDefinition (Potentially Extended)
- Ensure support for all specification field properties
- Add validation for new field types (Address, Array, Object, Table)

### FieldDataType (Extended)
- Verify all specification field types are supported:
  - String = 0
  - Number = 1
  - Decimal = 2
  - Integer = 3
  - Date = 4
  - Boolean = 5
  - Currency = 6
  - Table = 7
- Add new field types if needed:
  - Address = 8
  - Array = 9
  - Object = 10

## Service Changes

### Extended Services
- SchemaPackageMapper - Update to handle enhanced field mappings
- SchemaDefinitionChecks - Extend with validation for new field types
- SchemaPackageValidator - Extend with schema-specific validation rules

### New Services
- SchemaFieldManagementService - Dedicated service for field-level schema operations
- FieldTypeValidationService - Service for validating field type-specific properties

## Repository Changes

### ISchemaPackageRepository
- Utilize existing SaveAsync method for schema updates
- No changes required to interface

### InMemorySchemaPackageRepository
- Utilize existing implementation for schema updates
- No changes required to implementation

## Storage Changes

### Existing Storage
- Schema artifacts continue to be stored as part of SchemaPackage serialization
- No changes required to storage mechanisms
- Version control maintained through existing package versioning

## Validation Rules

### Extended Validation Rules
- Field Name:
  - Required
  - Unique within schema
  - Valid identifier format
- Display Name:
  - Required
  - Max 100 characters
- Field Type:
  - Must be supported type
  - Appropriate validation for complex types (Address, Array, Object, Table)
- Required Flag:
  - Boolean value
- Description:
  - Optional
  - Max 500 characters
- Pattern:
  - Valid regex pattern when provided
- Allowed Values:
  - Valid values when provided
  - Consistent with field type
- Display Order:
  - Integer value
  - Unique within schema when provided

### Existing Validation (Maintained)
- Schema structure validation
- Field definition validation
- Package-level schema validation

## Acceptance Criteria

1. GET /api/schema-packages/{id}/schema endpoint returns complete schema artifact
2. PUT /api/schema-packages/{id}/schema endpoint updates complete schema artifact with validation
3. Individual field management endpoints implemented:
   - POST /api/schema-packages/{id}/schema/fields for adding fields
   - DELETE /api/schema-packages/{id}/schema/fields/{fieldId} for removing fields
   - PATCH /api/schema-packages/{id}/schema/fields/{fieldId} for updating fields
4. All specification field types supported (String, Number, Currency, Date, Boolean, Address, Array, Object, Table)
5. Enhanced field validation implemented for all new properties
6. Field uniqueness validation within schema
7. Field name format validation
8. Display name validation
9. Field type-specific validation rules implemented
10. Pattern validation for regex patterns
11. Allowed values validation
12. Display order validation
13. Enhanced schema validation integrated with existing package validation
14. Version control maintained through existing package versioning system
15. Unit tests implemented for all new schema management functionality
16. Integration tests implemented for all schema API endpoints
17. Validation tests implemented for all new validation rules
18. Backward compatibility maintained with existing schema operations

## Dependencies

1. WP-S005R-SRV-00 Current Implementation Analysis completed
2. WP-S005R-SRV-01 Package Metadata & Catalog Model implemented
3. Existing schema package infrastructure available
4. S-005R specification requirements understood
5. Field type definitions aligned with specification

## Risks

### Technical Risks
1. **Complex Field Type Implementation** - Risk of complexity in implementing and validating complex field types (Address, Array, Object, Table)
2. **Validation Performance Impact** - Risk of performance degradation with enhanced field validation rules
3. **Version Control Conflicts** - Risk of conflicts with existing package versioning when implementing granular field updates

### Business Risks
1. **Increased API Complexity** - Risk of overly complex API surface with individual field management endpoints
2. **Data Integrity Concerns** - Risk of data integrity issues with granular field updates
3. **User Experience Impact** - Risk of poor user experience if field validation is too restrictive

## Out Of Scope

1. UI implementation for Schema Tab and Add Field Dialog
2. Client-side validation implementation
3. Integration with external systems for schema validation
4. Advanced schema comparison or diff capabilities
5. Schema version history or rollback functionality
6. Multi-language field labels or descriptions
7. Field-level permissions or access control
8. Schema visualization or diagramming capabilities
9. Automated schema refactoring suggestions