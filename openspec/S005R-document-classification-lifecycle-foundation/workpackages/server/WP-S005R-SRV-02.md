# Work Package WP-S005R-SRV-02: Blank Schema Package Creation

## Objective

Implement server-side functionality for creating blank schema packages from scratch as defined in the S-005R specification, including validation of package details and generation of required artifact files.

## Specification Coverage

- Section 9: Create Schema Package Dialog
- Section 12: Blank Schema Creation - UI Card and Package Details
- Section 13: Blank Schema Server Behavior - Generated Files
- Section 31: Package Metadata Model
- Section 32: Validation Framework - Schema Validation

## Existing Components Impacted

### Domain Layer
- SchemaPackages/SchemaPackageFactory.cs - Extend factory methods for blank package creation
- SchemaPackages/SchemaDefinition.cs - Ensure default empty schema creation
- SchemaPackages/ClassifierDefinition.cs - Ensure default empty classifier creation
- SchemaPackages/SchemaDocumentation.cs - Ensure default empty documentation creation
- SchemaPackages/MappingDefinition.cs - Ensure default empty mapping creation
- SchemaPackages/TestDefinition.cs - Ensure default empty test asset creation

### Application Layer
- SchemaPackages/Catalog/SchemaPackageCommands.cs - Add new command for blank package creation
- SchemaPackages/Catalog/SchemaCatalog.cs - Update allowed actions for new packages
- SchemaPackages/SchemaPackageValidator.cs - Add validation for blank package creation fields

### Infrastructure Layer
- ISchemaPackageRepository.cs - Utilize existing AddAsync for new package storage
- InMemorySchemaPackageRepository.cs - Utilize existing implementation

## APIs Impacted

### New APIs
- `POST /api/schema-packages` - Create a new blank schema package

### Existing APIs (Utilized)
- `GET /api/schema-packages/{id}` - Retrieve newly created package
- Validation endpoints for checking package validity

## DTO Changes

### New DTOs
- CreateBlankPackageRequest - DTO for blank package creation request
  - PackageName (string, required)
  - Description (string, optional)
  - DocumentCategory (string, required)
  - BusinessArea (string, required)
  - Tags (IReadOnlyList<string>, optional)

### Extended DTOs
- SchemaPackageDetailDto - Return complete package information after creation
- SchemaCatalogResponse - Include newly created package in catalog listing

## Model Changes

### SchemaPackageFactory (Extended)
- Add CreateBlankPackage method with validation
- Implement default artifact generation logic:
  - Empty manifest.json equivalent
  - Empty schema.json with default structure
  - Empty classifier.json with default structure
  - Empty mapping.json with default structure
  - Empty validation.json with default structure
  - Default readme.md with section headings
  - Empty test-assets container

### SchemaPackageValidator (Extended)
- Add validation rules for blank package creation:
  - Package Name: Required, 3-100 characters, unique, Regex ^[A-Za-z0-9 _-]{3,100}$
  - Description: Max 500 characters
  - Tags: Maximum 20 tags
  - Document Category: Required
  - Business Area: Required

## Service Changes

### New Services
- BlankPackageCreationService - Dedicated service for blank package creation logic
- PackageNameGenerator - Service for generating unique package IDs from package names

### Extended Services
- SchemaPackageMapper - Update to handle blank package mappings
- SchemaPackageZip - Potentially extend for blank package export if needed

## Repository Changes

### ISchemaPackageRepository
- Utilize existing AddAsync method for storing new blank packages

### InMemorySchemaPackageRepository
- Utilize existing implementation for storing new blank packages

## Storage Changes

### Artifact Generation
- Implement logic to generate default artifacts upon blank package creation:
  - schema.json: `{ "fields": [] }`
  - classifier.json: `{ "rules": [] }`
  - mapping.json: `{ "mappings": [] }`
  - validation.json: `{ "rules": [] }`
  - readme.md: Default markdown with section headings
  - test-assets: Empty container for future test files

## Validation Rules

### New Validation Rules
- Package Name:
  - Required
  - 3-100 characters
  - Unique within system
  - Regex validation: ^[A-Za-z0-9 _-]{3,100}$
- Description:
  - Optional
  - Max 500 characters
- Tags:
  - Optional
  - Maximum 20 tags per package
- Document Category:
  - Required
- Business Area:
  - Required

### Existing Validation (Maintained)
- PackageId uniqueness validation
- Schema structure validation
- Classifier structure validation
- Mapping structure validation

## Acceptance Criteria

1. New POST /api/schema-packages endpoint implemented for blank package creation
2. CreateBlankPackageRequest DTO defined with required fields
3. SchemaPackageFactory extended with CreateBlankPackage method
4. Default artifact generation logic implemented for all required files
5. Package name validation implemented with regex and uniqueness checks
6. Package metadata validation implemented for description, category, business area, tags
7. New blank packages created with default disabled status
8. New packages assigned TenantDefined source
9. Package version initialized to "1.0.0"
10. Schema version initialized appropriately
11. Created packages stored via existing repository interface
12. Unit tests implemented for blank package creation functionality
13. Integration tests implemented for API endpoint
14. Validation tests implemented for all new validation rules
15. Backward compatibility maintained with existing package creation

## Dependencies

1. WP-S005R-SRV-00 Current Implementation Analysis completed
2. WP-S005R-SRV-01 Package Metadata & Catalog Model implemented
3. Existing schema package infrastructure available
4. S-005R specification requirements understood

## Risks

### Technical Risks
1. **Default Artifact Generation Complexity** - Risk of complexity in generating appropriate default artifacts that comply with validation rules
2. **Package Name Uniqueness Validation** - Risk of performance impact with uniqueness validation across large package collections
3. **Validation Rule Conflicts** - Risk of conflicts between new validation rules and existing package validation logic

### Business Risks
1. **Increased Package Creation Time** - Risk of slower package creation due to default artifact generation
2. **Storage Overhead** - Risk of increased storage requirements with generated default artifacts
3. **User Experience Impact** - Risk of poor user experience if package creation fails due to validation errors

## Out Of Scope

1. UI implementation for Create Schema Package Dialog
2. Client-side validation implementation
3. Integration with external systems during package creation
4. Advanced package templating beyond blank package creation
5. Multi-language support for generated default artifacts
6. Package creation workflow notifications
7. Package creation analytics or telemetry