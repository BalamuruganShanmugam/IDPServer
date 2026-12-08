using System.Text.Json;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ValidationRuleEngineTests
{
    private static JsonElement J(object v) => JsonSerializer.SerializeToElement(v);

    private static ValidationRuleDefinition Rule(ValidationRuleType type, object? parameters = null, string field = "AccountNumber", int? minConfidence = null,
        ValidationSeverity severity = ValidationSeverity.Error, bool enabled = true)
    {
        var p = parameters is null ? new Dictionary<string, JsonElement>() : JsonSerializer.SerializeToElement(parameters).EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone());
        return new ValidationRuleDefinition("r-" + type, "rule", null, field, type, p, null, enabled, severity, minConfidence);
    }

    private static ValidationFieldInput F(string value, decimal confidence = 0.95m, string name = "AccountNumber") => new(name, value, confidence);

    private static IReadOnlyList<ValidationViolation> Run(ValidationRuleDefinition rule, params ValidationFieldInput[] fields) =>
        ValidationRuleEngine.Evaluate([rule], fields);

    [Theory]
    [InlineData("12345678", true)]
    [InlineData("1234567", false)]
    [InlineData("12345678901234567890", false)]
    [InlineData("ABCD1234", false)]
    public void Regex_rule(string value, bool passes) =>
        Assert.Equal(passes, Run(Rule(ValidationRuleType.Pattern, new { pattern = "^[0-9]{8,18}$" }), F(value)).Count == 0);

    [Theory]
    [InlineData("5", true)]
    [InlineData("10", true)]
    [InlineData("0", false)]
    [InlineData("11", false)]
    [InlineData("abc", false)]
    [InlineData("$7.50", true)]
    public void Number_range_rule(string value, bool passes) =>
        Assert.Equal(passes, Run(Rule(ValidationRuleType.Range, new { min = 1, max = 10 }), F(value)).Count == 0);

    [Fact]
    public void Number_kind_marker_only_requires_a_number()
    {
        var rule = Rule(ValidationRuleType.Custom, new { kind = "number" });
        Assert.Empty(Run(rule, F("42.5")));
        Assert.Single(Run(rule, F("forty")));
    }

    [Theory]
    [InlineData("2026-03-15", null, true)]
    [InlineData("not a date", null, false)]
    [InlineData("15/03/2026", "dd/MM/yyyy", true)]
    [InlineData("2026-03-15", "dd/MM/yyyy", false)]
    public void Date_rule(string value, string? format, bool passes) =>
        Assert.Equal(passes, Run(Rule(ValidationRuleType.Date, format is null ? null : new { format }), F(value)).Count == 0);

    [Theory]
    [InlineData("abc", true)]
    [InlineData("ab", false)]
    public void Min_length_rule(string value, bool passes) =>
        Assert.Equal(passes, Run(Rule(ValidationRuleType.MinLength, new { value = 3 }), F(value)).Count == 0);

    [Theory]
    [InlineData("abc", true)]
    [InlineData("abcd", false)]
    public void Max_length_rule(string value, bool passes) =>
        Assert.Equal(passes, Run(Rule(ValidationRuleType.MaxLength, new { value = 3 }), F(value)).Count == 0);

    [Theory]
    [InlineData("Paid", true)]
    [InlineData(" paid ", true)]
    [InlineData("Unknown", false)]
    public void List_rule_is_case_insensitive(string value, bool passes) =>
        Assert.Equal(passes, Run(Rule(ValidationRuleType.List, new { values = new[] { "Paid", "Open" } }), F(value)).Count == 0);

    [Fact]
    public void Required_rule_fails_for_missing_or_blank_values()
    {
        var rule = Rule(ValidationRuleType.Required);
        Assert.Single(Run(rule, F("  ")));
        Assert.Single(ValidationRuleEngine.Evaluate([rule], []));
        Assert.Empty(Run(rule, F("x")));
    }

    [Fact]
    public void Absent_values_are_not_checked_by_type_rules()
    {
        Assert.Empty(Run(Rule(ValidationRuleType.Pattern, new { pattern = "^x$" }), F("")));
        Assert.Empty(ValidationRuleEngine.Evaluate([Rule(ValidationRuleType.Pattern, new { pattern = "^x$" })], []));
    }

    // FR-7D.7: confidence is decided by the field's own threshold in the schema; a rule's minimumConfidence no longer raises an issue.
    [Theory]
    [InlineData(0.95, 90)]
    [InlineData(0.89, 90)]
    public void A_rules_minimum_confidence_is_not_evaluated(double confidence, int minimum) =>
        Assert.Empty(Run(Rule(ValidationRuleType.Custom, new { kind = "confidence" }, minConfidence: minimum), F("x", (decimal)confidence)));

    [Fact]
    public void Field_names_match_ignoring_case_spaces_and_punctuation()
    {
        var rule = Rule(ValidationRuleType.Pattern, new { pattern = "^[0-9]+$" }, field: "accountNumber");
        Assert.Single(Run(rule, F("abc", name: "Account Number")));
    }

    [Fact]
    public void Disabled_rules_and_unsupported_types_are_skipped()
    {
        Assert.Empty(Run(Rule(ValidationRuleType.Pattern, new { pattern = "^x$" }, enabled: false), F("y")));
        Assert.Empty(Run(Rule(ValidationRuleType.CrossField, new { dependentFieldName = "B", @operator = "==" }), F("y")));
    }

    [Fact]
    public void Violation_carries_rule_id_code_severity_and_custom_message()
    {
        var rule = new ValidationRuleDefinition("acct-fmt", "n", null, "AccountNumber", ValidationRuleType.Pattern,
            new Dictionary<string, JsonElement> { ["pattern"] = J("^[0-9]+$") }, "Bad account number", true, ValidationSeverity.Warning);
        var v = Assert.Single(Run(rule, F("abc")));
        Assert.Equal(("acct-fmt", "pattern", ValidationSeverity.Warning, "Bad account number"), (v.RuleId, v.Code, v.Severity, v.Message));
    }

    [Fact]
    public void Catastrophic_regex_times_out_as_a_failure_instead_of_hanging()
    {
        var rule = Rule(ValidationRuleType.Pattern, new { pattern = "^(a+)+$" });
        var started = DateTime.UtcNow;
        var result = Run(rule, F(new string('a', 40) + "!"));
        Assert.Single(result);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }
}
