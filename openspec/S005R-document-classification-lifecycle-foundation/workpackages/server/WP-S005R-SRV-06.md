# Work Package WP-S005R-SRV-06: Validation Artifact Management

## Objective

Implement server-side validation artifact management capabilities to support individual validation rule retrieval and update operations as defined in the S-005R specification, including field validation rules and cross-field validation constraints.

## Specification Coverage

- Section 28: Validation Tab - Initial State and Add Rule Dialog
- Section 34: Required APIs - Validation Endpoints
- Section 32: Validation Framework - Validation Rules
- Section 33: Validation Result Model

## Existing Components Impacted

### Domain Layer
- SchemaPackages/SchemaPackage.cs - Extend to include validation rules collection
- SchemaPackages/SchemaDefinition.cs - Potentially extend with validation rule references
- SchemaPackages/FieldDefinition.cs - Potentially extend with validation rule references

### Application Layer
- SchemaPackages/Catalog/SchemaPackageCommands.cs - Extend with validation-specific commands
- SchemaPackages/SchemaPackageValidator.cs - Extend with validation-specific validation
- SchemaPackages/SchemaPackageFactory.cs - Extend with validation rule creation

### Infrastructure Layer
- ISchemaPackageRepository.cs - Utilize existing repository for validation updates
- InMemorySchemaPackageRepository.cs - Utilize existing implementation

## APIs Impacted

### New APIs
- `GET /api/schema-packages/{id}/validation` - Retrieve validation rules artifact
- `PUT /api/schema-packages/{id}/validation` - Update validation rules artifact
- `POST /api/schema-packages/{id}/validation/rules` - Add individual validation rule
- `DELETE /api/schema-packages/{id}/validation/rules/{ruleId}` - Remove individual validation rule
- `PATCH /api/schema-packages/{id}/validation/rules/{ruleId}` - Update individual validation rule properties
- `POST /api/schema-packages/{id}/validate` - Validate package against validation rules

## DTO Changes

### New DTOs
- ValidationRuleDefinition - DTO for validation rule definition:
  - Id (string) - Unique identifier for validation rule
  - Name (string) - Human-readable name for validation rule
  - Description (string) - Description of validation rule
  - FieldName (string) - Target field for validation rule
  - RuleType (ValidationRuleType) - Type of validation rule
  - Parameters (Dictionary<string, object>) - Parameters for validation rule
  - ErrorMessage (string) - Custom error message when validation fails
  - Enabled (bool) - Whether validation rule is enabled
  - Severity (ValidationSeverity) - Severity level of validation rule
- ValidationRuleType - Enumeration of validation rule types:
  - Required = 0
  - MinLength = 1
  - MaxLength = 2
  - Pattern = 3
  - MinValue = 4
  - MaxValue = 5
  - Range = 6
  - Custom = 7
  - CrossField = 8
- ValidationSeverity - Enumeration of validation severities:
  - Error = 0
  - Warning = 1
  - Info = 2
- AddValidationRuleRequest - DTO for adding new validation rule
- UpdateValidationRuleRequest - DTO for updating validation rule properties
- ValidatePackageRequest - DTO for package validation request
- ValidationResult - DTO for validation result:
  - IsValid (bool) - Whether package is valid
  - Errors (IReadOnlyList<string>) - List of validation errors
  - Warnings (IReadOnlyList<string>) - List of validation warnings
  - Info (IReadOnlyList<string>) - List of validation info messages

### Extended DTOs
- SchemaPackageDetailDto - Extend to include validation rules collection
- SchemaPackageSummaryDto - Potentially extend with validation rule count

## Model Changes

### SchemaPackage (Extended)
- Add ValidationRules property (IReadOnlyList<ValidationRuleDefinition>)
- Update constructor to accept validation rules
- Add validation for validation rules collection

### FieldDefinition (Potentially Extended)
- Add support for field-level validation rule references

### SchemaDefinition (Potentially Extended)
- Add support for schema-level validation rule references

## Service Changes

### New Services
- ValidationRuleManagementService - Dedicated service for validation rule-level operations
- ValidationExecutionService - Service for executing validation rules against packages
- ValidationRuleValidationService - Service for validating validation rule properties

