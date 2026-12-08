using System.Text.Json;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ClientValidationTranslatorTests
{
    private static FieldDefinition Field(string name, FieldDataType type = FieldDataType.String) =>
        new(name, type, false, null, 0);

    private static readonly SchemaDefinition Schema = new("Claim", "Claim",
        [Field("accountNumber"), Field("amount", FieldDataType.Number), Field("claimDate", FieldDataType.Date), Field("status"), Field("code")]);

    private static ClientValidationRuleDto C(string field, string type, string? rule = null, bool required = false, int? conf = null) => new(field, required, type, rule, conf);

    private static IReadOnlyList<ValidationRuleDefinition> Save(IEnumerable<ClientValidationRuleDto> rules, IReadOnlyList<ValidationRuleDefinition>? existing = null) =>
        ClientValidationTranslator.ToStored(rules.ToList(), existing ?? [], Schema);

    [Fact]
    public void Client_example_becomes_required_plus_pattern_with_minimum_confidence_and_comes_back_unchanged()
    {
        var stored = Save([C("accountNumber", "Regex", "^[0-9]{8,18}$", required: true, conf: 90)]);

        Assert.Equal([ValidationRuleType.Required, ValidationRuleType.Pattern], stored.Select(r => r.RuleType));
        Assert.Equal(90, stored[0].MinimumConfidence);
        Assert.Null(stored[1].MinimumConfidence);

        var back = Assert.Single(ClientValidationTranslator.ToClient(stored, ReviewSettingsDefinition.Default).Rules!);
        Assert.Equal(("accountNumber", true, "Regex", "^[0-9]{8,18}$", 90), (back.FieldName, back.Required, back.ValidationType, back.Rule, back.MinimumConfidence));
    }

    [Theory]
    [InlineData("Number", "1,100", ValidationRuleType.Range)]
    [InlineData("Number", "5,", ValidationRuleType.MinValue)]
    [InlineData("Number", ",50", ValidationRuleType.MaxValue)]
    [InlineData("Number", "", ValidationRuleType.Custom)]
    [InlineData("Length", "3,10", ValidationRuleType.MinLength)]
    [InlineData("Date", "", ValidationRuleType.Date)]
    [InlineData("Date", "dd/MM/yyyy", ValidationRuleType.Date)]
    [InlineData("List", "Paid, Open ,Void", ValidationRuleType.List)]
    public void Each_validation_type_round_trips(string type, string rule, ValidationRuleType firstStored)
    {
        var field = type == "Date" ? "claimDate" : type == "Number" ? "amount" : "code";
        var stored = Save([C(field, type, rule)]);
        Assert.Equal(firstStored, stored[0].RuleType);

        var back = Assert.Single(ClientValidationTranslator.ToClient(stored, ReviewSettingsDefinition.Default).Rules!);
        Assert.Equal(type, back.ValidationType);
        Assert.Equal(rule.Replace(" ", string.Empty), back.Rule);
    }

    [Fact]
    public void Length_with_one_bound_uses_only_that_stored_rule()
    {
        Assert.Equal([ValidationRuleType.MaxLength], Save([C("code", "Length", ",8")]).Select(r => r.RuleType));
    }

    [Fact]
    public void None_with_required_or_confidence_stores_only_those()
    {
        Assert.Equal([ValidationRuleType.Required], Save([C("status", "None", required: true)]).Select(r => r.RuleType));

        var stored = Save([C("status", "None", conf: 80)]);
        var back = Assert.Single(ClientValidationTranslator.ToClient(stored, ReviewSettingsDefinition.Default).Rules!);
        Assert.Equal(("None", false, 80), (back.ValidationType, back.Required, back.MinimumConfidence));
    }

    [Fact]
    public void Stored_rules_the_client_cannot_express_survive_a_client_save_and_stay_hidden()
    {
        var cross = new ValidationRuleDefinition("cross-1", "x", null, "amount", ValidationRuleType.CrossField,
            new Dictionary<string, JsonElement> { ["dependentFieldName"] = JsonSerializer.SerializeToElement("accountNumber"), ["operator"] = JsonSerializer.SerializeToElement("==") }, null);
        var disabled = new ValidationRuleDefinition("old-1", "y", null, "code", ValidationRuleType.MinLength,
            new Dictionary<string, JsonElement> { ["value"] = JsonSerializer.SerializeToElement(2) }, null, enabled: false);

        Assert.Empty(ClientValidationTranslator.ToClient([cross, disabled], ReviewSettingsDefinition.Default).Rules!);

        var saved = Save([C("status", "None", required: true)], [cross, disabled]);
        Assert.Contains(saved, r => r.Id == "cross-1");
        Assert.Contains(saved, r => r.Id == "old-1");
        Assert.Contains(saved, r => r.RuleType == ValidationRuleType.Required);
    }

    [Fact]
    public void Existing_client_rules_are_replaced_by_the_saved_set()
    {
        var first = Save([C("code", "Regex", "^a$")]);
        var second = Save([C("code", "List", "x,y")], first);
        Assert.Equal([ValidationRuleType.List], second.Select(r => r.RuleType));
    }

    [Theory]
    [InlineData("nope", "Regex", "x", "unknown field")]
    [InlineData("code", "Fancy", "x", "unsupported validationType")]
    [InlineData("code", "Regex", "", "needs a rule")]
    [InlineData("code", "Regex", "([", "invalid regular expression")]
    [InlineData("code", "Number", "a,b", "invalid number")]
    [InlineData("code", "Number", "9,1", "must not exceed")]
    [InlineData("code", "Length", "-1,4", "invalid length")]
    [InlineData("code", "Length", "", "min,max")]
    [InlineData("code", "List", " , ", "comma-separated")]
    public void Invalid_client_rules_are_reported_with_a_reason(string field, string type, string rule, string expected)
    {
        var ex = Assert.Throws<ArgumentException>(() => Save([C(field, type, rule)]));
        Assert.Contains(expected, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Confidence_outside_0_to_100_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => Save([C("code", "None", conf: 101)]));
        Assert.Throws<ArgumentException>(() => Save([C("code", "None", conf: -1)]));
    }

    [Fact]
    public void All_problems_are_reported_together()
    {
        var ex = Assert.Throws<ArgumentException>(() => Save([C("nope", "Regex", "x"), C("code", "Fancy")]));
        Assert.Contains("unknown field", ex.Message);
        Assert.Contains("unsupported validationType", ex.Message);
    }

    [Fact]
    public void Saved_rules_run_in_the_engine()
    {
        var stored = Save([C("accountNumber", "Regex", "^[0-9]{8,18}$", required: true, conf: 90)]);

        Assert.Empty(ValidationRuleEngine.Evaluate(stored, [new("accountNumber", "12345678", 0.95m)]));
        Assert.Equal(["pattern"], ValidationRuleEngine.Evaluate(stored, [new("accountNumber", "12", 0.95m)]).Select(v => v.Code));
        // Low confidence is the field threshold's concern (FR-7D.7), not the rule's.
        Assert.Empty(ValidationRuleEngine.Evaluate(stored, [new("accountNumber", "12345678", 0.5m)]));
        Assert.Equal(["required"], ValidationRuleEngine.Evaluate(stored, [new("accountNumber", "", 0.5m)]).Select(v => v.Code));
    }

    [Fact]
    public void Review_settings_pass_through()
    {
        var settings = new ReviewSettingsDefinition(true, true, true);
        Assert.Equal(settings, ClientValidationTranslator.ToClient([], settings).ReviewSettings);
    }
}
