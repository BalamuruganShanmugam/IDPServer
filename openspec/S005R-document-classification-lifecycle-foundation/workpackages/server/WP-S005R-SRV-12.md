# Work Package WP-S005R-SRV-12: Administrative APIs

## Objective

Implement enhanced server-side administrative APIs as defined in the S-005R specification, including package lifecycle management, bulk operations, and system monitoring capabilities.

## Specification Coverage

- Section 34: Required APIs - Administrative Endpoints
- Section 31: Package Metadata Model
- Section 35: Mandatory Enterprise UX

## Existing Components Impacted

### Domain Layer
- SchemaPackages/SchemaPackage.cs - Enhance with administrative operations
- SchemaPackages/PackageMetadata.cs - Extend with administrative metadata
- SchemaPackages/SchemaPackageFactory.cs - Extend with administrative operations

### Application Layer
- SchemaPackages/Catalog/SchemaPackageCommands.cs - Extend with administrative commands
- SchemaPackages/Catalog/SchemaCatalog.cs - Extend with administrative operations
- SchemaPackages/SchemaPackageValidator.cs - Extend with administrative validation

### Infrastructure Layer
- ISchemaPackageRepository.cs - Utilize for administrative operations
- InMemorySchemaPackageRepository.cs - Utilize existing implementation

## APIs Impacted

### New APIs
- `GET /api/admin/packages` - List all packages with administrative details
- `GET /api/admin/packages/{id}` - Get package with administrative details
- `POST /api/admin/packages/bulk-enable` - Bulk enable packages
- `POST /api/admin/packages/bulk-disable` - Bulk disable packages
- `POST /api/admin/packages/bulk-archive` - Bulk archive packages
- `POST /api/admin/packages/bulk-restore` - Bulk restore packages
- `GET /api/admin/packages/archived` - List archived packages
- `DELETE /api/admin/packages/{id}/purge` - Permanently delete (purge) archived package
- `GET /api/admin/system/stats` - Get system statistics
- `GET /api/admin/system/health` - Get system health status
- `POST /api/admin/system/maintenance` - Perform system maintenance
- `GET /api/admin/users/{userId}/packages` - Get packages for specific user
- `POST /api/admin/packages/{id}/ownership` - Transfer package ownership

## DTO Changes

### New DTOs
- AdminPackageSummaryDto - DTO for administrative package summary:
  - Id (string) - Package ID
  - Name (string) - Package name
  - Version (string) - Package version
  - Status (string) - Package status (Enabled, Disabled, Archived)
  - Source (string) - Package source (System, TenantDefined)
  - Owner (string) - Package owner
  - CreatedDate (DateTimeOffset) - When package was created
  - ModifiedDate (DateTimeOffset) - When package was last modified
  - LastUsedDate (DateTimeOffset?) - When package was last used
  - UsageCount (int) - How many times package was used
- AdminPackageDetailDto - DTO for administrative package detail:
  - Summary (AdminPackageSummaryDto) - Package summary
  - SchemaFields (int) - Number of schema fields
  - ClassifierRules (int) - Number of classifier rules
  - MappingEntries (int) - Number of mapping entries
  - TestCases (int) - Number of test cases
  - DocumentationSections (int) - Number of documentation sections
  - ValidationRules (int) - Number of validation rules
  - Dependencies (IReadOnlyList<string>) - Package dependencies
  - References (IReadOnlyList<string>) - Packages referencing this package
- AdminPackageListResponse - DTO for administrative package list:
  - Items (IReadOnlyList<AdminPackageSummaryDto>) - List of packages
  - TotalCount (int) - Total number of packages
  - FilteredCount (int) - Number of packages matching filter
- BulkOperationRequest - DTO for bulk operations:
  - PackageIds (IReadOnlyList<string>) - Package IDs to operate on
  - AllMatchingFilter (bool) - Operate on all packages matching filter
  - Filter (PackageFilter) - Filter criteria if using AllMatchingFilter
