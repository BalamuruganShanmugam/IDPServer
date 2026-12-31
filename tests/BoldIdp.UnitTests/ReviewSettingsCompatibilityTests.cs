using System.Text.Json;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Schemas saved by a version without the "require manual review" setting, and by one with it, are both read correctly.</summary>
public sealed class ReviewSettingsCompatibilityTests
{
    private static ReviewSettingsDefinition Read(string json) =>
        JsonSerializer.Deserialize<ReviewSettingsDefinition>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    [Fact]
    public void Stored_settings_keep_manual_review() =>
        Assert.Equal(new ReviewSettingsDefinition(true, false, true),
            Read("""{"requireManualReview":true,"highlightFailedFields":false,"blockExportOnValidationFailure":true}"""));

    [Fact]
    public void Stored_settings_that_do_not_name_it_count_as_off() =>
        Assert.Equal(new ReviewSettingsDefinition(false, true, true), Read("""{"highlightFailedFields":true,"blockExportOnValidationFailure":true}"""));
}
