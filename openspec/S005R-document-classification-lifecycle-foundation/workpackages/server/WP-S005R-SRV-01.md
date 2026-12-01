# Work Package WP-S005R-SRV-01: Package Metadata & Catalog Model

## Objective

Enhance the existing schema package metadata and catalog models to support the extended functionality defined in the S-005R specification while maintaining backward compatibility with existing implementations.

## Specification Coverage

- Section 31: Package Metadata Model
- Section 5: Schema Catalog Page
- Section 6: Source Column
- Section 7: Enabled Column
- Section 12: Blank Schema Creation - Package Details
- Section 13: Blank Schema Server Behavior - Generated Files
- Section 21: Duplicate Result - Metadata Creation
- Section 24: Package Designer UI - Designer Header
- Section 33: Validation Result Model

## Existing Components Impacted

### Domain Layer
- SchemaPackages/PackageMetadata.cs - Extend with additional metadata fields
- SchemaPackages/SchemaPackage.cs - Update constructor to accept extended metadata
- SchemaPackages/SchemaMetadata.cs - Potentially extend for additional metadata projection

### Application Layer
- SchemaPackages/Catalog/SchemaCatalog.cs - Update DTO mappings and allowed actions
- SchemaPackages/Catalog/SchemaPackageCommands.cs - Update command definitions to support extended metadata

### Infrastructure Layer
- ISchemaPackageRepository.cs - Ensure repository interface supports extended metadata
- InMemorySchemaPackageRepository.cs - Update implementation to handle extended metadata

## APIs Impacted

### Existing APIs (Extended)
- `GET /api/schema-packages` - Return extended metadata in catalog listing
- `GET /api/schema-packages/{id}` - Return extended metadata in package detail

### New APIs (Potentially)
- `PATCH /api/schema-packages/{id}/metadata` - Update package metadata (if separate from main package)

## DTO Changes

### SchemaPackageSummaryDto (Extended)
- Add Description field (string)
- Add Category field (string)
- Add BusinessArea field (string)
- Add Tags field (IReadOnlyList<string>)
- Maintain backward compatibility with existing fields

### SchemaPackageDetailDto (Extended)
- Add Description field (string)
- Add Category field (string)
- Add BusinessArea field (string)
- Add Tags field (IReadOnlyList<string>)
- Maintain all existing fields

### New DTOs
- PackageMetadataUpdateRequest - DTO for updating package metadata separately

## Model Changes

### PackageMetadata (Extended)
- Add Description property (string)
- Add Category property (string)
- Add BusinessArea property (string)
- Add Tags property (IReadOnlyList<string>)
- Add CreatedBy property (string) - Already partially implemented
- Add UpdatedBy property (string) - New field for tracking modifier

### SchemaPackage (Extended Constructor)
- Update constructor to accept extended metadata parameters
- Maintain backward compatibility with existing constructor

### SchemaMetadata (Potentially Extended)
- Consider extending for additional metadata projection if needed

## Service Changes

### SchemaPackageMapper (Extended)
- Update ToSummary method to include extended metadata
- Update ToDetail method to include extended metadata
- Add mapping for new metadata fields

### SchemaPackageFactory (Extended)
- Update factory methods to support creation with extended metadata
- Add validation for new metadata fields

## Repository Changes

### ISchemaPackageRepository
- No changes required to interface as metadata is part of SchemaPackage

### InMemorySchemaPackageRepository
- No changes required to implementation as metadata is part of SchemaPackage

## Storage Changes

### Existing Storage
- Extended metadata will be stored as part of existing SchemaPackage serialization
- No changes required to storage mechanisms

## Validation Rules

### New Validation Rules
- Description: Max 500 characters
- Package Name: Regex ^[A-Za-z0-9 _-]{3,100}$
- Tags: Maximum 20 tags per package
- Category: Required field
- Business Area: Required field

### Existing Validation (Maintained)
- PackageId uniqueness validation
- Schema name validation
- Document type validation
- Field definition validation
- Classifier validation
- Mapping validation
- Test asset validation

## Acceptance Criteria

1. SchemaPackage model extended to include new metadata fields
2. PackageMetadata model extended with description, category, business area, tags
3. SchemaPackageSummaryDto updated to include new metadata fields
4. SchemaPackageDetailDto updated to include new metadata fields
5. SchemaPackageMapper updated to map new metadata fields
6. SchemaPackageFactory updated to support creation with extended metadata
7. Validation rules implemented for new metadata fields
8. Existing API endpoints return extended metadata
9. Backward compatibility maintained with existing implementations
10. Unit tests updated to cover new metadata functionality

## Dependencies

1. WP-S005R-SRV-00 Current Implementation Analysis completed
2. Access to S-005R specification requirements
3. Existing schema package implementation available for modification

## Risks

### Technical Risks
1. **Breaking Changes to Existing API Contracts** - Risk of inadvertently breaking clients that depend on current API responses
2. **Performance Impact of Extended Metadata** - Risk of increased memory usage and serialization overhead with extended metadata
3. **Data Migration Complexity** - Risk of complexity in migrating existing packages to new metadata structure

### Business Risks
1. **Increased Storage Requirements** - Risk of increased storage requirements with extended metadata
2. **Impact on Package Loading Performance** - Risk of slower package loading times with additional metadata

## Out Of Scope

1. Implementation of UI components for metadata editing
2. Client-side validation implementation
3. Integration with external systems for metadata synchronization
4. Advanced metadata search capabilities
5. Metadata versioning or history tracking
6. Multi-language metadata support