# Work Package WP-S005R-SRV-08: Test Asset Management

## Objective

Implement server-side test asset management capabilities to support individual test asset retrieval and update operations as defined in the S-005R specification, including test case management and expected field validation.

## Specification Coverage

- Section 30: Test Assets Tab - Initial State and File Upload
- Section 34: Required APIs - Test Asset Endpoints
- Section 32: Validation Framework - Test Asset Validation

## Existing Components Impacted

### Domain Layer
- SchemaPackages/TestDefinition.cs - Enhance with additional test asset management
- SchemaPackages/TestDefinitionChecks.cs - Extend validation rules
- SchemaPackages/SchemaPackage.cs - Ensure test assets are properly integrated

### Application Layer
- SchemaPackages/Catalog/SchemaPackageCommands.cs - Extend with test asset-specific commands
- SchemaPackages/SchemaPackageValidator.cs - Extend with test asset-specific validation

### Infrastructure Layer
- ISchemaPackageRepository.cs - Utilize existing repository for test asset updates
- InMemorySchemaPackageRepository.cs - Utilize existing implementation
- SchemaPackages/SchemaPackageZip.cs - Extend with test asset packaging/unpackaging

## APIs Impacted

### Existing APIs (Enhanced)
- `GET /api/schema-packages/{id}/test-assets` - Retrieve test assets artifact
- `PUT /api/schema-packages/{id}/test-assets` - Update test assets artifact

### New APIs
- `POST /api/schema-packages/{id}/test-assets/cases` - Add individual test case
- `DELETE /api/schema-packages/{id}/test-assets/cases/{caseId}` - Remove individual test case
- `PATCH /api/schema-packages/{id}/test-assets/cases/{caseId}` - Update individual test case properties
- `POST /api/schema-packages/{id}/test-assets/upload` - Upload test asset file
- `GET /api/schema-packages/{id}/test-assets/download/{filename}` - Download test asset file
- `POST /api/schema-packages/{id}/test-assets/run` - Execute test cases
- `GET /api/schema-packages/{id}/test-assets/results` - Retrieve test execution results

## DTO Changes

### Extended DTOs
- TestDefinition - Potentially extend with additional test case properties
- SchemaPackageDetailDto - Ensure test assets are properly included

### New DTOs
- TestCaseDefinition - DTO for individual test case:
  - Id (string) - Unique identifier for test case
  - Name (string) - Human-readable name for test case
  - Description (string) - Description of test case
  - InputFile (string) - Path to input file
  - ExpectedFields (IReadOnlyList<string>) - Expected schema fields
  - ExpectedClassification (string) - Expected classification result
  - ExpectedConfidence (double?) - Expected confidence score
  - Tags (IReadOnlyList<string>) - Test case tags
  - Enabled (bool) - Whether test case is enabled
- AddTestCaseRequest - DTO for adding new test case:
  - Name (string) - Test case name
  - Description (string) - Test case description
  - ExpectedFields (IReadOnlyList<string>) - Expected fields
  - ExpectedClassification (string) - Expected classification
  - ExpectedConfidence (double?) - Expected confidence
  - Tags (IReadOnlyList<string>) - Test case tags
- UpdateTestCaseRequest - DTO for updating test case properties:
  - Name (string) - New test case name
  - Description (string) - New test case description
  - ExpectedFields (IReadOnlyList<string>) - New expected fields
  - ExpectedClassification (string) - New expected classification
  - ExpectedConfidence (double?) - New expected confidence
  - Tags (IReadOnlyList<string>) - New test case tags
  - Enabled (bool) - New enabled status
- UploadTestAssetRequest - DTO for uploading test asset file:
  - FileName (string) - Name of file to upload
  - Content (byte[]) - File content
- RunTestCasesRequest - DTO for running test cases:
  - TestCaseIds (IReadOnlyList<string>) - Specific test cases to run (empty = all)
  - Parallel (bool) - Whether to run tests in parallel
- TestExecutionResult - DTO for test execution result:
  - TestCaseId (string) - Test case identifier
  - TestCaseName (string) - Test case name
  - Passed (bool) - Whether test passed
  - ActualClassification (string) - Actual classification result
  - ActualConfidence (double?) - Actual confidence score
  - ActualFields (IReadOnlyList<string>) - Actual fields found
  - ExpectedFields (IReadOnlyList<string>) - Expected fields
  - Errors (IReadOnlyList<string>) - Test execution errors
  - Duration (TimeSpan) - Test execution duration

## Model Changes

### TestDefinition (Extended)
- Add support for individual test case management
- Add support for test case metadata
- Add validation for test case properties

### SchemaPackage (Enhanced)
- Ensure test assets are properly integrated with package

