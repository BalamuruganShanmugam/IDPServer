# Work Package WP-S005R-SRV-09: Package Duplication

## Objective

Implement enhanced server-side package duplication functionality as defined in the S-005R specification, including metadata inheritance, version management, and proper artifact copying with validation.

## Specification Coverage

- Section 19: Duplicate Package Action
- Section 21: Duplicate Result - Metadata Creation
- Section 31: Package Metadata Model

## Existing Components Impacted

### Domain Layer
- SchemaPackages/SchemaPackage.cs - Enhance duplication logic
- SchemaPackages/PackageId.cs - Extend with duplication ID generation
- SchemaPackages/PackageVersion.cs - Extend with version management for duplicates
- SchemaPackages/SchemaPackageFactory.cs - Extend with duplication factory methods

### Application Layer
- SchemaPackages/Catalog/SchemaPackageCommands.cs - Extend with duplication commands
- SchemaPackages/Catalog/SchemaCatalog.cs - Extend with duplication result handling
- SchemaPackages/SchemaPackageValidator.cs - Extend with duplication validation

### Infrastructure Layer
- ISchemaPackageRepository.cs - Utilize for storing duplicated packages
- InMemorySchemaPackageRepository.cs - Utilize existing implementation

## APIs Impacted

### Existing APIs (Enhanced)
- `POST /api/schema-packages/{id}/duplicate` - Duplicate existing package

### New APIs
- `POST /api/schema-packages/{id}/duplicate/advanced` - Advanced duplication with options
- `GET /api/schema-packages/{id}/duplicate/template` - Get duplication template/metadata

## DTO Changes

### Extended DTOs
- SchemaPackageSummaryDto - Include duplication source information
- SchemaPackageDetailDto - Include duplication source information

### New DTOs
- DuplicatePackageRequest - DTO for duplication request:
  - NewPackageName (string) - New package name for duplicate
  - NewPackageDescription (string) - New package description for duplicate
  - NewPackageCategory (string) - New package category for duplicate
  - NewPackageBusinessArea (string) - New package business area for duplicate
  - NewPackageTags (IReadOnlyList<string>) - New package tags for duplicate
  - CopyArtifacts (bool) - Whether to copy artifacts (default: true)
  - CopyTests (bool) - Whether to copy test assets (default: true)
  - ResetVersion (bool) - Whether to reset version to 1.0.0 (default: true)
  - ResetMetadata (bool) - Whether to reset metadata (default: false)
- DuplicatePackageResponse - DTO for duplication response:
  - NewPackageId (string) - ID of newly created package
  - NewPackageName (string) - Name of newly created package
  - Success (bool) - Whether duplication was successful
  - Messages (IReadOnlyList<string>) - Informational messages
  - Warnings (IReadOnlyList<string>) - Warning messages
  - Errors (IReadOnlyList<string>) - Error messages
- DuplicationTemplateDto - DTO for duplication template:
  - SourcePackageId (string) - Source package ID
  - SourcePackageName (string) - Source package name
  - DefaultNewName (string) - Default new package name
  - MetadataInheritance (bool) - Whether metadata is inherited
  - ArtifactCopyOptions (ArtifactCopyOptions) - Artifact copy options
- ArtifactCopyOptions - DTO for artifact copy options:
  - CopySchema (bool) - Copy schema artifacts
  - CopyClassifier (bool) - Copy classifier artifacts
  - CopyMapping (bool) - Copy mapping artifacts
  - CopyValidation (bool) - Copy validation artifacts
  - CopyDocumentation (bool) - Copy documentation artifacts
  - CopyTests (bool) - Copy test assets

## Model Changes

### SchemaPackage (Extended)
- Add duplication metadata:
  - SourcePackageId (PackageId?) - Source package ID if duplicated
  - DuplicationDate (DateTimeOffset?) - When package was duplicated
- Extend constructor to accept duplication parameters

### PackageId (Extended)
- Add duplication ID generation logic
- Ensure unique IDs for duplicated packages

### PackageVersion (Extended)
- Add version management for duplicates
- Support for resetting version to 1.0.0

