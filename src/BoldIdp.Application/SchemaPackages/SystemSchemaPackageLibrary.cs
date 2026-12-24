using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>
/// The eight built-in system packages of FR-7O, code-defined and read-only (FR-7C). It is the single source of truth
/// for the document type to schema mapping, default fields and default classifier rules. Configuration data only:
/// nothing is classified, mapped or executed. Mapping targets other than the SAP invoice example are placeholders (D9).
/// </summary>
public sealed class SystemSchemaPackageLibrary : ISchemaPackageSource
{
    /// <summary>Weight for generic terms. Kept below every package threshold so a lone weak term cannot decide (R20).</summary>
    public const double WeakKeywordWeight = 0.3;

    /// <summary>Weight for specific terms.</summary>
    public const double StrongKeywordWeight = 0.8;

    private static readonly DateTimeOffset Created = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly string[] WeakTerms = ["tax", "tin", "return", "total", "account", "statement"];

    private sealed record Row(string Id, string Schema, string Type, string[] Fields, string[] Required, string[] Keywords, double Threshold);

    private static readonly Row[] Rows =
    [
        new("system.invoice-processing", "Invoice Processing", "Invoice",
            ["InvoiceNumber", "InvoiceDate", "VendorName", "VendorAddress", "PurchaseOrderNumber", "Currency", "SubtotalAmount", "TaxAmount", "TotalAmount", "PaymentTerms", "DueDate", "LineItems", "BillToName", "BillToAddress", "ShipToAddress", "DiscountAmount"],
            ["InvoiceNumber", "InvoiceDate", "VendorName", "TotalAmount"],
            ["invoice", "invoice number", "amount due", "bill to", "payment terms", "vendor"], 0.70),
        new("system.purchase-orders", "Purchase Orders", "Purchase Order",
            ["PONumber", "PODate", "SupplierName", "BuyerName", "DeliveryDate", "Currency", "TotalAmount", "LineItems", "BuyerAddress", "SupplierAddress", "ShipToAddress", "PaymentTerms", "SubtotalAmount", "TaxAmount"],
            ["PONumber", "SupplierName", "TotalAmount"],
            ["purchase order", "po number", "supplier", "buyer", "delivery date"], 0.70),
        new("system.bank-statements", "Bank Statements", "Bank Statement",
            ["AccountNumber", "AccountName", "StatementPeriod", "OpeningBalance", "ClosingBalance", "Transactions", "BankName", "AccountHolderAddress", "Currency", "StatementStartDate", "StatementEndDate"],
            ["AccountNumber", "ClosingBalance"],
            ["statement", "account", "opening balance", "closing balance", "transaction"], 0.70),
        new("system.receipt-processing", "Receipt Processing", "Receipt",
            ["MerchantName", "ReceiptDate", "ReceiptNumber", "TaxAmount", "TotalAmount", "PaymentMethod", "LineItems", "MerchantAddress", "Currency", "SubtotalAmount", "TipAmount"],
            ["MerchantName", "TotalAmount"],
            ["receipt", "merchant", "payment method", "total", "tax"], 0.70),
        new("system.tax-processing", "Tax Processing", "Tax Document",
            ["TaxpayerName", "TINNumber", "TaxYear", "TaxAmount", "FilingDate", "TaxpayerAddress", "TaxAuthority", "TotalIncome", "TaxableIncome", "TaxPaid", "TaxRefund", "FormType"],
            ["TaxpayerName", "TaxYear"],
            ["tax", "tin", "tax year", "assessment", "return"], 0.70),
        new("system.identity-documents", "Identity Documents", "ID Card",
            ["FullName", "DateOfBirth", "DocumentNumber", "Nationality", "IssueDate", "ExpiryDate", "Address", "Gender", "IssuingAuthority", "IsExpired"],
            ["FullName", "DocumentNumber"],
            ["identity", "date of birth", "nationality", "card number"], 0.70),
        new("system.passport-processing", "Passport Processing", "Passport",
            ["PassportNumber", "FullName", "Nationality", "DateOfBirth", "IssueDate", "ExpiryDate", "PlaceOfBirth", "Gender", "IssuingCountry", "IssuingAuthority", "MRZLine1", "MRZLine2"],
            ["PassportNumber", "FullName"],
            ["passport", "nationality", "country code", "passport number"], 0.70),
        new("system.document-classifier", "Document Classifier", "Unknown",
            ["DetectedType", "ClassificationConfidence", "ClassificationNotes", "ConfidenceScore", "MatchedSchema"],
            ["DetectedType"],
            [], 0.50)
    ];