- BulkOperationResponse - DTO for bulk operation response:
  - SuccessCount (int) - Number of successful operations
  - FailureCount (int) - Number of failed operations
  - Failures (IReadOnlyList<BulkOperationFailure>) - Details of failed operations
- BulkOperationFailure - DTO for bulk operation failure:
  - PackageId (string) - Package ID that failed
  - ErrorMessage (string) - Error message
- SystemStatsDto - DTO for system statistics:
  - TotalPackages (int) - Total number of packages
  - ActivePackages (int) - Number of active packages
  - ArchivedPackages (int) - Number of archived packages
  - SystemPackages (int) - Number of system packages
  - TenantPackages (int) - Number of tenant packages
  - TotalSchemaFields (int) - Total number of schema fields
  - TotalClassifierRules (int) - Total number of classifier rules
  - TotalMappingEntries (int) - Total number of mapping entries
  - TotalTestCases (int) - Total number of test cases
  - LastMaintenance (DateTimeOffset?) - When last maintenance was performed
- SystemHealthDto - DTO for system health:
  - Status (string) - Overall system status (Healthy, Degraded, Unhealthy)
  - Components (Dictionary<string, ComponentHealth>) - Health of individual components
  - LastChecked (DateTimeOffset) - When health was last checked
- ComponentHealth - DTO for component health:
  - Status (string) - Component status (Healthy, Degraded, Unhealthy)
  - Message (string) - Health message
  - LastChecked (DateTimeOffset) - When component was last checked
- MaintenanceRequest - DTO for maintenance request:
  - Operations (IReadOnlyList<MaintenanceOperation>) - Maintenance operations to perform
- MaintenanceOperation - Enumeration of maintenance operations:
  - CleanupArchived = 0
  - ReindexPackages = 1
  - ValidateIntegrity = 2
  - UpdateStatistics = 3
- PackageFilter - DTO for package filtering:
  - Source (string) - Filter by source
  - Status (string) - Filter by status
  - Owner (string) - Filter by owner
  - CreatedAfter (DateTimeOffset?) - Filter by creation date
  - ModifiedAfter (DateTimeOffset?) - Filter by modification date
  - UsedAfter (DateTimeOffset?) - Filter by usage date
  - SearchTerm (string) - Search term for name/description

## Model Changes

### SchemaPackage (Extended)
- Add administrative metadata:
  - Owner (string) - Package owner
  - LastUsedDate (DateTimeOffset?) - When package was last used
  - UsageCount (int) - How many times package was used
- Extend constructor to accept administrative parameters

### PackageMetadata (Extended)
- Add administrative metadata:
  - Owner (string) - Package owner
  - LastUsedDate (DateTimeOffset?) - When package was last used
  - UsageCount (int) - How many times package was used

### SchemaPackageFactory (Extended)
- Add administrative operation methods
- Implement bulk operation logic
- Implement system statistics calculation

## Service Changes

### Extended Services
- SchemaPackageMapper - Extend with administrative metadata mapping
- SchemaPackageValidator - Extend with administrative validation

### New Services
- AdminPackageService - Dedicated service for administrative package operations
- BulkOperationService - Service for bulk package operations
- SystemStatsService - Service for calculating system statistics
- SystemHealthService - Service for monitoring system health
- MaintenanceService - Service for performing system maintenance
- OwnershipTransferService - Service for transferring package ownership

## Repository Changes

### ISchemaPackageRepository
- Extend with administrative operations:
  - ListWithStatsAsync - List packages with usage statistics
  - UpdateStatsAsync - Update package usage statistics
  - PurgeAsync - Permanently delete archived package
- No changes required to existing interface methods

### InMemorySchemaPackageRepository
- Extend implementation with administrative operations:
  - ListWithStatsAsync implementation
  - UpdateStatsAsync implementation
  - PurgeAsync implementation