### SchemaPackageFactory (Extended)
- Add duplication factory methods
- Implement artifact copying logic with options
- Implement metadata inheritance logic

## Service Changes

### Extended Services
- SchemaPackageMapper - Extend with duplication metadata mapping
- SchemaPackageValidator - Extend with duplication validation

### New Services
- PackageDuplicationService - Dedicated service for package duplication operations
- DuplicationValidationService - Service for validating duplication requests
- ArtifactCopyingService - Service for copying artifacts with options

## Repository Changes

### ISchemaPackageRepository
- Utilize existing AddAsync method for storing duplicated packages
- No changes required to interface

### InMemorySchemaPackageRepository
- Utilize existing implementation for storing duplicated packages
- No changes required to implementation

## Storage Changes

### Existing Storage
- Duplicated packages stored using existing repository interface
- Artifacts copied according to duplication options
- No changes required to storage mechanisms
- Version control maintained through existing package versioning

## Validation Rules

### New Validation Rules
- Duplication Request Validation:
  - NewPackageName: Required, 3-100 characters, unique, Regex ^[A-Za-z0-9 _-]{3,100}$
  - NewPackageDescription: Optional, max 500 characters
  - NewPackageCategory: Required
  - NewPackageBusinessArea: Required
  - NewPackageTags: Maximum 20 tags
  - CopyArtifacts: Boolean value
  - CopyTests: Boolean value
  - ResetVersion: Boolean value
  - ResetMetadata: Boolean value
- Source Package Validation:
  - Source package must exist
  - Source package must not be archived
  - Source package must be accessible to user
- Metadata Inheritance Validation:
  - Inherited metadata must be valid
  - Overridden metadata must be valid
- Artifact Copy Validation:
  - Selected artifacts must exist in source package
  - Artifact copying must respect dependencies
- Version Management Validation:
  - Version reset must result in valid version
  - Version inheritance must maintain consistency

### Existing Validation (Maintained)
- PackageId uniqueness validation
- Schema structure validation
- Classifier validation
- Mapping validation
- Test asset validation
- Documentation validation

## Acceptance Criteria

1. POST /api/schema-packages/{id}/duplicate endpoint duplicates existing package with validation
2. POST /api/schema-packages/{id}/duplicate/advanced endpoint provides advanced duplication options
3. GET /api/schema-packages/{id}/duplicate/template endpoint returns duplication template
4. Enhanced duplication request validation implemented for all new properties
5. Source package validation including existence and accessibility
6. Metadata inheritance validation including overridden properties
7. Artifact copying validation including dependency management
8. Version management validation including reset options
9. Duplication metadata tracking including source package and duplication date
10. Enhanced duplication validation integrated with existing package validation
11. Version control maintained through existing package versioning system
12. Unit tests implemented for all new duplication functionality
13. Integration tests implemented for all duplication API endpoints
14. Validation tests implemented for all new validation rules
15. Backward compatibility maintained with existing duplication operations
16. Duplication preserves package relationships and references
17. Duplication handles system packages appropriately

## Dependencies

1. WP-S005R-SRV-00 Current Implementation Analysis completed
2. WP-S005R-SRV-01 Package Metadata & Catalog Model implemented
3. WP-S005R-SRV-02 Blank Schema Package Creation implemented
4. Existing schema package infrastructure available
5. S-005R specification requirements understood

## Risks

### Technical Risks
1. **Complex Artifact Copying** - Risk of complexity in copying artifacts with proper dependency management
2. **Validation Performance Impact** - Risk of performance degradation with enhanced duplication validation rules
3. **Version Management Complexity** - Risk of complexity in managing versions during duplication

### Business Risks
1. **Increased API Complexity** - Risk of overly complex API surface with advanced duplication options
2. **Data Integrity Concerns** - Risk of data integrity issues with complex duplication operations
3. **User Experience Impact** - Risk of poor user experience if duplication validation is too restrictive

## Out Of Scope

1. UI implementation for Duplicate Package Action
2. Client-side validation implementation
3. Integration with external systems during duplication
4. Advanced duplication workflow notifications
5. Duplication analytics or telemetry
6. Multi-package bulk duplication
7. Cross-tenant package duplication
8. Package duplication scheduling