    private static readonly IReadOnlyList<SchemaPackage> Packages = Rows.Select(Build).ToArray();

    public IReadOnlyList<SchemaPackage> GetAll() => Packages;

    public SchemaPackage? FindByDocumentType(string documentType) =>
        Packages.FirstOrDefault(p => string.Equals(p.DocumentType, documentType, StringComparison.OrdinalIgnoreCase));

    public SchemaPackage? FindBySchemaName(string schemaName) =>
        Packages.FirstOrDefault(p => string.Equals(p.SchemaName, schemaName, StringComparison.OrdinalIgnoreCase));

    private static SchemaPackage Build(Row r)
    {
        var fields = r.Fields.Select((name, i) => WithColumns(r.Type, Field(name, i + 1, r.Required.Contains(name)))).ToArray();
        var schema = new SchemaDefinition(r.Schema, r.Type, fields, DefaultRules(r.Type));

        var seed = ClassifierSeed(r.Type);
        var keywords = r.Keywords.Concat(seed.Keywords).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(k => new KeywordDefinition(k, WeakTerms.Contains(k) ? WeakKeywordWeight : StrongKeywordWeight)).ToArray();
        var classifier = new ClassifierDefinition(keywords, seed.Patterns, seed.Phrases, r.Threshold, null, new LlmEscalationDefinition(false, 0.0, null));

        var metadata = new PackageMetadata(new PackageId(r.Id), new PackageVersion("1.0.0"), new SchemaVersion("1.0"),
            Created, Created, SchemaSource.System, true);

        return new SchemaPackage(metadata, r.Type, r.Schema, schema, classifier, Docs(r), Mappings(r), [Test(r)],
            reviewSettings: ReviewSettingsDefinition.ForNewSchema());
    }

    /// <summary>
    /// Extra classifier content of the prebuilt packages (S-005R-08R). Keywords stay exactly as the FR-7O table defines them (pinned by
    /// tests), so the extra terms are seeded as example phrases and patterns. Other packages keep their keyword-only classifier.
    /// </summary>
    private static (string[] Keywords, string[] Patterns, string[] Phrases) ClassifierSeed(string documentType) => documentType switch
    {
        "Invoice" => ([], [@"INV-\d+", @"\bInvoice\s*(No|#|Number)\b"], ["Please remit payment within 30 days", "Invoice date"]),
        "Bank Statement" => ([], [], ["account balance", "statement period"]),
        "ID Card" => ([], [], ["identity card", "date of birth", "id number"]),
        _ => ([], [], [])
    };

    private static SchemaRuleDefinition Rule(string id, SchemaRuleType type, string expression, string message) =>
        new(id, type, SchemaRuleSeverity.Error, expression, message);

    // The discount may be missing, or printed as a positive or a negative amount; it is always deducted.
    private const string InvoiceTotal =
        "(subtotalAmount + taxAmount == totalAmount && discountAmount == null)"
        + " || (discountAmount != null && discountAmount >= 0 && subtotalAmount - discountAmount + taxAmount == totalAmount)"
        + " || (discountAmount != null && discountAmount < 0 && subtotalAmount + discountAmount + taxAmount == totalAmount)";

    /// <summary>Baseline rules of the prebuilt packages. Field names follow each package's schema.</summary>
    private static IReadOnlyList<SchemaRuleDefinition> DefaultRules(string documentType) => documentType switch
    {
        "Bank Statement" =>
        [
            Rule("opening-balance-check", SchemaRuleType.NumericValidation, "openingBalance >= 0", "Opening Balance cannot be negative."),
            Rule("closing-balance-check", SchemaRuleType.NumericValidation, "closingBalance >= 0", "Closing Balance cannot be negative."),
            Rule("statement-period-required", SchemaRuleType.RequiredField, "statementPeriod != null", "Statement Period is required.")
        ],
        "Invoice" =>
        [
            Rule("invoice-number-required", SchemaRuleType.RequiredField, "invoiceNumber != null", "Invoice Number is required."),
            Rule("invoice-date-before-due-date", SchemaRuleType.CrossFieldValidation, "invoiceDate <= dueDate", "Invoice Date must be before Due Date."),
            Rule("invoice-total-check", SchemaRuleType.CrossFieldValidation, InvoiceTotal, "Subtotal - Discount + Tax must equal Total Amount.")
        ],
        "ID Card" =>
        [
            Rule("full-name-required", SchemaRuleType.RequiredField, "fullName != null", "Name is required."),
            Rule("id-number-required", SchemaRuleType.RequiredField, "documentNumber != null", "ID Number is required.")
        ],
        _ => []
    };

