# Work Package WP-S005R-SRV-04: Classifier Artifact Management

## Objective

Enhance server-side classifier artifact management capabilities to support individual classifier rule retrieval and update operations as defined in the S-005R specification, including keyword management, regex pattern validation, and confidence rule configuration.

## Specification Coverage

- Section 26: Classifier Tab - Initial State and Add Rule Dialog
- Section 34: Required APIs - Classifier Endpoints
- Section 32: Validation Framework - Classifier Validation

## Existing Components Impacted

### Domain Layer
- SchemaPackages/ClassifierDefinition.cs - Enhance with additional classifier rule management
- SchemaPackages/KeywordDefinition.cs - Potentially extend with enhanced keyword properties
- SchemaPackages/ConfidenceRuleDefinition.cs - Potentially extend with enhanced rule properties
- SchemaPackages/LlmEscalationDefinition.cs - Potentially extend with enhanced LLM properties
- SchemaPackages/ClassifierDefinitionChecks.cs - Extend validation rules

### Application Layer
- SchemaPackages/Catalog/SchemaPackageCommands.cs - Extend with classifier-specific commands
- SchemaPackages/SchemaPackageValidator.cs - Extend with classifier-specific validation

### Infrastructure Layer
- ISchemaPackageRepository.cs - Utilize existing repository for classifier updates
- InMemorySchemaPackageRepository.cs - Utilize existing implementation

## APIs Impacted

### Existing APIs (Enhanced)
- `GET /api/schema-packages/{id}/classifier` - Retrieve classifier.json artifact
- `PUT /api/schema-packages/{id}/classifier` - Update classifier.json artifact

### New APIs
- `POST /api/schema-packages/{id}/classifier/keywords` - Add individual keyword to classifier
- `DELETE /api/schema-packages/{id}/classifier/keywords/{keywordId}` - Remove individual keyword from classifier
- `PATCH /api/schema-packages/{id}/classifier/keywords/{keywordId}` - Update individual keyword properties
- `POST /api/schema-packages/{id}/classifier/patterns` - Add individual regex pattern to classifier
- `DELETE /api/schema-packages/{id}/classifier/patterns/{patternId}` - Remove individual regex pattern from classifier
- `POST /api/schema-packages/{id}/classifier/rules` - Add individual confidence rule to classifier
- `DELETE /api/schema-packages/{id}/classifier/rules/{ruleId}` - Remove individual confidence rule from classifier
- `PATCH /api/schema-packages/{id}/classifier/rules/{ruleId}` - Update individual confidence rule properties
- `PATCH /api/schema-packages/{id}/classifier/llm` - Update LLM escalation settings

## DTO Changes

### Extended DTOs
- ClassifierDefinition - Potentially extend with additional classifier rule properties
- KeywordDefinition - Potentially extend with new properties:
  - Term (string) - Already exists
  - Weight (double?) - Already exists
  - Description (string) - New property for keyword description
  - Category (string) - New property for keyword categorization
- ConfidenceRuleDefinition - Potentially extend with new properties:
  - Name (string) - Already exists
  - Weight (double) - Already exists
  - Description (string) - New property for rule description
  - Enabled (bool) - New property for rule activation status
- LlmEscalationDefinition - Potentially extend with new properties:
  - Enabled (bool) - Already exists
  - Threshold (double) - Already exists
  - Provider (string) - Already exists
  - Model (string) - New property for LLM model specification
  - PromptTemplate (string) - New property for custom prompt template

### New DTOs
- AddKeywordRequest - DTO for adding new keyword to classifier
- UpdateKeywordRequest - DTO for updating keyword properties
- AddPatternRequest - DTO for adding new regex pattern to classifier
- AddConfidenceRuleRequest - DTO for adding new confidence rule to classifier
- UpdateConfidenceRuleRequest - DTO for updating confidence rule properties
- UpdateLlmEscalationRequest - DTO for updating LLM escalation settings

## Model Changes

### ClassifierDefinition (Extended)
- Ensure support for at least one classifier rule requirement
- Add validation for minimum rule count

### KeywordDefinition (Extended)
- Add support for keyword description
- Add support for keyword categorization
- Add validation for enhanced keyword properties

### ConfidenceRuleDefinition (Extended)
- Add support for rule description
- Add support for rule activation status
- Add validation for enhanced rule properties

### LlmEscalationDefinition (Extended)
- Add support for LLM model specification
- Add support for custom prompt template
- Add validation for enhanced LLM properties

## Service Changes

### Extended Services
- ClassifierDefinitionChecks - Extend with validation for new classifier rule types
- SchemaPackageValidator - Extend with classifier-specific validation rules

### New Services
- ClassifierRuleManagementService - Dedicated service for classifier rule-level operations
- KeywordValidationService - Service for validating keyword properties
- ConfidenceRuleValidationService - Service for validating confidence rule properties
- LlmEscalationValidationService - Service for validating LLM escalation properties

