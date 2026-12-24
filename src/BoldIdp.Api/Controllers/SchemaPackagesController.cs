using System.Security.Claims;
using Asp.Versioning;
using BoldIdp.Api.Services;
using BoldIdp.Application.Identity;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace BoldIdp.Api.Controllers;

/// <summary>Schema package administration (S-005R). Governance (CanEdit, AllowedActions) is computed by the server.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/schema-packages")]
[Produces("application/json", "application/problem+json")]
public sealed class SchemaPackagesController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly SchemaPackageValidationOptions _limits;

    public SchemaPackagesController(IMediator mediator, IOptions<SchemaPackageValidationOptions> limits)
    {
        _mediator = mediator;
        _limits = limits.Value;
    }

    private bool CanManage => User.HasClaim(SchemaPermissions.ClaimType, SchemaPermissions.Manage);

    private bool CanManageDestinations =>
        User.HasClaim(BoldIdp.Application.EmailIntake.EmailIntakePermissions.ClaimType, BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage);

    private string ActorId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub") ?? "unknown";

    /// <summary>The package version the caller edited, from If-Match (quotes and a weak prefix are ignored).</summary>
    private string? ExpectedVersion
    {
        get
        {
            var raw = Request.Headers.IfMatch.ToString().Trim();
            if (raw.StartsWith("W/", StringComparison.Ordinal)) raw = raw[2..];
            raw = raw.Trim('"');
            return raw.Length == 0 ? null : raw;
        }
    }

    /// <summary>True when the caller sent <c>X-Confirm-Breaking-Changes: true</c> to accept removed, renamed or retyped fields.</summary>
    private bool ConfirmBreakingChanges => string.Equals(Request.Headers["X-Confirm-Breaking-Changes"].ToString(), "true", StringComparison.OrdinalIgnoreCase);

    [HttpPost(Name = "CreateSchemaPackage")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateBlankPackageRequest body, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new CreateBlankPackageCommand(body, CanManage), cancellationToken);
        if (result.Outcome != SchemaPackageOutcome.Success) return ToResult(result);
        await AuditSchemaAsync(AdminAuditActions.SchemaCreated, result.Package, null, cancellationToken);
        SetETag(result.Package!);
        return CreatedAtRoute("GetSchemaPackage", new { version = "1.0", packageId = result.Package!.Summary.Id }, result.Package);
    }

    // ---- Read -------------------------------------------------------------------------------------------------

    /// <summary>Lists schema packages with source, status, versions, field and rule counts, and allowed actions. Archived packages are listed only on request.</summary>
    [HttpGet(Name = "GetSchemaCatalog")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(SchemaCatalogResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<SchemaCatalogResponse>> GetCatalog([FromQuery] bool includeArchived = false, CancellationToken cancellationToken = default) =>
        Ok(await _mediator.Send(new GetSchemaCatalogQuery(CanManage, includeArchived), cancellationToken));

    /// <summary>Returns one package with metadata, governance and its artifacts. The ETag is the package version; send it back as If-Match when saving.</summary>
    [HttpGet("{packageId}", Name = "GetSchemaPackage")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SchemaPackageDetailDto>> GetPackage(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);
        return Ok(result);
    }

    // ---- Save: one endpoint per artifact, plus a package-wide save ---------------------------------------------

    /// <summary>Returns schema.json only.</summary>
    [HttpGet("{packageId}/schema", Name = "GetSchemaArtifact")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(BoldIdp.Domain.SchemaPackages.SchemaDefinition), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BoldIdp.Domain.SchemaPackages.SchemaDefinition>> GetSchema(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);
        return Ok(result.Schema);
    }

    /// <summary>
    /// Saves schema.json only. <paramref name="renameColumns"/> lists the database destinations whose columns are renamed with their
    /// fields (offered by the impact preview; needs Integrations.Manage).
    /// </summary>
    [HttpPut("{packageId}/schema", Name = "SaveSchemaArtifact")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SaveSchema(string packageId, [FromBody] BoldIdp.Domain.SchemaPackages.SchemaDefinition body,
        [FromServices] BoldIdp.Application.SchemaPackages.SchemaChangeService changes, [FromQuery] string[]? notRenamed, CancellationToken ct,
        [FromQuery] Guid[]? renameColumns = null) =>
        SaveAndAuditAsync(packageId, new SchemaArtifactChange(body), ct, changes, notRenamed, renameColumns);

    /// <summary>
    /// What saving this schema would change across the application, without saving: the field changes, each destination whose field
    /// mapping follows them, and how many documents under review are processed again. <paramref name="notRenamed"/> lists old field
    /// paths that are a removal plus a new field rather than a rename.
    /// </summary>
    [HttpPost("{packageId}/schema/impact", Name = "PreviewSchemaChangeImpact")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(BoldIdp.Application.SchemaPackages.SchemaChangeImpact), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SchemaChangeImpact(string packageId, [FromBody] BoldIdp.Domain.SchemaPackages.SchemaDefinition body,
        [FromServices] BoldIdp.Application.SchemaPackages.SchemaChangeService changes, [FromQuery] string[]? notRenamed, CancellationToken ct)
    {
        var impact = await changes.PreviewAsync(packageId, body, notRenamed ?? [], ct, CanManageDestinations);
        return impact is null ? NotFound() : Ok(impact);
    }

    /// <summary>
    /// Documents that use the package's schema now: under review (and open by a reviewer) and still processing. Shown before the package
    /// is disabled or deleted; those documents finish with the package's last definition.
    /// </summary>
    [HttpGet("{packageId}/usage", Name = "GetSchemaPackageUsage")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(BoldIdp.Application.SchemaPackages.PackageUsage), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Usage(string packageId, [FromServices] BoldIdp.Application.SchemaPackages.SchemaChangeService changes, CancellationToken ct)
    {
        var usage = await changes.UsageAsync(packageId, ct);
        return usage is null ? NotFound() : Ok(usage);
    }

    /// <summary>Documents a schema change sent back for processing that have not finished yet; optionally for one schema.</summary>
    [HttpGet("reprocessing", Name = "GetSchemaChangeReprocessing")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<BoldIdp.Application.SchemaPackages.ReprocessingDocument>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Reprocessing([FromServices] BoldIdp.Application.SchemaPackages.SchemaChangeService changes, [FromQuery] string? schemaName, CancellationToken ct) =>
        Ok(await changes.ReprocessingAsync(string.IsNullOrWhiteSpace(schemaName) ? null : schemaName, ct));

    /// <summary>Returns the business rules of schema.json. Missing rules load as an empty list.</summary>
    [HttpGet("{packageId}/schema/rules", Name = "GetSchemaRules")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<BoldIdp.Domain.SchemaPackages.SchemaRuleDefinition>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<BoldIdp.Domain.SchemaPackages.SchemaRuleDefinition>>> GetSchemaRules(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);
        return Ok(result.Schema.Rules);
    }

    /// <summary>Replaces the business rules of schema.json (fields untouched). Requires If-Match.</summary>
    [HttpPut("{packageId}/schema/rules", Name = "SaveSchemaRules")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SaveSchemaRules(string packageId, [FromBody] IReadOnlyList<BoldIdp.Domain.SchemaPackages.SchemaRuleDefinition> body, CancellationToken ct) =>
        SaveAsync(packageId, new SchemaRulesArtifactChange(body), ct);

    /// <summary>Executes the schema rules against supplied field values and returns the validation result.</summary>
    [HttpPost("{packageId}/validate/rules", Name = "ExecuteSchemaRules")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(BoldIdp.Domain.SchemaPackages.ValidationResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ExecuteSchemaRules(string packageId, [FromBody] ExecuteSchemaRulesRequest? body, CancellationToken ct)
    {
        var result = await _mediator.Send(new ExecuteSchemaRulesQuery(packageId, body ?? new ExecuteSchemaRulesRequest(null), User.Identity?.Name), ct);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpPost("{packageId}/schema/fields", Name = "AddSchemaField")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> AddSchemaField(string packageId, [FromBody] AddSchemaFieldRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new AddSchemaFieldArtifactChange(body), ct);

    [HttpPatch("{packageId}/schema/fields/{fieldId}", Name = "UpdateSchemaField")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UpdateSchemaField(string packageId, string fieldId, [FromBody] UpdateSchemaFieldRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new UpdateSchemaFieldArtifactChange(fieldId, body), ct);

    [HttpDelete("{packageId}/schema/fields/{fieldId}", Name = "RemoveSchemaField")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RemoveSchemaField(string packageId, string fieldId, CancellationToken ct) =>
        SaveAsync(packageId, new RemoveSchemaFieldArtifactChange(fieldId), ct);

    /// <summary>Returns classifier.json only.</summary>
    [HttpGet("{packageId}/classifier", Name = "GetClassifierArtifact")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(BoldIdp.Domain.SchemaPackages.ClassifierDefinition), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BoldIdp.Domain.SchemaPackages.ClassifierDefinition>> GetClassifier(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);
        return Ok(result.Classifier);
    }

    /// <summary>Saves classifier.json only.</summary>
    [HttpPut("{packageId}/classifier", Name = "SaveClassifierArtifact")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public Task<IActionResult> SaveClassifier(string packageId, [FromBody] ClassifierDto body, CancellationToken ct)
    {
        var (classifier, errors) = ClassifierDtoMapper.ToDefinition(body);
        return classifier is null
            ? Task.FromResult(Problem(StatusCodes.Status422UnprocessableEntity, "Invalid", errors, null))
            : SaveAsync(packageId, new ClassifierArtifactChange(classifier), ct);
    }

    [HttpPost("{packageId}/classifier/keywords", Name = "AddClassifierKeyword")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> AddClassifierKeyword(string packageId, [FromBody] AddKeywordRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new AddClassifierKeywordArtifactChange(body), ct);

    [HttpPatch("{packageId}/classifier/keywords/{keywordId}", Name = "UpdateClassifierKeyword")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UpdateClassifierKeyword(string packageId, string keywordId, [FromBody] UpdateKeywordRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new UpdateClassifierKeywordArtifactChange(keywordId, body), ct);

    [HttpDelete("{packageId}/classifier/keywords/{keywordId}", Name = "RemoveClassifierKeyword")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RemoveClassifierKeyword(string packageId, string keywordId, CancellationToken ct) =>
        SaveAsync(packageId, new RemoveClassifierKeywordArtifactChange(keywordId), ct);

    [HttpPost("{packageId}/classifier/patterns", Name = "AddClassifierPattern")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> AddClassifierPattern(string packageId, [FromBody] AddPatternRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new AddClassifierPatternArtifactChange(body), ct);

    [HttpDelete("{packageId}/classifier/patterns/{patternId}", Name = "RemoveClassifierPattern")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RemoveClassifierPattern(string packageId, string patternId, CancellationToken ct) =>
        SaveAsync(packageId, new RemoveClassifierPatternArtifactChange(patternId), ct);

    [HttpPost("{packageId}/classifier/rules", Name = "AddClassifierRule")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> AddClassifierRule(string packageId, [FromBody] AddConfidenceRuleRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new AddClassifierRuleArtifactChange(body), ct);

    [HttpPatch("{packageId}/classifier/rules/{ruleId}", Name = "UpdateClassifierRule")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UpdateClassifierRule(string packageId, string ruleId, [FromBody] UpdateConfidenceRuleRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new UpdateClassifierRuleArtifactChange(ruleId, body), ct);

    [HttpDelete("{packageId}/classifier/rules/{ruleId}", Name = "RemoveClassifierRule")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RemoveClassifierRule(string packageId, string ruleId, CancellationToken ct) =>
        SaveAsync(packageId, new RemoveClassifierRuleArtifactChange(ruleId), ct);

    [HttpPatch("{packageId}/classifier/llm", Name = "UpdateClassifierLlm")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UpdateClassifierLlm(string packageId, [FromBody] UpdateLlmEscalationRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new UpdateClassifierLlmArtifactChange(body), ct);

    /// <summary>Returns the complete mapping artifact (mappings/*.json).</summary>
    [HttpGet("{packageId}/mapping", Name = "GetMappingArtifact")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<BoldIdp.Domain.SchemaPackages.MappingDefinition>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<BoldIdp.Domain.SchemaPackages.MappingDefinition>>> GetMapping(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);
        return Ok(result.Mappings);
    }

    /// <summary>Saves the mapping artifact (mappings/*.json) only.</summary>
    [HttpPut("{packageId}/mapping", Name = "SaveMappingArtifact")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SaveMapping(string packageId, [FromBody] IReadOnlyList<BoldIdp.Domain.SchemaPackages.MappingDefinition> body, CancellationToken ct) =>
        SaveAsync(packageId, new MappingArtifactChange(body), ct);

    /// <summary>Adds an individual mapping entry to a destination.</summary>
    [HttpPost("{packageId}/mapping/entries", Name = "AddMappingEntry")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> AddMappingEntry(string packageId, [FromBody] AddMappingEntryRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new AddMappingEntryArtifactChange(body), ct);

    /// <summary>Removes one mapping entry. entryId format: {destination}:{index} (for example SAP:0).</summary>
    [HttpDelete("{packageId}/mapping/entries/{entryId}", Name = "RemoveMappingEntry")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RemoveMappingEntry(string packageId, string entryId, CancellationToken ct)
    {
        try
        {
            var (destination, index) = ParseEntryId(entryId);
            return SaveAsync(packageId, new RemoveMappingEntryArtifactChange(destination, index), ct);
        }
        catch (ArgumentException ex)
        {
            return Task.FromResult<IActionResult>(BadRequest(new ProblemDetails { Title = "Invalid entry id", Detail = ex.Message, Status = StatusCodes.Status400BadRequest }));
        }
    }

    /// <summary>Updates one mapping entry. entryId format: {destination}:{index} (for example SAP:0).</summary>
    [HttpPatch("{packageId}/mapping/entries/{entryId}", Name = "UpdateMappingEntry")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UpdateMappingEntry(string packageId, string entryId, [FromBody] UpdateMappingEntryRequest body, CancellationToken ct)
    {
        try
        {
            var (destination, index) = ParseEntryId(entryId);
            return SaveAsync(packageId, new UpdateMappingEntryArtifactChange(destination, index, body), ct);
        }
        catch (ArgumentException ex)
        {
            return Task.FromResult<IActionResult>(BadRequest(new ProblemDetails { Title = "Invalid entry id", Detail = ex.Message, Status = StatusCodes.Status400BadRequest }));
        }
    }

    /// <summary>Adds a new destination mapping with at least one entry.</summary>
    [HttpPost("{packageId}/mapping/destinations", Name = "AddMappingDestination")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> AddMappingDestination(string packageId, [FromBody] AddMappingDestinationRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new AddMappingDestinationArtifactChange(body), ct);

    /// <summary>Returns the complete validation artifact (validation.json).</summary>
    [HttpGet("{packageId}/validation", Name = "GetValidationArtifact")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<BoldIdp.Domain.SchemaPackages.ValidationRuleDefinition>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<BoldIdp.Domain.SchemaPackages.ValidationRuleDefinition>>> GetValidation(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);
        return Ok(result.ValidationRules);
    }

    /// <summary>Saves validation.json only.</summary>
    /// <remarks>
    /// Request example:
    /// [
    ///   {
    ///     "id": "invoice-required",
    ///     "name": "Invoice Number Required",
    ///     "fieldName": "InvoiceNumber",
    ///     "ruleType": "required",
    ///     "parameters": {},
    ///     "errorMessage": "Invoice number is required",
    ///     "enabled": true,
    ///     "severity": "error"
    ///   }
    /// ]
    /// Success response: updated <see cref="SchemaPackageDetailDto"/>.
    /// Error response example: 422 with ProblemDetails.errors including validation reasons.
    /// </remarks>
    [HttpPut("{packageId}/validation", Name = "SaveValidationArtifact")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SaveValidation(string packageId, [FromBody] System.Text.Json.JsonElement body, CancellationToken ct) =>
        SaveAsync(packageId, new ValidationDocumentArtifactChange(body), ct);

    /// <summary>Returns the validation rules together with the review settings: { "rules": [], "reviewSettings": {} }.</summary>
    [HttpGet("{packageId}/validation/configuration", Name = "GetValidationConfiguration")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(DesignerValidationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetValidationConfiguration(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);
        return Ok(new DesignerValidationDto(result.ValidationRules, result.ReviewSettings!));
    }

    /// <summary>
    /// Returns the Schema Designer configuration in one call: { "classifier": {}, "validation": {}, "exportMapping": {} }.
    /// </summary>
    [HttpGet("{packageId}/designer", Name = "GetSchemaDesignerConfiguration")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(SchemaDesignerConfigurationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDesigner(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);
        return Ok(result.Designer);
    }

    /// <summary>Saves the classifier, validation and export mapping in one call. Parts left out are unchanged. Uses the same If-Match rule as the other saves.</summary>
    [HttpPut("{packageId}/designer", Name = "SaveSchemaDesignerConfiguration")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public Task<IActionResult> SaveDesigner(string packageId, [FromBody] SchemaDesignerConfigurationDto body, CancellationToken ct) =>
        SaveAsync(packageId, new DesignerConfigurationArtifactChange(body), ct);

    /// <summary>
    /// Returns validation in the client contract: { "rules": [{ fieldName, required, validationType, rule, minimumConfidence }], "reviewSettings": {} }.
    /// validationType is None, Regex, Number, Date, Length or List. Rules the client cannot express are not listed and are kept on save.
    /// </summary>
    [HttpGet("{packageId}/validation/client", Name = "GetClientValidation")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(ClientValidationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetClientValidation(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);
        return Ok(ClientValidationTranslator.ToClient(result.ValidationRules, result.ReviewSettings ?? BoldIdp.Domain.SchemaPackages.ReviewSettingsDefinition.Default));
    }

    /// <summary>Saves validation from the client contract. Returns 422 listing every invalid rule. The stored package format is unchanged.</summary>
    [HttpPut("{packageId}/validation/client", Name = "SaveClientValidation")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public Task<IActionResult> SaveClientValidation(string packageId, [FromBody] ClientValidationDto body, CancellationToken ct) =>
        SaveAsync(packageId, new ClientValidationArtifactChange(body), ct);

    /// <summary>Adds a validation rule.</summary>
    [HttpPost("{packageId}/validation/rules", Name = "AddValidationRule")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> AddValidationRule(string packageId, [FromBody] AddValidationRuleRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new AddValidationRuleArtifactChange(body), ct);

    /// <summary>Removes one validation rule by rule id.</summary>
    [HttpDelete("{packageId}/validation/rules/{ruleId}", Name = "RemoveValidationRule")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RemoveValidationRule(string packageId, string ruleId, CancellationToken ct) =>
        SaveAsync(packageId, new RemoveValidationRuleArtifactChange(ruleId), ct);

    /// <summary>Updates one validation rule by rule id.</summary>
    [HttpPatch("{packageId}/validation/rules/{ruleId}", Name = "UpdateValidationRule")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UpdateValidationRule(string packageId, string ruleId, [FromBody] UpdateValidationRuleRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new UpdateValidationRuleArtifactChange(ruleId, body), ct);

    /// <summary>Validates package artifacts and validation rules, and returns errors/warnings/info without mutating state.</summary>
    /// <remarks>
    /// Response example:
    /// {
    ///   "isValid": false,
    ///   "errors": ["Validation rule 'invoice-required' references unknown field 'InvoiceNumber'."],
    ///   "warnings": [],
    ///   "info": []
    /// }
    /// </remarks>
    [HttpPost("{packageId}/validate", Name = "ValidateSchemaPackage")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(ValidatePackageResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ValidatePackage(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new ValidatePackageQuery(packageId), cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    /// <summary>Returns the test-assets artifact (tests/*.json) only.</summary>
    [HttpGet("{packageId}/test-assets", Name = "GetTestAssetsArtifact")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<BoldIdp.Domain.SchemaPackages.TestDefinition>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<BoldIdp.Domain.SchemaPackages.TestDefinition>>> GetTestAssets(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);
        return Ok(result.Tests);
    }

    /// <summary>Saves the test-assets artifact (tests/*.json) only.</summary>
    /// <remarks>
    /// Request example:
    /// [
    ///   {
    ///     "sampleFile": "invoice-001.pdf",
    ///     "id": "invoice-001",
    ///     "name": "Invoice 001",
    ///     "description": "Happy path",
    ///     "expectedFields": ["invoiceNumber", "totalAmount"],
    ///     "expectedClassification": "Invoice",
    ///     "expectedConfidence": 0.95,
    ///     "tags": ["smoke"],
    ///     "enabled": true,
    ///     "expectedJson": "{\"invoiceNumber\":\"INV-001\"}"
    ///   }
    /// ]
    /// </remarks>
    [HttpPut("{packageId}/test-assets", Name = "SaveTestAssetsArtifact")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SaveTestAssets(string packageId, [FromBody] IReadOnlyList<BoldIdp.Domain.SchemaPackages.TestDefinition> body, CancellationToken ct) =>
        SaveAsync(packageId, new TestAssetsArtifactChange(body), ct);

    [HttpPost("{packageId}/test-assets/cases", Name = "AddTestCase")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> AddTestCase(string packageId, [FromBody] AddTestCaseRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new AddTestCaseArtifactChange(body), ct);

    [HttpPatch("{packageId}/test-assets/cases/{caseId}", Name = "UpdateTestCase")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UpdateTestCase(string packageId, string caseId, [FromBody] UpdateTestCaseRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new UpdateTestCaseArtifactChange(caseId, body), ct);

    [HttpDelete("{packageId}/test-assets/cases/{caseId}", Name = "RemoveTestCase")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RemoveTestCase(string packageId, string caseId, CancellationToken ct) =>
        SaveAsync(packageId, new RemoveTestCaseArtifactChange(caseId), ct);

    [HttpGet("{packageId}/test-assets/files", Name = "GetTestAssetFiles")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<BoldIdp.Domain.SchemaPackages.TestAssetFileDefinition>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<BoldIdp.Domain.SchemaPackages.TestAssetFileDefinition>>> GetTestAssetFiles(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);
        return Ok(result.TestAssetFiles);
    }

    [HttpPost("{packageId}/test-assets/files", Name = "UploadTestAssetFile")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UploadTestAssetFile(string packageId, [FromBody] UploadTestAssetRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new UploadTestAssetFileArtifactChange(body, DateTimeOffset.UtcNow), ct);

    [HttpGet("{packageId}/test-assets/files/{fileName}", Name = "DownloadTestAssetFile")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DownloadTestAssetFile(string packageId, string fileName, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        var file = result.TestAssetFiles.FirstOrDefault(x => string.Equals(x.FileName, fileName, StringComparison.OrdinalIgnoreCase));
        if (file is null) return NotFound();
        var bytes = Convert.FromBase64String(file.ContentBase64);
        return File(bytes, "application/octet-stream", file.FileName);
    }

    [HttpPost("{packageId}/test-assets/run", Name = "RunTestAssets")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(RunTestCasesResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RunTestAssets(string packageId, [FromBody] RunTestCasesRequest body, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new RunTestCasesQuery(packageId, body, CanManage), cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpGet("{packageId}/test-assets/results", Name = "GetTestAssetResults")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(RunTestCasesResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTestAssetResults(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetTestResultsQuery(packageId, CanManage), cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    /// <summary>Returns README.md only.</summary>
    [HttpGet("{packageId}/readme", Name = "GetReadmeArtifact")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(SaveReadmeRequest), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SaveReadmeRequest>> GetReadme(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);
        return Ok(new SaveReadmeRequest(result.Documentation.ToMarkdown()));
    }

    /// <summary>Saves README.md only.</summary>
    /// <remarks>
    /// Request example:
    /// {
    ///   "markdown": "## Business Description\n\nUpdated package notes"
    /// }
    /// Success response: updated <see cref="SchemaPackageDetailDto"/>.
    /// Error response example: 422 when markdown sections are invalid.
    /// </remarks>
    [HttpPut("{packageId}/readme", Name = "SaveReadmeArtifact")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SaveReadme(string packageId, [FromBody] SaveReadmeRequest body, CancellationToken ct) =>
        SaveAsync(packageId, new ReadmeArtifactChange(body?.Markdown ?? string.Empty), ct);

    /// <summary>Returns structured documentation sections.</summary>
    [HttpGet("{packageId}/documentation", Name = "GetDocumentationArtifact")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(BoldIdp.Domain.SchemaPackages.SchemaDocumentation), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BoldIdp.Domain.SchemaPackages.SchemaDocumentation>> GetDocumentation(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);
        return Ok(result.Documentation);
    }

    /// <summary>Replaces structured documentation sections.</summary>
    /// <remarks>
    /// Request example:
    /// {
    ///   "businessDescription": "Overview",
    ///   "schemaDescription": "Schema details",
    ///   "fieldNotes": "Field usage notes",
    ///   "versionNotes": "v1 changes",
    ///   "erpNotes": "ERP mapping notes",
    ///   "migrationNotes": "Migration guidance",
    ///   "knownIssues": "Known constraints"
    /// }
    /// Error response example: 422 when section length limits or section marker validation fails.
    /// </remarks>
    [HttpPut("{packageId}/documentation", Name = "SaveDocumentationArtifact")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SaveDocumentation(string packageId, [FromBody] BoldIdp.Domain.SchemaPackages.SchemaDocumentation body, CancellationToken ct) =>
        SaveAsync(packageId, new DocumentationArtifactChange(body, ActorId), ct);

    /// <summary>Returns a single documentation section with metadata.</summary>
    [HttpGet("{packageId}/documentation/sections/{section}", Name = "GetDocumentationSection")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(DocumentationSectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<DocumentationSectionDto>> GetDocumentationSection(string packageId, string section, CancellationToken cancellationToken)
    {
        if (!BoldIdp.Domain.SchemaPackages.SchemaDocumentation.TryParseSection(section, out var parsed))
            return BadRequest(new ProblemDetails { Status = 400, Title = "InvalidSection", Detail = $"Unknown documentation section '{section}'." });

        var result = await _mediator.Send(new GetSchemaPackageQuery(packageId, CanManage), cancellationToken);
        if (result is null) return NotFound();
        SetETag(result);

        var key = BoldIdp.Domain.SchemaPackages.SchemaDocumentation.Key(parsed);
        result.Documentation.SectionMetadata.TryGetValue(key, out var metadata);
        return Ok(new DocumentationSectionDto(key, result.Documentation.GetSection(parsed), metadata?.LastModified, metadata?.LastModifiedBy));
    }

    /// <summary>Updates one documentation section.</summary>
    /// <remarks>
    /// Request example:
    /// {
    ///   "content": "Updated section body",
    ///   "lastModifiedBy": "schema-admin"
    /// }
    /// Error response example: 400 for unknown section, 422 for validation failures.
    /// </remarks>
    [HttpPatch("{packageId}/documentation/sections/{section}", Name = "UpdateDocumentationSection")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public Task<IActionResult> UpdateDocumentationSection(string packageId, string section, [FromBody] UpdateDocumentationSectionRequest body, CancellationToken ct)
    {
        if (!BoldIdp.Domain.SchemaPackages.SchemaDocumentation.TryParseSection(section, out _))
            return Task.FromResult<IActionResult>(BadRequest(new ProblemDetails { Status = 400, Title = "InvalidSection", Detail = $"Unknown documentation section '{section}'." }));

        return SaveAsync(packageId, new UpdateDocumentationSectionArtifactChange(section, body, ActorId), ct);
    }

    /// <summary>Returns a safe HTML preview of documentation markdown content.</summary>
    /// <remarks>
    /// Request example:
    /// {
    ///   "sections": {
    ///     "business-description": "Preview business notes"
    ///   }
    /// }
    /// Response example:
    /// {
    ///   "html": "&lt;article&gt;&lt;pre&gt;...&lt;/pre&gt;&lt;/article&gt;"
    /// }
    /// </remarks>
    [HttpPost("{packageId}/documentation/preview", Name = "PreviewDocumentation")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(DocumentationPreviewResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> PreviewDocumentation(string packageId, [FromBody] DocumentationPreviewRequest body, CancellationToken cancellationToken)
    {
        try
        {
            var preview = await _mediator.Send(new DocumentationPreviewQuery(packageId, body, CanManage), cancellationToken);
            return preview is null ? NotFound() : Ok(preview);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new ProblemDetails { Status = 400, Title = "InvalidSection", Detail = ex.Message });
        }
    }

    /// <summary>Saves every editable artifact at once. Offered in addition to the artifact endpoints, with the same If-Match rule.</summary>
    [HttpPut("{packageId}", Name = "SaveSchemaPackage")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Save(string packageId, [FromBody] SavePackageRequest body,
        [FromServices] BoldIdp.Application.SchemaPackages.SchemaChangeService changes, [FromQuery] string[]? notRenamed, CancellationToken ct,
        [FromQuery] Guid[]? renameColumns = null) =>
        SaveAndAuditAsync(packageId, new PackageContentChange(body), ct, changes, notRenamed, renameColumns);

    private async Task<IActionResult> SaveAsync(string packageId, PackageArtifactChange change, CancellationToken ct) =>
        ToResult(await _mediator.Send(new SaveArtifactCommand(packageId, ExpectedVersion, change, CanManage, ConfirmBreakingChanges), ct));

    // ---- Lifecycle --------------------------------------------------------------------------------------------

    /// <summary>Duplicates a package into a new, disabled, tenant-defined package.</summary>
    /// <remarks>
    /// Request example:
    /// {
    ///   "schemaName": "Invoice USA"
    /// }
    /// Error response example: 409 when the target package name already exists.
    /// </remarks>
    [HttpPost("{packageId}/duplicate", Name = "DuplicateSchemaPackage")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Duplicate(string packageId, [FromBody] DuplicatePackageRequest? body, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new DuplicatePackageCommand(packageId, body, CanManage), cancellationToken);
        if (result.Outcome != SchemaPackageOutcome.Success) return ToResult(result);
        await AuditSchemaAsync(AdminAuditActions.SchemaCloned, result.Package, $"From: {packageId}", cancellationToken);
        SetETag(result.Package!);
        return CreatedAtRoute("GetSchemaPackage", new { version = "1.0", packageId = result.Package!.Summary.Id }, result.Package);
    }

    /// <summary>Returns default duplication options for the source package.</summary>
    /// <remarks>
    /// Response example:
    /// {
    ///   "sourcePackageId": "pkg_invoice",
    ///   "sourcePackageName": "Invoice",
    ///   "defaultNewName": "Invoice Copy",
    ///   "metadataInheritance": true,
    ///   "artifactCopyOptions": {
    ///     "copySchema": true,
    ///     "copyClassifier": true,
    ///     "copyMapping": true,
    ///     "copyValidation": true,
    ///     "copyDocumentation": true,
    ///     "copyTests": true,
    ///     "copyTestAssetFiles": true
    ///   }
    /// }
    /// </remarks>
    [HttpGet("{packageId}/duplicate/template", Name = "GetDuplicateSchemaPackageTemplate")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(DuplicationTemplateDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDuplicateTemplate(string packageId, CancellationToken cancellationToken)
    {
        var template = await _mediator.Send(new GetDuplicateTemplateQuery(packageId), cancellationToken);
        return template is null ? NotFound() : Ok(template);
    }

    /// <summary>Duplicates a package with advanced artifact and metadata options.</summary>
    /// <remarks>
    /// Request example:
    /// {
    ///   "newPackageName": "Invoice UK",
    ///   "newPackageDescription": "UK variant",
    ///   "newPackageCategory": "Invoice",
    ///   "newPackageTags": ["uk", "finance"],
    ///   "copySchema": true,
    ///   "copyClassifier": true,
    ///   "copyMapping": true,
    ///   "copyValidation": true,
    ///   "copyDocumentation": true,
    ///   "copyTests": true,
    ///   "copyTestAssetFiles": true,
    ///   "resetVersion": true,
    ///   "resetMetadata": false
    /// }
    /// Error response example: 422 with ProblemDetails.errors when validation fails.
    /// </remarks>
    [HttpPost("{packageId}/duplicate/advanced", Name = "DuplicateSchemaPackageAdvanced")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> DuplicateAdvanced(string packageId, [FromBody] DuplicatePackageAdvancedRequest body, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new DuplicatePackageAdvancedCommand(packageId, body, CanManage), cancellationToken);
        if (result.Outcome != SchemaPackageOutcome.Success) return ToResult(result);
        await AuditSchemaAsync(AdminAuditActions.SchemaCloned, result.Package, $"From: {packageId}", cancellationToken);
        SetETag(result.Package!);
        return CreatedAtRoute("GetSchemaPackage", new { version = "1.0", packageId = result.Package!.Summary.Id }, result.Package);
    }

    /// <summary>Enables a package after server validation. Rejections carry the failure reasons.</summary>
    [HttpPost("{packageId}/enable", Name = "EnableSchemaPackage")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    public async Task<IActionResult> Enable(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new SetPackageEnabledCommand(packageId, true, CanManage), cancellationToken);
        if (result.Outcome == SchemaPackageOutcome.Success)
        {
            await AuditSchemaAsync(AdminAuditActions.SchemaPublished, result.Package, null, cancellationToken);
        }

        return ToResult(result);
    }

    /// <summary>Disables a package.</summary>
    [HttpPost("{packageId}/disable", Name = "DisableSchemaPackage")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    public async Task<IActionResult> Disable(string packageId, CancellationToken cancellationToken) =>
        ToResult(await _mediator.Send(new SetPackageEnabledCommand(packageId, false, CanManage), cancellationToken));

    /// <summary>Soft delete: archives a disabled, non-system package, recording who, when and why. Nothing is removed and it can be restored.</summary>
    [HttpDelete("{packageId}", Name = "DeleteSchemaPackage")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Delete(string packageId, [FromQuery] string? reason, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new ArchivePackageCommand(packageId, reason, ActorId, CanManage), cancellationToken);
        if (result.Outcome == SchemaPackageOutcome.Success)
        {
            await AuditSchemaAsync(AdminAuditActions.SchemaDeleted, result.Package, null, cancellationToken);
        }

        return ToResult(result);
    }

    /// <summary>Puts a built-in schema package back to its shipped definition. Needs the breaking-changes confirmation when documents used it.</summary>
    [HttpPost("{packageId}/reset", Name = "ResetSchemaPackage")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Reset(string packageId, CancellationToken cancellationToken) =>
        ToResult(await _mediator.Send(new ResetPackageCommand(packageId, CanManage, ConfirmBreakingChanges), cancellationToken));

    /// <summary>Restores an archived package. It comes back disabled.</summary>
    [HttpPost("{packageId}/restore", Name = "RestoreSchemaPackage")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Restore(string packageId, CancellationToken cancellationToken) =>
        ToResult(await _mediator.Send(new RestorePackageCommand(packageId, CanManage), cancellationToken));

    // ---- Export -----------------------------------------------------------------------------------------------

    /// <summary>Describes the export (download URL, file name, size) for the selected configuration.</summary>
    [HttpGet("{packageId}/export", Name = "ExportSchemaPackage")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(ExportPackageResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Export(string packageId, [FromQuery] string? exportId, CancellationToken cancellationToken)
    {
        if (!SchemaPackageFileSet.TryParseExportId(exportId, out var configuration))
            return Problem(StatusCodes.Status422UnprocessableEntity, "Invalid", ["Invalid exportId."], null);

        var validation = await _mediator.Send(new ValidateExportQuery(packageId, new ValidateExportRequest(configuration)), cancellationToken);
        if (validation is null) return NotFound();
        if (!validation.IsValid) return Problem(StatusCodes.Status422UnprocessableEntity, "Invalid", validation.ValidationErrors, null);

        var export = await _mediator.Send(new ExportPackageQuery(packageId, configuration), cancellationToken);
        if (export is null) return NotFound();
        var bytes = SchemaPackageZip.Write(export.Files, configuration.CompressionLevel);
        var encodedExportId = SchemaPackageFileSet.ToExportId(configuration);
        return Ok(new ExportPackageResponse(
            $"/api/v1/schema-packages/{Uri.EscapeDataString(packageId)}/export/download?exportId={Uri.EscapeDataString(encodedExportId)}",
            export.FileName,
            bytes.LongLength,
            encodedExportId,
            SchemaPackageFileSet.IncludedArtifacts(configuration),
            SchemaPackageFileSet.ExcludedArtifacts(configuration)));
    }

    /// <summary>Configures package export options and returns estimated package details.</summary>
    /// <remarks>
    /// Request example:
    /// {
    ///   "includeSchema": true,
    ///   "includeClassifier": true,
    ///   "includeMapping": true,
    ///   "includeValidation": true,
    ///   "includeDocumentation": true,
    ///   "includeTests": true,
    ///   "includeMetadata": true,
    ///   "format": 0,
    ///   "compressionLevel": 2
    /// }
    /// </remarks>
    [HttpPost("{packageId}/export/configure", Name = "ConfigureSchemaPackageExport")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(ConfigureExportResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ConfigureExport(string packageId, [FromBody] ConfigureExportRequest body, CancellationToken cancellationToken)
    {
        var configured = await _mediator.Send(new ConfigureExportQuery(packageId, body), cancellationToken);
        return configured is null ? NotFound() : Ok(configured);
    }

    /// <summary>Validates package export options without generating the archive.</summary>
    [HttpPost("{packageId}/export/validate", Name = "ValidateSchemaPackageExport")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [ProducesResponseType(typeof(ValidateExportResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ValidateExport(string packageId, [FromBody] ValidateExportRequest body, CancellationToken cancellationToken)
    {
        var validated = await _mediator.Send(new ValidateExportQuery(packageId, body), cancellationToken);
        return validated is null ? NotFound() : Ok(validated);
    }

    /// <summary>Downloads the package as a zip archive for the selected configuration.</summary>
    [HttpGet("{packageId}/export/download", Name = "DownloadSchemaPackage")]
    [Authorize(Policy = SchemaPermissions.Read)]
    [Produces("application/zip")]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Download(string packageId, [FromQuery] string? exportId, CancellationToken cancellationToken)
    {
        if (!SchemaPackageFileSet.TryParseExportId(exportId, out var configuration))
            return Problem(StatusCodes.Status422UnprocessableEntity, "Invalid", ["Invalid exportId."], null);

        var validation = await _mediator.Send(new ValidateExportQuery(packageId, new ValidateExportRequest(configuration)), cancellationToken);
        if (validation is null) return NotFound();
        if (!validation.IsValid) return Problem(StatusCodes.Status422UnprocessableEntity, "Invalid", validation.ValidationErrors, null);

        var export = await _mediator.Send(new ExportPackageQuery(packageId, configuration), cancellationToken);
        if (export is null) return NotFound();
        return File(SchemaPackageZip.Write(export.Files, configuration.CompressionLevel), "application/zip", export.FileName);
    }

    // ---- Import -----------------------------------------------------------------------------------------------

    /// <summary>Configures selective import options and returns package/artifact information.</summary>
    /// <remarks>
    /// Request example:
    /// {
    ///   "configuration": {
    ///     "importSchema": true,
    ///     "importClassifier": true,
    ///     "importMapping": true,
    ///     "importValidation": true,
    ///     "importDocumentation": true,
    ///     "importTests": true,
    ///     "importMetadata": true,
    ///     "overwriteExisting": false,
    ///     "validateOnly": false,
    ///     "conflictResolution": 0
    ///   },
    ///   "files": [{ "path": "package.json", "content": "..." }]
    /// }
    /// </remarks>
    [HttpPost("import/configure", Name = "ConfigureSchemaPackageImport")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(ConfigureImportResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ConfigureImport([FromBody] ConfigureImportPackageRequest body, CancellationToken cancellationToken)
    {
        if (body.Files.Count == 0)
            return BadRequest(new ProblemDetails { Status = 400, Title = "InvalidUpload", Detail = "A package file set is required." });

        return Ok(await _mediator.Send(new ConfigureImportQuery(body), cancellationToken));
    }

    /// <summary>Analyzes an import payload and returns package metadata, artifacts and dependency hints.</summary>
    [HttpPost("import/analyze", Name = "AnalyzeSchemaPackageImport")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(AnalyzeImportResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> AnalyzeImport([FromBody] AnalyzeImportRequest request, CancellationToken cancellationToken)
    {
        if (request.Files.Count == 0)
            return BadRequest(new ProblemDetails { Status = 400, Title = "InvalidUpload", Detail = "A package file set is required." });
        return Ok(await _mediator.Send(new AnalyzeImportQuery(request), cancellationToken));
    }

    /// <summary>Evaluates import conflicts against existing packages and returns resolution guidance.</summary>
    [HttpPost("import/conflicts", Name = "ResolveSchemaPackageImportConflicts")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(ImportConflictResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResolveImportConflicts([FromBody] ResolveImportConflictsPackageRequest request, CancellationToken cancellationToken)
    {
        if (request.Files.Count == 0)
            return BadRequest(new ProblemDetails { Status = 400, Title = "InvalidUpload", Detail = "A package file set is required." });
        return Ok(await _mediator.Send(new ResolveImportConflictsQuery(request.Files, request.Request), cancellationToken));
    }

    /// <summary>Validates an uploaded package (zip as multipart "file", or JSON {files}) without importing it.</summary>
    [HttpPost("import/validate", Name = "ValidateSchemaPackageImport")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [RequestSizeLimit(2 * 1024 * 1024)]
    [ProducesResponseType(typeof(ImportValidationResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ValidateImport(CancellationToken cancellationToken)
    {
        var (files, error) = await ReadUploadAsync(cancellationToken);
        if (files is null) return BadRequest(new ProblemDetails { Status = 400, Title = "InvalidUpload", Detail = error });
        return Ok(await _mediator.Send(new ValidateImportQuery(files), cancellationToken));
    }

    /// <summary>Imports an uploaded package as an Imported, disabled package. Validation is repeated on the server.</summary>
    [HttpPost("import", Name = "ImportSchemaPackage")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [RequestSizeLimit(2 * 1024 * 1024)]
    [ProducesResponseType(typeof(ImportPackageResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Import(CancellationToken cancellationToken)
    {
        var (files, error) = await ReadUploadAsync(cancellationToken);
        if (files is null) return BadRequest(new ProblemDetails { Status = 400, Title = "InvalidUpload", Detail = error });

        var result = await _mediator.Send(new ImportPackageCommand(files, CanManage), cancellationToken);
        switch (result.Outcome)
        {
            case ImportOutcome.Imported:
                await AuditSchemaAsync(AdminAuditActions.SchemaCreated, result.Response!.Package, null, cancellationToken);
                SetETag(result.Response!.Package);
                return CreatedAtRoute("GetSchemaPackage", new { version = "1.0", packageId = result.Response.Package.Summary.Id }, result.Response);
            case ImportOutcome.Conflict:
                return Problem(StatusCodes.Status409Conflict, "Conflict", result.Errors, null);
            default:
                return Problem(StatusCodes.Status422UnprocessableEntity, "Invalid", result.Errors, result.Validation);
        }
    }

    private async Task<(IReadOnlyList<BoldIdp.Domain.SchemaPackages.SchemaPackageFile>? Files, string? Error)> ReadUploadAsync(CancellationToken ct)
    {
        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0) return (null, "A package archive is required in the 'file' form field.");
            if (file.Length > _limits.MaxPackageSizeBytes * 2) return (null, "The archive is too large.");
            await using var stream = file.OpenReadStream();
            return SchemaPackageZip.Read(stream, _limits);
        }

        var body = await Request.ReadFromJsonAsync<ImportPackageRequest>(ct);
        return body?.Files is { Count: > 0 } ? (body.Files, null) : (null, "A package file set is required.");
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------

    private void SetETag(SchemaPackageDetailDto package) =>
        Response.Headers.ETag = $"\"{package.Summary.PackageVersion}\"";

    private IActionResult Problem(int status, string title, IReadOnlyList<string> errors, ImportValidationResult? validation) =>
        StatusCode(status, new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = string.Join(" ", errors),
            Extensions = { ["errors"] = errors, ["validation"] = validation }
        });

    private static (BoldIdp.Domain.SchemaPackages.MappingDestination Destination, int Index) ParseEntryId(string entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId))
            throw new ArgumentException("Entry id is required.", nameof(entryId));

        var parts = entryId.Split(':', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !Enum.TryParse<BoldIdp.Domain.SchemaPackages.MappingDestination>(parts[0], ignoreCase: true, out var destination))
            throw new ArgumentException("Entry id must be in '{destination}:{index}' format.", nameof(entryId));

        if (!int.TryParse(parts[1], out var index) || index < 0)
            throw new ArgumentException("Entry id index must be a non-negative integer.", nameof(entryId));

        return (destination, index);
    }

    /// <summary>S06: writes a Schema admin audit event. Never throws; auditing must not break the schema API.</summary>
    private async Task AuditSchemaAsync(string action, SchemaPackageDetailDto? package, string? details, CancellationToken ct)
    {
        if (package is null)
        {
            return;
        }

        var audit = HttpContext?.RequestServices.GetService(typeof(AdminAuditLog)) as AdminAuditLog;
        if (audit is null)
        {
            return;
        }

        var id = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        var actor = new AdminActor(Guid.TryParse(id, out var g) && g != Guid.Empty ? g : null, User.FindFirstValue(ClaimTypes.Name) ?? "Unknown user");
        try
        {
            await audit.WriteAsync(action, actor, AuditTarget.ForSchema(package.Summary.Id, package.Summary.SchemaName), details, ct);
        }
        catch (Exception)
        {
            // Auditing is best effort for the schema API; the operation already succeeded.
        }
    }

    /// <summary>
    /// S06: SaveAsync plus a Schema Updated event on success. Used only by Save and SaveSchema. When fields changed, destination field
    /// mappings follow and the schema's documents under review are processed again; the counts come back in X-Destinations-Updated
    /// and X-Documents-Reprocessing.
    /// </summary>
    private async Task<IActionResult> SaveAndAuditAsync(string packageId, PackageArtifactChange change, CancellationToken ct,
        BoldIdp.Application.SchemaPackages.SchemaChangeService? changes = null, IReadOnlyCollection<string>? notRenamed = null,
        IReadOnlyCollection<Guid>? renameColumns = null)
    {
        // Renaming a column changes a destination's database: that needs the permission to manage destinations too.
        if (renameColumns is { Count: > 0 } && !CanManageDestinations) return Forbid();
        var result = await _mediator.Send(new SaveArtifactCommand(packageId, ExpectedVersion, change, CanManage, ConfirmBreakingChanges, notRenamed), ct);
        if (result.Outcome == SchemaPackageOutcome.Success)
        {
            await AuditSchemaAsync(AdminAuditActions.SchemaUpdated, result.Package, null, ct);
            if (changes is not null && result.FieldChanges.Count > 0 && result.SchemaName is not null)
            {
                var outcome = await changes.ApplyAsync(result.SchemaName, result.FieldChanges, result.FromSchemaVersion, result.ToSchemaVersion, ct, renameColumns, result.Schema);
                Response.Headers["X-Destinations-Updated"] = outcome.DestinationsUpdated.ToString(System.Globalization.CultureInfo.InvariantCulture);
                Response.Headers["X-Columns-Not-Renamed"] = outcome.ColumnRenamesFailed.ToString(System.Globalization.CultureInfo.InvariantCulture);
                Response.Headers["X-Documents-Reprocessing"] = outcome.DocumentsReprocessing.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        return ToResult(result);
    }

    private IActionResult ToResult(SchemaPackageResult result)
    {
        if (result.Outcome == SchemaPackageOutcome.Success)
        {
            SetETag(result.Package!);
            return Ok(result.Package);
        }

        var status = result.Outcome switch
        {
            SchemaPackageOutcome.NotFound => StatusCodes.Status404NotFound,
            SchemaPackageOutcome.Immutable => StatusCodes.Status403Forbidden,
            SchemaPackageOutcome.Archived => StatusCodes.Status409Conflict,
            SchemaPackageOutcome.Conflict => StatusCodes.Status409Conflict,
            SchemaPackageOutcome.BreakingChange => StatusCodes.Status409Conflict,
            SchemaPackageOutcome.PreconditionRequired => StatusCodes.Status428PreconditionRequired,
            SchemaPackageOutcome.VersionMismatch => StatusCodes.Status412PreconditionFailed,
            _ => StatusCodes.Status422UnprocessableEntity
        };
        return StatusCode(status, new ProblemDetails
        {
            Status = status,
            Title = result.Outcome.ToString(),
            Detail = string.Join(" ", result.Errors),
            Extensions = { ["errors"] = result.Errors }
        });
    }
}