## Service Changes

### Extended Services
- TestDefinitionChecks - Extend with validation for new test case types
- SchemaPackageValidator - Extend with test asset-specific validation
- SchemaPackageZip - Extend with test asset packaging/unpackaging

### New Services
- TestCaseManagementService - Dedicated service for test case operations
- TestAssetStorageService - Service for managing test asset file storage
- TestExecutionService - Service for executing test cases
- TestValidationService - Service for validating test cases

## Repository Changes

### ISchemaPackageRepository
- Utilize existing SaveAsync method for test asset updates
- No changes required to interface

### InMemorySchemaPackageRepository
- Utilize existing implementation for test asset updates
- No changes required to implementation

## Storage Changes

### Existing Storage
- Test assets continue to be stored as part of SchemaPackage serialization
- Test asset files stored as binary content within package
- No changes required to storage mechanisms
- Version control maintained through existing package versioning

### New Storage
- Test execution results stored temporarily (not persisted)
- Test case metadata stored as part of test definition

## Validation Rules

### New Validation Rules
- Test Case Definition Validation:
  - Id: Required, unique within package
  - Name: Required, max 100 characters
  - Description: Optional, max 500 characters
  - InputFile: Required, valid file path
  - ExpectedFields: Valid schema field references
  - ExpectedClassification: Optional, max 100 characters
  - ExpectedConfidence: Between 0.0 and 1.0 when provided
  - Tags: Maximum 20 tags per test case
  - Enabled: Boolean value
- Test Asset File Validation:
  - FileName: Required, valid file name
  - Content: Valid binary content
  - Size: Within system limits
- Test Execution Validation:
  - TestCaseIds: Valid test case identifiers
  - Parallel: Boolean value

### Existing Validation (Maintained)
- Test definition structure validation
- Schema field reference validation
- Test asset structure validation

## Acceptance Criteria

1. GET /api/schema-packages/{id}/test-assets endpoint returns complete test assets artifact
2. PUT /api/schema-packages/{id}/test-assets endpoint updates complete test assets artifact with validation
3. Individual test case management endpoints implemented:
   - POST /api/schema-packages/{id}/test-assets/cases for adding test cases
   - DELETE /api/schema-packages/{id}/test-assets/cases/{caseId} for removing test cases
   - PATCH /api/schema-packages/{id}/test-assets/cases/{caseId} for updating test cases
4. Test asset file management endpoints implemented:
   - POST /api/schema-packages/{id}/test-assets/upload for uploading test files
   - GET /api/schema-packages/{id}/test-assets/download/{filename} for downloading test files
5. Test execution endpoints implemented:
   - POST /api/schema-packages/{id}/test-assets/run for executing test cases
   - GET /api/schema-packages/{id}/test-assets/results for retrieving test results
6. Enhanced test case validation implemented for all new properties
7. Test asset file validation including file name and content
8. Expected field validation against package schema
9. Expected confidence validation (0.0 to 1.0 range)
10. Test case tag validation (maximum 20 tags)
11. Test case enabled/disabled validation
12. Enhanced test asset validation integrated with existing package validation
13. Version control maintained through existing package versioning system
14. Unit tests implemented for all new test asset management functionality
15. Integration tests implemented for all test asset API endpoints
16. Validation tests implemented for all new validation rules
17. Backward compatibility maintained with existing test asset operations

## Dependencies

1. WP-S005R-SRV-00 Current Implementation Analysis completed
2. WP-S005R-SRV-01 Package Metadata & Catalog Model implemented
3. WP-S005R-SRV-03 Schema Artifact Management implemented
4. Existing schema package infrastructure available
5. S-005R specification requirements understood

## Risks

### Technical Risks
1. **Test Execution Complexity** - Risk of complexity in implementing test execution without actual classification engine
2. **Validation Performance Impact** - Risk of performance degradation with enhanced test asset validation rules
3. **File Storage Complexity** - Risk of complexity in storing binary test asset files within packages

### Business Risks
1. **Increased API Complexity** - Risk of overly complex API surface with individual test case management endpoints
2. **Data Integrity Concerns** - Risk of data integrity issues with granular test case updates
3. **User Experience Impact** - Risk of poor user experience if test asset validation is too restrictive

## Out Of Scope

1. UI implementation for Test Assets Tab and File Upload
2. Client-side validation implementation
3. Integration with external test execution systems
4. Advanced test case comparison or diff capabilities
5. Test case version history or rollback functionality
6. Multi-language test case labels or descriptions
7. Test case-level permissions or access control
8. Test case visualization or diagramming capabilities
9. Automated test case generation
10. Test case collaboration features