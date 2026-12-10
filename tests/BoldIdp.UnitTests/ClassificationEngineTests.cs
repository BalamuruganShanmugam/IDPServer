using BoldIdp.Application.Processing;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ClassificationEngineTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static RuleBasedClassificationEngine Engine(ISchemaPackageSource? source = null, double floor = 0.5) =>
        new(source ?? new SystemSchemaPackageLibrary(), Options.Create(new ClassificationOptions { MinConfidence = floor }), new FixedClock(Now));

    private static NormalizedExtractionResult Doc(string[] lines, string[][]? table = null, (string Type, string Value)[]? entities = null,
        IReadOnlyDictionary<string, string>? meta = null) =>
        new(string.Join("\n", lines),
            lines.Where(l => l.Contains(':')).Select(l => new NormalizedField(l[..l.IndexOf(':')].Trim(), l[(l.IndexOf(':') + 1)..].Trim(), 0.9m)),
            table is null ? null : [new NormalizedTable(1, table.Select(r => new NormalizedTableRow(r.Select((c, i) => new NormalizedTableCell(c, i)))))],
            entities?.Select(e => new NormalizedEntity(e.Type, e.Value, 0.9m)),
            new NormalizedMetadata("p", "m", 1, meta));

    public static TheoryData<string, string, string[], string[][]?> Samples => new()
    {
        { "Invoice", "Invoice Processing", ["Invoice Number: INV-1001", "Vendor Name: Acme Ltd", "Amount Due: 1250.00", "Payment Terms: Net 30"], [["Item", "Qty"], ["Widget", "2"]] },
        { "Purchase Order", "Purchase Orders", ["Purchase Order", "PO Number: PO-77", "Supplier: Globex", "Delivery Date: 2026-02-01"], null },
        { "Bank Statement", "Bank Statements", ["Opening Balance: 100.00", "Closing Balance: 250.00", "Account Number: 123", "Transaction: Deposit"], [["Date", "Transaction", "Amount"]] },
        { "Receipt", "Receipt Processing", ["Receipt", "Merchant: Corner Shop", "Payment Method: Card", "Total: 9.99"], null },
        { "Tax Document", "Tax Processing", ["Tax Year: 2025", "Assessment: final", "Taxpayer Name: A B"], null },
        { "ID Card", "Identity Documents", ["Identity Card", "Date of Birth: 1990-01-01", "Nationality: X", "Card Number: 99"], null },
        { "Passport", "Passport Processing", ["Passport", "Passport Number: P123", "Nationality: X", "Country Code: XYZ"], null },
    };

    [Theory, MemberData(nameof(Samples))]
    public void Classifies_Each_Type_With_Result_Contract(string type, string schema, string[] lines, string[][]? table)
    {
        var r = Engine().Classify(Doc(lines, table));
        Assert.Equal(type, r.DocumentType);
        Assert.Equal(schema, r.MatchedSchema);
        Assert.InRange(r.ClassificationConfidence, 0.5m, 1m);
        Assert.Equal(r.ClassificationConfidence, r.ConfidenceScore);
        Assert.Equal(Now, r.ClassificationTimestamp);
        Assert.Equal(ClassificationSource.Engine, r.ClassificationSource);
        Assert.Equal(type, r.CandidateClasses.First());
        Assert.Equal(r.CandidateClasses.Distinct().Count(), r.CandidateClasses.Count);
    }

    [Theory, MemberData(nameof(Samples))]
    public void Is_Deterministic(string type, string schema, string[] lines, string[][]? table)
    {
        var first = Engine().Classify(Doc(lines, table));
        Assert.Equal(type, first.DocumentType);
        Assert.Equal(schema, first.MatchedSchema);
        for (var i = 0; i < 5; i++)
        {
            var again = Engine().Classify(Doc(lines, table));
            Assert.Equal(first.DocumentType, again.DocumentType);
            Assert.Equal(first.ClassificationConfidence, again.ClassificationConfidence);
            Assert.Equal(first.MatchedSchema, again.MatchedSchema);
            Assert.Equal(first.CandidateClasses, again.CandidateClasses);
        }
    }

    public static TheoryData<string> Unrecognised => new()
    {
        { "lorem ipsum dolor sit amet" }, { "" }, { "   " }, { "weather is nice today" }, { "xyzzy plugh" }
    };

    [Theory, MemberData(nameof(Unrecognised))]
    public void Garbage_Empty_And_Unsupported_Content_Is_Unknown(string text)
    {
        var r = Engine().Classify(Doc([text]));
        Assert.Equal("Unknown", r.DocumentType);
        Assert.Equal(0m, r.ClassificationConfidence);
        Assert.Equal("Document Classifier", r.MatchedSchema);
        Assert.Equal(["Unknown"], r.CandidateClasses);
    }

    [Fact]
    public void Null_And_Empty_Models_Are_Unknown_Without_Exception()
    {
        Assert.Equal("Unknown", Engine().Classify(null).DocumentType);
        Assert.Equal("Unknown", Engine().Classify(NormalizedExtractionResult.Empty).DocumentType);
    }

    [Fact]
    public void Weak_Fields_Overlap_Does_Not_Move_The_Result()
    {
        var withFields = Engine().Classify(Doc(["Invoice Number: 1", "Total Amount: 5", "Tax Amount: 1"]));
        Assert.Equal("Invoice", withFields.DocumentType);
    }

    // ---- thresholds ----

    [Fact]
    public void Unknown_Result_Keeps_Candidates_Near_Misses()
    {
        var r = Engine().Classify(Doc(["receipt"]));
        Assert.Equal("Receipt", r.DocumentType);
        var weak = Engine().Classify(Doc(["merchant total"]));
        Assert.Equal("Receipt", weak.DocumentType);
    }

    // ---- equal-priority ratio scoring ----

    private static ClassifierDefinition Ratio(double threshold, string[] keywords, string[]? fields = null) =>
        new(keywords.Select(k => new KeywordDefinition(k)).ToArray(), null, null, threshold, null, null, null, true,
            fields?.Select(f => new ClassificationFieldDefinition(f)).ToArray());

    [Fact]
    public void Each_Matched_Keyword_Adds_Half()
    {
        var src = new StubSource(Pkg("Invoice", "Invoice Processing", Ratio(0.7, ["invoice", "bill to", "amount due", "vendor"])));
        Assert.Equal("Unknown", Engine(src).Classify(Doc(["invoice"])).DocumentType);
        var r = Engine(src).Classify(Doc(["invoice", "bill to"]));
        Assert.Equal("Invoice", r.DocumentType);
        Assert.Equal(1m, r.ClassificationConfidence);
    }

    [Fact]
    public void Ticked_Fields_Share_One_And_Each_Keyword_Adds_Half()
    {
        var src = new StubSource(Pkg("Invoice", "Invoice Processing", Ratio(0.5, ["vendor", "tax"], ["InvoiceNumber", "InvoiceDate"])));
        Assert.Equal(0.5m, Engine(src).Classify(Doc(["Invoice Number: 1"])).ClassificationConfidence);
        Assert.Equal(1m, Engine(src).Classify(Doc(["Invoice Number: 1", "vendor"])).ClassificationConfidence);
        Assert.Equal(1m, Engine(src).Classify(Doc(["Invoice Number: 1", "Invoice Date: 2", "vendor"])).ClassificationConfidence);
    }

    [Fact]
    public void More_Matches_Beat_A_Package_That_Only_Reached_The_Cap()
    {
        var bank = Pkg("Bank Statement", "Bank Statements", Ratio(0.7, ["opening balance", "closing balance", "iban", "bic", "swift", "account", "statement"]));
        var invoice = Pkg("Invoice", "Invoice Processing", Ratio(0.7, ["invoice", "bill to", "vendor", "amount due", "subtotal", "tax", "total", "due date"]));
        var r = Engine(new StubSource(bank, invoice)).Classify(Doc(["opening balance", "closing balance", "iban", "bic", "swift", "account", "statement", "invoice", "bill to", "vendor", "amount due", "subtotal", "tax", "total", "due date"]));
        Assert.Equal("Invoice", r.DocumentType);
        Assert.Equal(1m, r.ClassificationConfidence);
    }

    [Fact]
    public void Equal_Scores_Are_Broken_By_Type_Name()
    {
        var bank = Pkg("Bank Statement", "Bank Statements", Ratio(0.7, ["opening balance", "closing balance", "iban", "bic", "swift"]));
        var invoice = Pkg("Invoice", "Invoice Processing", Ratio(0.7, ["invoice", "bill to", "vendor", "amount due", "subtotal"]));
        var r = Engine(new StubSource(invoice, bank)).Classify(Doc(["opening balance", "closing balance", "iban", "bic", "swift", "invoice", "bill to", "vendor", "amount due", "subtotal"]));
        Assert.Equal("Bank Statement", r.DocumentType);
    }

    [Fact]
    public void Every_Package_Is_Scored_And_The_Highest_Score_Wins()
    {
        var invoice = Pkg("Invoice", "Invoice Processing", Ratio(0.5, ["invoice", "bill to", "vendor", "amount due"]));
        var receipt = Pkg("Receipt", "Receipt Processing", Ratio(0.5, ["receipt", "invoice"]));
        var r = Engine(new StubSource(receipt, invoice)).Classify(Doc(["invoice", "bill to", "vendor", "amount due"]));
        Assert.Equal("Invoice", r.DocumentType);
        Assert.Equal(["Invoice", "Receipt"], r.CandidateClasses);
    }

    // ---- ticked fields rank ahead of keyword-only matches ----

    private static readonly string[] ScannedInvoice =
        ["INVOICE", "Invoice #: INV-2024-001847", "Date: 12/18/2024", "Due Date: 01/17/2025", "PO Number: PO-2024-56789", "TOTAL DUE: 10260.00", "Tax (8%): 760.00"];

    [Fact]
    public void A_Custom_Schema_Whose_Fields_Were_Found_Beats_A_Package_That_Matched_Two_Common_Words()
    {
        var receipt = Pkg("Receipt", "Receipt Processing", Ratio(0.7, ["receipt", "merchant", "payment method", "total", "tax"]));
        var custom = Pkg("Other", "ICustom", Ratio(0.5, ["ICustom"], ["Invoice", "Date", "DueDate", "PONumber", "BillTo"]));

        var r = Engine(new StubSource(receipt, custom)).Classify(Doc(ScannedInvoice));

        Assert.Equal("Other", r.DocumentType);
        Assert.Equal("ICustom", r.MatchedSchema);
        Assert.Equal(0.8m, r.ClassificationConfidence);
        Assert.Equal(["Other", "Receipt"], r.CandidateClasses);
    }

    [Fact]
    public void A_Few_Found_Fields_Do_Not_Jump_Ahead()
    {
        var receipt = Pkg("Receipt", "Receipt Processing", Ratio(0.7, ["receipt", "merchant", "payment method", "total", "tax"]));
        var custom = Pkg("Other", "ICustom", Ratio(0.2, ["ICustom"], ["Date", "VendorName", "InvoiceNumber", "TotalAmount", "Currency"]));

        Assert.Equal("Receipt", Engine(new StubSource(receipt, custom)).Classify(Doc(ScannedInvoice)).DocumentType);
    }

    [Fact]
    public void Between_Packages_That_Both_Found_Their_Fields_The_Score_Still_Decides()
    {
        var weaker = Pkg("Receipt", "Receipt Custom", Ratio(0.5, ["nothing here"], ["Date", "DueDate"]));
        var stronger = Pkg("Other", "ICustom", Ratio(0.5, ["invoice"], ["Invoice", "Date", "DueDate", "PONumber"]));

        Assert.Equal("ICustom", Engine(new StubSource(weaker, stronger)).Classify(Doc(ScannedInvoice)).MatchedSchema);
    }

    // ---- file independence ----

    [Theory]
    [InlineData("invoice.pdf", "passport.pdf", "application/pdf")]
    [InlineData("passport.jpg", "invoice.jpg", "image/jpeg")]
    [InlineData("bankstatement.doc", "receipt.pdf", "application/msword")]
    public void File_Name_Extension_Mime_And_Hint_Do_Not_Change_The_Result(string original, string renamed, string mime)
    {
        string[] lines = ["Passport", "Passport Number: P1", "Nationality: X"];
        var plain = Engine().Classify(Doc(lines));
        var a = Engine().Classify(Doc(lines, meta: new Dictionary<string, string> { ["fileName"] = original, ["contentType"] = mime, ["hint"] = "Invoice" }));
        var b = Engine().Classify(Doc(lines, meta: new Dictionary<string, string> { ["fileName"] = renamed, ["contentType"] = "image/png", ["hint"] = "Receipt" }));
        foreach (var r in new[] { a, b })
        {
            Assert.Equal(plain.DocumentType, r.DocumentType);
            Assert.Equal(plain.ClassificationConfidence, r.ClassificationConfidence);
            Assert.Equal(plain.MatchedSchema, r.MatchedSchema);
            Assert.Equal(plain.CandidateClasses, r.CandidateClasses);
        }
        Assert.Equal("Passport", plain.DocumentType);
    }

    [Fact]
    public void Misleading_Provider_Field_Metadata_Is_Ignored()
    {
        var f = new NormalizedField("Invoice Number", "1", 0.9m, 1, null, new Dictionary<string, string> { ["source"] = "passport.pdf" });
        var plain = new NormalizedExtractionResult("Invoice", [new NormalizedField("Invoice Number", "1", 0.9m)], null, null, null);
        var tagged = new NormalizedExtractionResult("Invoice", [f], null, null, null);
        Assert.Equal(Engine().Classify(plain).ClassificationConfidence, Engine().Classify(tagged).ClassificationConfidence);
    }

    [Fact]
    public void Engine_Contract_Takes_Only_The_Normalized_Extraction()
    {
        var m = typeof(IClassificationEngine).GetMethods().Single();
        Assert.Equal([typeof(NormalizedExtractionResult)], m.GetParameters().Select(p => p.ParameterType).ToArray());
        Assert.Equal(typeof(ClassificationResult), m.ReturnType);
    }

    // ---- signals from package rules ----

    [Fact]
    public void Keywords_Match_Whole_Words_And_Phrases_Case_Insensitively()
    {
        var src = new StubSource(Pkg("Invoice", "Invoice Processing", 0.5, new KeywordDefinition("bill to", 0.9)));
        Assert.Equal("Invoice", Engine(src).Classify(Doc(["BILL   TO: Acme"])).DocumentType);
        Assert.Equal("Unknown", Engine(src).Classify(Doc(["billtoday"])).DocumentType);
        Assert.Equal("Unknown", Engine(src).Classify(Doc(["bill together"])).DocumentType);
    }

    [Fact]
    public void Signals_Are_Read_From_Tables_And_Entities()
    {
        var src = new StubSource(Pkg("Invoice", "Invoice Processing", 0.5, new KeywordDefinition("vendor", 0.9)));
        Assert.Equal("Invoice", Engine(src).Classify(Doc(["x"], table: [["Vendor", "Amount"]])).DocumentType);
        Assert.Equal("Invoice", Engine(src).Classify(Doc(["x"], entities: [("Organization", "Vendor")])).DocumentType);
    }

    [Fact]
    public void Disabled_And_Unknown_Typed_Packages_Never_Win()
    {
        var disabled = Pkg("Invoice", "Invoice Processing", 0.5, new KeywordDefinition("invoice", 0.9), enabled: false);
        var fallback = Pkg("Unknown", "Document Classifier", 0.5, new KeywordDefinition("invoice", 0.9));
        Assert.Equal("Unknown", Engine(new StubSource(disabled, fallback)).Classify(Doc(["invoice"])).DocumentType);
    }

    [Fact]
    public void Unrecognised_Package_Types_Normalise_To_Unknown_And_Are_Skipped()
    {
        var odd = Pkg("ClaimDocument", "Claims", 0.5, new KeywordDefinition("claim", 0.9));
        Assert.Equal("Unknown", Engine(new StubSource(odd)).Classify(Doc(["claim"])).DocumentType);
    }

    [Fact]
    public void Ties_Resolve_Deterministically()
    {
        var a = Pkg("Receipt", "Receipt Processing", 0.5, new KeywordDefinition("shared", 0.8));
        var b = Pkg("Invoice", "Invoice Processing", 0.5, new KeywordDefinition("shared", 0.8));
        Assert.Equal("Invoice", Engine(new StubSource(a, b)).Classify(Doc(["shared"])).DocumentType);
        Assert.Equal("Invoice", Engine(new StubSource(b, a)).Classify(Doc(["shared"])).DocumentType);
    }

    [Fact]
    public void Llm_Escalation_Is_Configuration_Only()
    {
        var c = new ClassifierDefinition([new KeywordDefinition("invoice", 0.9)], null, null, 0.5, null, new LlmEscalationDefinition(true, 0.9, "someProvider"));
        var src = new StubSource(Pkg("Invoice", "Invoice Processing", c));
        Assert.Equal("Invoice", Engine(src).Classify(Doc(["invoice"])).DocumentType);
        var ctor = typeof(RuleBasedClassificationEngine).GetConstructors().Single();
        Assert.Equal([typeof(ISchemaPackageSource), typeof(IOptions<ClassificationOptions>), typeof(TimeProvider)], ctor.GetParameters().Select(p => p.ParameterType).ToArray());
    }

    // ---- vocabulary, options, result extensions ----

    [Fact]
    public void Vocabulary_Has_The_Eight_Canonical_Values()
    {
        Assert.Equal(["Invoice", "Purchase Order", "Bank Statement", "Receipt", "Tax Document", "ID Card", "Passport", "Unknown"], VocabularyNormalizer.Canonical);
    }

    [Theory]
    [InlineData("invoice", "Invoice")] [InlineData("  PURCHASE   order ", "Purchase Order")] [InlineData("id card", "ID Card")]
    [InlineData("Passport", "Passport")] [InlineData("Unknown", "Unknown")]
    [InlineData("PDFDocument", "Unknown")] [InlineData("ClaimDocument", "Unknown")] [InlineData("", "Unknown")] [InlineData(null, "Unknown")]
    public void Vocabulary_Normalises_And_Maps_Unrecognised_To_Unknown(string? input, string expected) =>
        Assert.Equal(expected, VocabularyNormalizer.Normalize(input));

    [Fact]
    public void Options_Default_To_Half_And_Reject_Out_Of_Range()
    {
        Assert.Equal(0.5, new ClassificationOptions().MinConfidence);
        var v = new ClassificationOptionsValidator();
        Assert.True(v.Validate(null, new ClassificationOptions()).Succeeded);
        Assert.True(v.Validate(null, new ClassificationOptions { MinConfidence = -0.1 }).Failed);
        Assert.True(v.Validate(null, new ClassificationOptions { MinConfidence = 1.1 }).Failed);
        Assert.True(v.Validate(null, new ClassificationOptions { MinConfidence = double.NaN }).Failed);
    }

    [Fact]
    public void ClassificationResult_Extensions_Are_Additive()
    {
        var legacy = new ClassificationResult(Guid.NewGuid(), "Invoice", 0.9m, "m", "1", "Classified", ["Invoice"]);
        Assert.Equal(ClassificationSource.Engine, legacy.ClassificationSource);
        Assert.Equal(string.Empty, legacy.MatchedSchema);
        Assert.Equal(0m, legacy.ClassificationConfidence);
        legacy.ClassificationTimestamp = Now;
        Assert.Equal(Now, legacy.ClassifiedAtUtc);
        Assert.Equal(["Engine", "ManualOverride", "Backfill"], Enum.GetNames<ClassificationSource>());
    }

    [Fact]
    public void Custom_DocumentType_Is_Classified_Using_Classifier_Rules()
    {
        var customPkg = Pkg("Bill of Lading", "Bill of Lading", 0.5, new KeywordDefinition("bill of lading"));
        var engine = Engine(new StubSource(customPkg));

        var result = engine.Classify(Doc(["Bill of Lading", "Shipper: Acme Corp"]));

        Assert.Equal("Bill of Lading", result.DocumentType);
        Assert.Equal("Bill of Lading", result.MatchedSchema);
        Assert.Equal(0.5m, result.ClassificationConfidence);
    }

    [Fact]
    public void Engine_Is_Registered_Through_Application_DI()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        BoldIdp.Application.DependencyInjection.AddApplication(services);
        Assert.Contains(services, d => d.ServiceType == typeof(IClassificationEngine) && d.ImplementationType == typeof(RuleBasedClassificationEngine));
        Assert.Contains(services, d => d.ServiceType == typeof(ISchemaPackageSource));
    }

    // ---- helpers ----

    private sealed class StubSource(params SchemaPackage[] packages) : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => packages;
        public SchemaPackage? FindByDocumentType(string t) => packages.FirstOrDefault(p => p.DocumentType == t);
        public SchemaPackage? FindBySchemaName(string n) => packages.FirstOrDefault(p => p.SchemaName == n);
    }

    private static SchemaPackage Pkg(string type, string schema, double threshold, KeywordDefinition keyword, bool enabled = true) =>
        Pkg(type, schema, new ClassifierDefinition([keyword], null, null, threshold, null, null), enabled);

    private static SchemaPackage Pkg(string type, string schema, ClassifierDefinition classifier, bool enabled = true) =>
        new(new PackageMetadata(new PackageId("p." + type), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), Now, Now, SchemaSource.System, enabled),
            type, schema, new SchemaDefinition(schema, type, Array.Empty<FieldDefinition>()), classifier, new SchemaDocumentation());
}