## Repository Changes

### ISchemaPackageRepository
- Utilize existing SaveAsync method for classifier updates
- No changes required to interface

### InMemorySchemaPackageRepository
- Utilize existing implementation for classifier updates
- No changes required to implementation

## Storage Changes

### Existing Storage
- Classifier artifacts continue to be stored as part of SchemaPackage serialization
- No changes required to storage mechanisms
- Version control maintained through existing package versioning

## Validation Rules

### Extended Validation Rules
- At Least One Rule Requirement:
  - Classifier must contain at least one keyword, regex pattern, or confidence rule
- Keyword Validation:
  - Term: Required, non-empty
  - Weight: Between 0.0 and 1.0 when provided
  - Description: Optional, max 500 characters
  - Category: Optional, max 100 characters
- Regex Pattern Validation:
  - Pattern: Required, non-empty
  - Valid regex syntax
  - Max 1000 characters
- Confidence Rule Validation:
  - Name: Required, unique within classifier
  - Weight: Between -1.0 and 1.0
  - Description: Optional, max 500 characters
  - Enabled: Boolean value
- LLM Escalation Validation:
  - Enabled: Boolean value
  - Threshold: Between 0.0 and 1.0 when enabled
  - Provider: Required when enabled, max 100 characters
  - Model: Optional, max 100 characters
  - PromptTemplate: Optional, max 5000 characters

### Existing Validation (Maintained)
- Classifier structure validation
- Regex pattern compilation validation
- Threshold validation
- LLM escalation validation

## Acceptance Criteria

1. GET /api/schema-packages/{id}/classifier endpoint returns complete classifier artifact
2. PUT /api/schema-packages/{id}/classifier endpoint updates complete classifier artifact with validation
3. Individual classifier rule management endpoints implemented:
   - POST /api/schema-packages/{id}/classifier/keywords for adding keywords
   - DELETE /api/schema-packages/{id}/classifier/keywords/{keywordId} for removing keywords
   - PATCH /api/schema-packages/{id}/classifier/keywords/{keywordId} for updating keywords
   - POST /api/schema-packages/{id}/classifier/patterns for adding regex patterns
   - DELETE /api/schema-packages/{id}/classifier/patterns/{patternId} for removing regex patterns
   - POST /api/schema-packages/{id}/classifier/rules for adding confidence rules
   - DELETE /api/schema-packages/{id}/classifier/rules/{ruleId} for removing confidence rules
   - PATCH /api/schema-packages/{id}/classifier/rules/{ruleId} for updating confidence rules
   - PATCH /api/schema-packages/{id}/classifier/llm for updating LLM escalation settings
4. Enhanced classifier rule validation implemented for all new properties
5. Minimum one rule requirement validation
6. Keyword validation including term, weight, description, category
7. Regex pattern validation including syntax and length
8. Confidence rule validation including name, weight, description, enabled status
9. LLM escalation validation including enabled status, threshold, provider, model, prompt template
10. Enhanced classifier validation integrated with existing package validation
11. Version control maintained through existing package versioning system
12. Unit tests implemented for all new classifier management functionality
13. Integration tests implemented for all classifier API endpoints
14. Validation tests implemented for all new validation rules
15. Backward compatibility maintained with existing classifier operations

## Dependencies

1. WP-S005R-SRV-00 Current Implementation Analysis completed
2. WP-S005R-SRV-01 Package Metadata & Catalog Model implemented
3. WP-S005R-SRV-03 Schema Artifact Management implemented
4. Existing schema package infrastructure available
5. S-005R specification requirements understood

## Risks

### Technical Risks
1. **Complex Classifier Rule Implementation** - Risk of complexity in implementing and validating complex classifier rules
2. **Validation Performance Impact** - Risk of performance degradation with enhanced classifier validation rules
3. **LLM Escalation Integration Complexity** - Risk of complexity in implementing LLM escalation settings without actual LLM integration

### Business Risks
1. **Increased API Complexity** - Risk of overly complex API surface with individual classifier rule management endpoints
2. **Data Integrity Concerns** - Risk of data integrity issues with granular classifier rule updates
3. **User Experience Impact** - Risk of poor user experience if classifier rule validation is too restrictive

## Out Of Scope

1. UI implementation for Classifier Tab and Add Rule Dialog
2. Client-side validation implementation
3. Integration with external LLM providers
4. Advanced classifier rule comparison or diff capabilities
5. Classifier rule version history or rollback functionality
6. Multi-language classifier rule labels or descriptions
7. Classifier rule-level permissions or access control
8. Classifier rule visualization or diagramming capabilities
9. Automated classifier rule suggestions
10. Classifier rule testing or simulation capabilities