- No changes required to existing implementation

## Storage Changes

### Existing Storage
- Administrative metadata stored as part of existing SchemaPackage serialization
- No changes required to storage mechanisms
- Version control maintained through existing package versioning

### New Storage
- System statistics calculated dynamically
- Health status calculated dynamically
- No persistent storage of administrative data outside packages

## Validation Rules

### New Validation Rules
- Administrative Operation Validation:
  - User must have administrative privileges
  - Package IDs must exist and be accessible
  - Bulk operations must not exceed system limits
  - Filter criteria must be valid
- Package Ownership Validation:
  - Current user must be owner or administrator
  - New owner must be valid user
  - Ownership transfer must not violate system policies
- System Maintenance Validation:
  - User must have system administrator privileges
  - Maintenance operations must be supported
  - Maintenance must not interfere with active operations
- Health Monitoring Validation:
  - Health checks must not impact system performance
  - Component health must be accurately reported
- Statistics Calculation Validation:
  - Statistics must be calculated efficiently
  - Statistics must be accurate

### Existing Validation (Maintained)
- PackageId validation
- Schema structure validation
- Classifier validation
- Mapping validation
- Test asset validation
- Documentation validation

## Acceptance Criteria

1. GET /api/admin/packages endpoint lists all packages with administrative details
2. GET /api/admin/packages/{id} endpoint gets package with administrative details
3. POST /api/admin/packages/bulk-enable endpoint bulk enables packages
4. POST /api/admin/packages/bulk-disable endpoint bulk disables packages
5. POST /api/admin/packages/bulk-archive endpoint bulk archives packages
6. POST /api/admin/packages/bulk-restore endpoint bulk restores packages
7. GET /api/admin/packages/archived endpoint lists archived packages
8. DELETE /api/admin/packages/{id}/purge endpoint permanently deletes archived package
9. GET /api/admin/system/stats endpoint gets system statistics
10. GET /api/admin/system/health endpoint gets system health status
11. POST /api/admin/system/maintenance endpoint performs system maintenance
12. GET /api/admin/users/{userId}/packages endpoint gets packages for specific user
13. POST /api/admin/packages/{id}/ownership endpoint transfers package ownership
14. Enhanced administrative validation implemented for all new operations
15. User authorization validation including administrative privileges
16. Package ownership validation including transfer restrictions
17. System maintenance validation including operation support
18. Health monitoring validation including accurate reporting
19. Statistics calculation validation including efficiency and accuracy
20. Unit tests implemented for all new administrative functionality
21. Integration tests implemented for all administrative API endpoints
22. Validation tests implemented for all new validation rules
23. Backward compatibility maintained with existing operations
24. Administrative APIs secured with appropriate authorization

## Dependencies

1. WP-S005R-SRV-00 Current Implementation Analysis completed
2. WP-S005R-SRV-01 Package Metadata & Catalog Model implemented
3. Existing schema package infrastructure available
4. S-005R specification requirements understood
5. Authorization system implemented and functional

## Risks

### Technical Risks
1. **Complex Bulk Operations** - Risk of complexity in implementing efficient bulk operations without impacting system performance
2. **Security Vulnerabilities** - Risk of security vulnerabilities with powerful administrative APIs
3. **Performance Impact** - Risk of performance degradation with system statistics and health monitoring

### Business Risks
1. **Privilege Escalation** - Risk of privilege escalation through administrative APIs
2. **Data Loss** - Risk of accidental data loss through purge operations
3. **System Downtime** - Risk of system downtime through maintenance operations
4. **Compliance Violations** - Risk of compliance violations through ownership transfers

## Out Of Scope

1. UI implementation for Administrative APIs
2. Client-side validation implementation
3. Integration with external monitoring systems
4. Advanced administrative workflow notifications
5. Administrative analytics or telemetry
6. Cross-tenant administrative operations
7. Administrative API rate limiting
8. Administrative API caching