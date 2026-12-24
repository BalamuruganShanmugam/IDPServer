using BoldIdp.Application.Processing;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Work item 0001 (ST-SCHSEL): schema score, close results, and what may skip review.</summary>
public sealed class SchemaChoiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
    private static readonly string[] InvoiceWords = ["invoice", "invoice number", "amount due", "bill to", "payment terms", "vendor"];

    private sealed class Source(params SchemaPackage[] packages) : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => packages;
        public SchemaPackage? FindByDocumentType(string t) => packages.FirstOrDefault(p => p.DocumentType == t);
        public SchemaPackage? FindBySchemaName(string n) => packages.FirstOrDefault(p => p.SchemaName == n);
    }

    /// <summary>A schema with <paramref name="total"/> fields of which the document has the first <paramref name="found"/>.</summary>
    private static SchemaPackage Pkg(string schema, bool user, int found, int total, (string Term, double? Weight)[] keywords, double threshold = 0.5, string type = "Invoice", DateTimeOffset? updated = null)
    {
        var fields = Enumerable.Range(0, total).Select(i => new FieldDefinition(i < found ? $"Found{i}" : $"{schema} Absent{i}", FieldDataType.String, false, null, i)).ToArray();
        return new SchemaPackage(new PackageMetadata(new PackageId("p." + schema), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), Now, updated ?? Now, user ? SchemaSource.TenantDefined : SchemaSource.System, true),
            type, schema, new SchemaDefinition(schema, type, fields),
            new ClassifierDefinition(keywords.Select(k => new KeywordDefinition(k.Term, k.Weight)).ToArray(), null, null, threshold, null, null), new SchemaDocumentation());
    }

    private static ClassificationResult Classify(string text, params SchemaPackage[] packages) =>
        new RuleBasedClassificationEngine(new Source(packages), Options.Create(new ClassificationOptions()), TimeProvider.System)
            .Classify(new NormalizedExtractionResult(text, Enumerable.Range(0, 20).Select(i => new NormalizedField($"Found{i}", "x", 0.9m)), null, null, new NormalizedMetadata("p", "m", 1, null)));

    private static (string, double?)[] Words(double? weight, params string[] terms) => terms.Select(t => (t, weight)).ToArray();

    [Fact]
    public void A_close_built_in_and_user_schema_use_the_user_schema_and_need_review()
    {
        // The real scores of Sample_Invoice_Schema_Matching.pdf: 15 of 16 fields and 5 common words against 13 of 14 fields and 1 word.
        var builtIn = Pkg("Invoice Processing", false, 15, 16, Words(0.8, InvoiceWords), 0.7);
        var user = Pkg("Office Supplies Invoice", true, 13, 14, Words(null, "Office Supplies Invoice", "Northstar Office Supplies"));

        var r = Classify("Invoice from Northstar Office Supplies, vendor, bill to, payment terms, invoice number", builtIn, user);

        Assert.Equal("Office Supplies Invoice", r.MatchedSchema);
        Assert.Equal(0.8643m, r.ClassificationConfidence);
        Assert.Equal(SchemaReviewReason.CloseToBuiltIn, r.SchemaReview);
        Assert.Equal([("Invoice Processing", 0.8688m), ("Office Supplies Invoice", 0.8643m)], r.SchemaCandidates.Select(c => (c.SchemaName, c.Score)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_close_schemas_of_the_same_kind_are_left_to_a_person(bool user)
    {
        var r = Classify("alpha beta", Pkg("B schema", user, 10, 10, Words(0.8, "alpha")), Pkg("A schema", user, 9, 10, Words(0.8, "beta")));

        Assert.Equal("B schema", r.MatchedSchema); // proposed only
        Assert.Equal(SchemaReviewReason.PersonPicks, r.SchemaReview);
    }

    [Theory]
    [InlineData(8, null)]                             // 0.90 against 0.80: a lead of exactly 0.10 is clear
    [InlineData(9, SchemaReviewReason.CloseToBuiltIn)] // 0.90 against 0.85
    public void The_margin_is_a_tenth(int found, SchemaReviewReason? expected)
    {
        var r = Classify("alpha beta", Pkg("Built in", false, 10, 10, Words(0.8, "alpha"), 0.7), Pkg("Mine", true, found, 10, Words(0.8, "beta")));

        Assert.Equal(expected, r.SchemaReview);
        Assert.Equal(expected is null ? "Built in" : "Mine", r.MatchedSchema);
    }

    [Fact]
    public void The_number_of_matched_keywords_does_not_matter_and_the_strongest_weight_counts()
    {
        var one = Classify("alpha", Pkg("One", true, 5, 10, Words(0.8, "alpha")));
        var many = Classify("alpha beta gamma delta", Pkg("Many", true, 5, 10, [("alpha", 0.8), ("beta", 0.8), ("gamma", 0.3), ("delta", 0.1)]));
        Assert.Equal(0.65m, one.ClassificationConfidence);
        Assert.Equal(one.ClassificationConfidence, many.ClassificationConfidence);
        Assert.Equal(0.4m, Classify("alpha", Pkg("Weak", true, 5, 10, Words(0.3, "alpha"))).ClassificationConfidence);
    }

    [Fact]
    public void Neither_the_kind_nor_the_last_change_gives_priority()
    {
        var builtIn = Pkg("Built in", false, 10, 10, Words(0.8, "alpha"), 0.7, updated: Now.AddYears(-3));
        var user = Pkg("Mine", true, 6, 10, Words(0.8, "beta"), updated: Now);
        var r = Classify("alpha beta", user, builtIn);
        Assert.Equal("Built in", r.MatchedSchema);
        Assert.Null(r.SchemaReview);
    }

    [Fact]
    public void A_score_below_the_threshold_keeps_the_schema_but_needs_review()
    {
        // invoice_without_key_value.pdf: no labelled fields, two common words.
        var r = Classify("invoice and vendor", Pkg("Invoice Processing", false, 0, 16, Words(0.8, InvoiceWords), 0.7));
        Assert.Equal("Invoice Processing", r.MatchedSchema);
        Assert.Equal(0.4m, r.ClassificationConfidence);
        Assert.Equal(SchemaReviewReason.BelowThreshold, r.SchemaReview);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(SchemaReviewReason.BelowThreshold, false)]
    [InlineData(SchemaReviewReason.CloseToBuiltIn, false)]
    [InlineData(SchemaReviewReason.PersonPicks, false)]
    [InlineData(SchemaReviewReason.PickedByPerson, false)]
    public void Only_a_clear_choice_may_skip_review(SchemaReviewReason? review, bool skipped)
    {
        var classification = new ClassificationResult(Guid.NewGuid(), "Invoice", 0.9m, "m", "1", "Classified", ["Invoice"]) { SchemaReview = review };
        var approval = Application.Reviews.Creation.AutoApprovalEvaluator.Evaluate(classification, Pkg("Mine", true, 2, 2, Words(0.8, "alpha")), [("Found0", "x", 0.99m), ("Found1", "y", 0.99m)]);
        Assert.Equal(skipped, approval.AutoApprove);
    }

    [Fact]
    public void Results_stored_before_the_change_still_read_and_new_ones_keep_their_scores()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<ClassificationResult>("""{"DocumentType":"Invoice","ConfidenceScore":1,"CandidateClasses":["Invoice"]}""")!;
        Assert.Null(old.SchemaReview);
        Assert.Empty(old.SchemaCandidates);

        var r = Classify("alpha beta", Pkg("B schema", true, 10, 10, Words(0.8, "alpha")), Pkg("A schema", true, 9, 10, Words(0.8, "beta")));
        var back = System.Text.Json.JsonSerializer.Deserialize<ClassificationResult>(System.Text.Json.JsonSerializer.Serialize(r))!;
        Assert.Equal(r.SchemaReview, back.SchemaReview);
        Assert.Equal(r.SchemaCandidates, back.SchemaCandidates);
    }
}
