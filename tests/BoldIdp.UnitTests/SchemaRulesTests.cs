using System.Text.Json;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SchemaRulesTests
{
    private static FieldDefinition F(string name, FieldDataType t, int order) => new(name, t, false, null, order);

    private static SchemaDefinition Schema(params SchemaRuleDefinition[] rules) => new("S", "D",
        [F("openingBalance", FieldDataType.Decimal, 1), F("invoiceDate", FieldDataType.Date, 2), F("dueDate", FieldDataType.Date, 3),
         F("net", FieldDataType.Decimal, 4), F("tax", FieldDataType.Decimal, 5), F("total", FieldDataType.Decimal, 6), F("code", FieldDataType.String, 7)], rules);

    private static SchemaRuleDefinition R(string id, string expr, SchemaRuleSeverity sev = SchemaRuleSeverity.Error) =>
        new(id, SchemaRuleType.CustomExpression, sev, expr, "msg " + id);

    private static ValidationResult Run(SchemaRuleDefinition rule, params (string, string?)[] values) =>
        SchemaRuleEvaluator.Evaluate(Schema(rule), values.ToDictionary(v => v.Item1, v => v.Item2));

    [Fact]
    public void Missing_Rules_Property_Loads_As_Empty()
    {
        var s = JsonSerializer.Deserialize<SchemaDefinition>("""{"schemaName":"S","documentType":"D","fields":[]}""", new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Empty(s.Rules);
    }

    [Fact]
    public void Checks_Report_Missing_Properties_And_Undefined_Enums_Without_Throwing()
    {
        var errors = SchemaRuleChecks.Check(Schema(
            new SchemaRuleDefinition("", SchemaRuleType.RequiredField, SchemaRuleSeverity.Error, "net > 0", "m"),
            new SchemaRuleDefinition("a", SchemaRuleType.RequiredField, SchemaRuleSeverity.Error, " ", "m"),
            new SchemaRuleDefinition("b", SchemaRuleType.RequiredField, SchemaRuleSeverity.Error, "net > 0", ""),
            new SchemaRuleDefinition("c", (SchemaRuleType)99, SchemaRuleSeverity.Error, "net > 0", "m"),
            new SchemaRuleDefinition("d", SchemaRuleType.RequiredField, (SchemaRuleSeverity)9, "net > 0", "m")));
        Assert.Contains(errors, e => e.Contains("Rule id '' is invalid"));
        Assert.Contains(errors, e => e.Contains("expression is required"));
        Assert.Contains(errors, e => e.Contains("message is required"));
        Assert.Contains(errors, e => e.Contains("unsupported type"));
        Assert.Contains(errors, e => e.Contains("unsupported severity"));
    }

    [Fact]
    public void Checks_Reject_Duplicate_Ids_Bad_Syntax_And_Unknown_Fields()
    {
        var errors = SchemaRuleChecks.Check(Schema(R("a", "net > 0"), R("A", "net > 0"), R("b", "net >"), R("c", "ghost > 1")));
        Assert.Contains(errors, e => e.Contains("Duplicate rule id"));
        Assert.Contains(errors, e => e.Contains("expression is invalid"));
        Assert.Contains(errors, e => e.Contains("unknown field 'ghost'"));
        Assert.Empty(SchemaRuleChecks.Check(Schema(R("ok", "net + tax == total"))));
    }

    [Fact]
    public void Json_Round_Trip_Preserves_Rules_And_Enum_Names()
    {
        var s = Schema(R("a", "net > 0", SchemaRuleSeverity.Warning));
        var json = JsonSerializer.Serialize(s, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"Warning\"", json);
        Assert.Equal(s, JsonSerializer.Deserialize<SchemaDefinition>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Theory]
    [InlineData("-5", false)]
    [InlineData("0", true)]
    [InlineData("12.5", true)]
    public void Numeric_Rule(string value, bool valid) => Assert.Equal(valid, Run(R("n", "openingBalance >= 0"), ("openingBalance", value)).IsValid);

    [Fact]
    public void Required_Rule_Fails_On_Missing_Or_Blank() 
    {
        var rule = R("r", "code != null");
        Assert.False(Run(rule).IsValid);
        Assert.False(Run(rule, ("code", "  ")).IsValid);
        Assert.True(Run(rule, ("CODE", "x")).IsValid);
    }

    [Fact]
    public void Date_And_CrossField_Rules()
    {
        var rule = R("d", "invoiceDate <= dueDate");
        Assert.True(Run(rule, ("invoiceDate", "2025-01-01"), ("dueDate", "2025-02-01")).IsValid);
        Assert.False(Run(rule, ("invoiceDate", "2025-03-01"), ("dueDate", "2025-02-01")).IsValid);
        Assert.True(Run(rule, ("invoiceDate", "2025-03-01")).IsValid); // undecidable, not applicable
        var sum = R("s", "net + tax == total");
        Assert.True(Run(sum, ("net", "100"), ("tax", "20"), ("total", "120")).IsValid);
        Assert.False(Run(sum, ("net", "100"), ("tax", "20"), ("total", "130")).IsValid);
    }

    [Fact]
    public void Pattern_And_Logic_Rules()
    {
        var p = R("p", "code matches '^[A-Z]{3}$'");
        Assert.True(Run(p, ("code", "ABC")).IsValid);
        Assert.False(Run(p, ("code", "abc1")).IsValid);
        Assert.False(Run(R("l", "net > 0 && tax > 0"), ("net", "1"), ("tax", "0")).IsValid);
        Assert.True(Run(R("o", "net > 0 || tax > 0"), ("net", "1"), ("tax", "0")).IsValid);
    }

    [Fact]
    public void Warnings_Do_Not_Make_The_Result_Invalid()
    {
        var r = Run(R("w", "net > 100", SchemaRuleSeverity.Warning), ("net", "1"));
        Assert.True(r.IsValid);
        Assert.Single(r.Warnings);
    }

    [Fact]
    public void Large_Schema_With_Many_Rules_Evaluates_Quickly()
    {
        var fields = Enumerable.Range(0, 1000).Select(i => F($"f{i}", FieldDataType.Number, i)).ToArray();
        var rules = Enumerable.Range(0, 1000).Select(i => R($"r{i}", $"f{i} >= 0")).ToArray();
        var schema = new SchemaDefinition("S", "D", fields, rules);
        var values = Enumerable.Range(0, 1000).ToDictionary(i => $"f{i}", i => (string?)i.ToString());
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Empty(SchemaRuleChecks.Check(schema));
        Assert.True(SchemaRuleEvaluator.Evaluate(schema, values).IsValid);
        Assert.True(sw.ElapsedMilliseconds < 2000);
    }

    [Fact]
    public void NotEvaluated_Lists_Rule_Whose_Operand_Is_Missing_With_Missing_Field_First()
    {
        var schema = Schema(R("sum", "total == net + tax"));
        var result = SchemaRuleEvaluator.NotEvaluated(schema, new Dictionary<string, string?> { ["total"] = "12", ["tax"] = "2" });
        var issue = Assert.Single(result);
        Assert.Equal(["net", "total", "tax"], issue.Fields);
    }

    [Fact]
    public void NotEvaluated_Is_Empty_When_Rule_Is_Decided()
    {
        var schema = Schema(R("sum", "total == net + tax"));
        Assert.Empty(SchemaRuleEvaluator.NotEvaluated(schema, new Dictionary<string, string?> { ["net"] = "10", ["tax"] = "2", ["total"] = "99" }));
        Assert.Empty(SchemaRuleEvaluator.NotEvaluated(schema, new Dictionary<string, string?> { ["net"] = "10", ["tax"] = "2", ["total"] = "12" }));
    }

    [Fact]
    public void NotEvaluated_Skips_Rule_That_Fails_Without_The_Missing_Field()
    {
        // "total != null" is decided (false) when total is missing, so it is a failure, not "not evaluated".
        var schema = Schema(R("req", "total != null"));
        Assert.Empty(SchemaRuleEvaluator.NotEvaluated(schema, new Dictionary<string, string?>()));
        Assert.Single(SchemaRuleEvaluator.Violations(schema, new Dictionary<string, string?>()));
    }
}