    /// <summary>
    /// Columns of the library's tables (FR-7D.1). A table without columns cannot be saved, so every system table ships with the
    /// columns its documents usually carry. Tenants edit or extend them in their own copy.
    /// </summary>
    private static FieldDefinition WithColumns(string documentType, FieldDefinition field)
    {
        if (field.DataType != FieldDataType.Table) return field;
        (string Name, FieldDataType Type, bool Required)[] columns = (documentType, field.Name) switch
        {
            ("Bank Statement", "Transactions") =>
            [
                ("Date", FieldDataType.Date, true), ("Description", FieldDataType.String, false),
                ("Amount", FieldDataType.Number, true), ("Balance", FieldDataType.Number, false)
            ],
            ("Receipt", _) =>
            [
                ("Description", FieldDataType.String, true), ("Quantity", FieldDataType.Number, false),
                ("UnitPrice", FieldDataType.Number, false), ("Amount", FieldDataType.Number, true)
            ],
            _ =>
            [
                ("ItemCode", FieldDataType.String, false), ("Description", FieldDataType.String, true), ("Quantity", FieldDataType.Number, false),
                ("UnitPrice", FieldDataType.Number, false), ("Amount", FieldDataType.Number, true)
            ]
        };
        var children = columns.Select((c, i) => new FieldDefinition(c.Name, c.Type, c.Required, null, i + 1)).ToArray();
        return new FieldDefinition(field.Name, field.DataType, field.Required, field.Hints, field.DisplayOrder,
            field.DisplayName, children: children);
    }

    private static FieldDefinition Field(string name, int order, bool required)
    {
        // Pinned types first (FR-7O); everything else is inferred from the name, so system packages never ship a blank label or an all-String schema.
        var type = name switch
        {
            "Currency" => FieldDataType.String,
            "TaxYear" => FieldDataType.Integer,
            "ClassificationConfidence" => FieldDataType.Decimal,
            "DateOfBirth" => FieldDataType.Date,
            "StatementPeriod" => FieldDataType.String, // a range such as "Jan-Mar 2025", not a single date
            "ConfidenceScore" => FieldDataType.Decimal,
            "TotalIncome" or "TaxableIncome" or "TaxPaid" or "TaxRefund" => FieldDataType.Number,
            "TipAmount" => FieldDataType.Number,
            _ => SchemaFieldMetadata.InferType(name)
        };
        return new FieldDefinition(name, type, required, null, order);
    }

    private static MappingDefinition[] Mappings(Row r)
    {
        MappingEntryDefinition[] Placeholders() =>
            r.Required.Select(f => new MappingEntryDefinition(f, "PLACEHOLDER_" + f, MappingTransform.None, true)).ToArray();

        var sap = r.Schema == "Invoice Processing"
            ? new[]
            {
                new MappingEntryDefinition("InvoiceNumber", "REF_DOC_NO"),
                new MappingEntryDefinition("VendorName", "VENDOR"),
                new MappingEntryDefinition("InvoiceDate", "DOC_DATE", MappingTransform.DateIso),
                new MappingEntryDefinition("TotalAmount", "AMOUNT", MappingTransform.Currency)
            }
            : Placeholders();

        return
        [
            new MappingDefinition(MappingDestination.SAP, sap),
            new MappingDefinition(MappingDestination.Dynamics365, Placeholders()),
            new MappingDefinition(MappingDestination.Oracle, Placeholders()),
            new MappingDefinition(MappingDestination.NetSuite, Placeholders()),
            new MappingDefinition(MappingDestination.Salesforce, Placeholders())
        ];
    }

    private static TestDefinition Test(Row r)
    {
        var skeleton = "{" + string.Join(",", r.Fields.Select(f => $"\"{f}\":\"\"")) + "}";
        return new TestDefinition("placeholder-sample.pdf", r.Type, r.Schema, r.Required, skeleton);
    }

    private static SchemaDocumentation Docs(Row r) => new(
        businessDescription: $"{r.Schema} for document type {r.Type}.",
        schemaDescription: $"Schema Name: {r.Schema}\nDocument Type: {r.Type}\nVersion: 1.0\nSupported Fields: {string.Join(", ", r.Fields)}",
        fieldNotes: "Required fields: " + string.Join(", ", r.Required),
        versionNotes: "Package 1.0.0, schema 1.0.",
        erpNotes: "ERP mappings other than the SAP invoice example are placeholders until ERP owners supply targets.",
        migrationNotes: "",
        knownIssues: "Known limitations: placeholder mappings and tests are not production-ready.");
}