### Extended Services
- SchemaPackageValidator - Extend with validation rule validation
- SchemaPackageFactory - Extend with validation rule creation

## Repository Changes

### ISchemaPackageRepository
- Utilize existing SaveAsync method for validation updates
- No changes required to interface

### InMemorySchemaPackageRepository
- Utilize existing implementation for validation updates
- No changes required to implementation

## Storage Changes

### New Storage
- Validation rules stored as part of SchemaPackage serialization
- New validation.json artifact file for validation rules
- Version control maintained through existing package versioning

## Validation Rules

### New Validation Rules
- Validation Rule Definition Validation:
  - Id: Required, unique within package
  - Name: Required, max 100 characters
  - Description: Optional, max 500 characters
  - FieldName: Required, must exist in package schema
  - RuleType: Must be supported validation rule type
  - Parameters: Valid parameters for rule type
  - ErrorMessage: Optional, max 500 characters
  - Enabled: Boolean value
  - Severity: Must be supported severity level
- Required Field Validation:
  - Referenced field must exist in schema
- MinLength Validation:
  - Parameter must be non-negative integer
- MaxLength Validation:
  - Parameter must be non-negative integer
- Pattern Validation:
  - Parameter must be valid regex pattern
- MinValue Validation:
  - Parameter must be valid numeric value
- MaxValue Validation:
  - Parameter must be valid numeric value
- Range Validation:
  - MinParameter must be valid numeric value
  - MaxParameter must be valid numeric value
  - MinParameter must be less than or equal to MaxParameter
- Cross-Field Validation:
  - DependentFieldName must exist in schema
  - Operator must be supported comparison operator

### Existing Validation (Maintained)
- Schema structure validation
- Field definition validation
- Package-level validation

## Acceptance Criteria

1. New validation.json artifact implemented for storing validation rules
2. GET /api/schema-packages/{id}/validation endpoint returns complete validation rules artifact
3. PUT /api/schema-packages/{id}/validation endpoint updates complete validation rules artifact with validation
4. Individual validation rule management endpoints implemented:
   - POST /api/schema-packages/{id}/validation/rules for adding validation rules
   - DELETE /api/schema-packages/{id}/validation/rules/{ruleId} for removing validation rules
   - PATCH /api/schema-packages/{id}/validation/rules/{ruleId} for updating validation rules
5. POST /api/schema-packages/{id}/validate endpoint validates package against validation rules
6. Enhanced validation rule validation implemented for all new properties
7. Field reference validation for validation rules
8. Parameter validation for different validation rule types
9. Cross-field validation rule support
10. Custom validation rule support
11. Validation severity levels support (Error, Warning, Info)
12. Enhanced validation integrated with existing package validation
13. Version control maintained through existing package versioning system
14. Unit tests implemented for all new validation management functionality
15. Integration tests implemented for all validation API endpoints
16. Validation tests implemented for all new validation rules
17. Backward compatibility maintained with existing package operations

## Dependencies

1. WP-S005R-SRV-00 Current Implementation Analysis completed
2. WP-S005R-SRV-01 Package Metadata & Catalog Model implemented
3. WP-S005R-SRV-03 Schema Artifact Management implemented
4. Existing schema package infrastructure available
5. S-005R specification requirements understood

## Risks

### Technical Risks
1. **Complex Validation Rule Implementation** - Risk of complexity in implementing and validating complex validation rules
2. **Validation Performance Impact** - Risk of performance degradation with enhanced validation rules execution
3. **Cross-Field Validation Complexity** - Risk of complexity in implementing cross-field validation rules

### Business Risks
1. **Increased API Complexity** - Risk of overly complex API surface with individual validation rule management endpoints
2. **Data Integrity Concerns** - Risk of data integrity issues with granular validation rule updates
3. **User Experience Impact** - Risk of poor user experience if validation rule validation is too restrictive

## Out Of Scope

1. UI implementation for Validation Tab and Add Rule Dialog
2. Client-side validation implementation
3. Integration with external validation engines
4. Advanced validation rule comparison or diff capabilities
5. Validation rule version history or rollback functionality
6. Multi-language validation rule labels or descriptions
7. Validation rule-level permissions or access control
8. Validation rule visualization or diagramming capabilities
9. Automated validation rule suggestions
10. Validation rule testing or simulation capabilities