using System.Security.Cryptography;
using System.Text.Json;
using BoldIdp.Application;
using BoldIdp.Application.Ai;
using BoldIdp.Application.Identity;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain;
using BoldIdp.Domain.Ai;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Ai;
using BoldIdp.Infrastructure.Identity;
using BoldIdp.Infrastructure.Integrations;
using BoldIdp.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests.Ai;

public sealed class AiMaskingTests
{
    private static readonly AiMaskingPolicy All = new(AiMaskingMode.All, new HashSet<string>(), false);

    private static string Masked(string text, AiMaskingPolicy? policy = null, params string[] sensitive) =>
        AiMasking.MaskText(text, policy ?? All, sensitive, new AiMask());

    [Theory]
    [InlineData("Card 4111 1111 1111 1111 expires", "Card [CARD_NUMBER#1: 16 digits] expires")]
    [InlineData("IBAN GB82 WEST 1234 5698 7654 32", "IBAN [IBAN#1: 22 characters]")]
    [InlineData("Aadhaar 2345 6789 0124", "Aadhaar [AADHAAR#1: 12 digits]")]
    [InlineData("PAN ABCPE1234F", "PAN [PAN#1: 10 characters]")]
    [InlineData("IFSC SBIN0001234", "IFSC [IFSC#1: 11 characters]")]
    [InlineData("SWIFT/BIC: SBININBB", "SWIFT/BIC: [SWIFT_BIC#1: 8 characters]")]
    [InlineData("SSN 123-45-6789", "SSN [SSN#1: 9 digits]")]
    [InlineData("A/c No 123456789012", "A/c No [ACCOUNT_NUMBER#1: 12 digits]")]
    [InlineData("Mail ravi.kumar@example.com today", "Mail [EMAIL#1: email address] today")]
    [InlineData("Call +91 98765 43210", "Call [PHONE#1: 12 digits]")]
    [InlineData("Phone: 044 2345 6789", "Phone: [PHONE#1: 11 digits]")]
    [InlineData("Mobile 9876543210", "Mobile [PHONE#1: 10 digits]")]
    public void Finds_each_kind_of_sensitive_value(string text, string expected) => Assert.Equal(expected, Masked(text));

    [Theory]
    [InlineData("Invoice No INV234 Date 14/12/2026 Total 2,750.00")]
    [InlineData("Order 4111111111111112")]           // fails the Luhn check
    [InlineData("Ref 2345 6789 0125")]                // fails the Verhoeff check
    [InlineData("IBAN GB82 WEST 1234 5698 7654 33")]  // fails mod 97
    [InlineData("Order number 123456789012")]         // a long number without an account label
    [InlineData("CUSTOMER SERVICE")]                  // eight capitals, but no SWIFT or BIC label
    [InlineData("Quantity 1234567890")]               // ten digits, not a mobile number, no phone label
    public void Leaves_ordinary_document_values_alone(string text) => Assert.Equal(text, Masked(text));

    [Fact]
    public void The_same_value_gets_the_same_placeholder_and_answers_are_restored()
    {
        var mask = new AiMask();
        var first = AiMasking.MaskText("A/c 123456789012 and 987654321098", All, [], mask);
        var again = AiMasking.MaskText("Account 123456789012", All, [], mask);

        Assert.Equal("A/c [ACCOUNT_NUMBER#1: 12 digits] and [ACCOUNT_NUMBER#2: 12 digits]", first);
        Assert.Equal("Account [ACCOUNT_NUMBER#1: 12 digits]", again);
        Assert.Equal(2, mask.Count);
        Assert.Equal("123456789012", mask.Unmask("[ACCOUNT_NUMBER#1: 12 digits]"));
        Assert.Equal("123456789012", mask.Unmask("[ACCOUNT_NUMBER#1]"));
        Assert.Equal("No 987654321098 here", mask.Unmask("No [ACCOUNT_NUMBER#2] here"));
        Assert.Equal("[ACCOUNT_NUMBER#9]", mask.Unmask("[ACCOUNT_NUMBER#9]"));
        Assert.Null(mask.Unmask(null));
    }

    [Fact]
    public void Last_four_digits_are_shown_only_when_allowed()
    {
        var keep = All with { KeepLastFour = true };
        Assert.Equal("A/c [ACCOUNT_NUMBER#1: 12 digits, ends 9012]", Masked("A/c 123456789012", keep));
        Assert.Equal("PAN [PAN#1: 10 characters]", Masked("PAN ABCPE1234F", keep));
    }

    [Fact]
    public void Selected_masks_only_the_chosen_kinds_and_off_masks_nothing()
    {
        var emailOnly = new AiMaskingPolicy(AiMaskingMode.Selected, new HashSet<string> { AiMaskingCategories.Email }, false);
        Assert.Equal("[EMAIL#1: email address] PAN ABCPE1234F", Masked("a@b.com PAN ABCPE1234F", emailOnly));
        Assert.Equal("a@b.com", Masked("a@b.com", AiMaskingPolicy.Off));
    }

    [Fact]
    public void Values_of_sensitive_fields_are_masked_wherever_they_appear()
    {
        // Each spelling gets its own placeholder, so each is restored exactly as written.
        Assert.Equal("Holder [SENSITIVE#1: 9 characters], to [SENSITIVE#2: 9 characters]", Masked("Holder Ravi Kumar, to RAVI KUMAR", null, "Ravi Kumar"));
        Assert.Equal("Holder Ravi Kumar", Masked("Holder Ravi Kumar", new AiMaskingPolicy(AiMaskingMode.Selected, new HashSet<string> { AiMaskingCategories.Pan }, false), "Ravi Kumar"));
    }

    [Fact]
    public void Masked_entries_keep_ids_and_boxes()
    {
        var box = new AiBox(1, 1, 2, 3, 4, null, null);
        var entries = new[] { new AiTextEntry("L1", 1, "PAN ABCPE1234F", box, [new AiWord(0, 3, box)]) };

        var (masked, mask) = AiMasking.Apply(entries, All);

        Assert.Equal(("L1", "PAN [PAN#1: 10 characters]"), (masked[0].Id, masked[0].Text));
        Assert.Same(box, masked[0].Box);
        Assert.Empty(masked[0].Words);
        Assert.Equal(1, mask.Count);
        Assert.Same(entries, AiMasking.Apply(entries, AiMaskingPolicy.Off).Entries);
    }

    [Theory]
    [InlineData("4111111111111111", true)]
    [InlineData("4111111111111112", false)]
    public void Luhn(string digits, bool valid) => Assert.Equal(valid, AiMasking.Luhn(digits));

    [Theory]
    [InlineData("GB82WEST12345698765432", true)]
    [InlineData("DE89370400440532013000", true)]
    [InlineData("GB82WEST12345698765433", false)]
    public void Iban(string iban, bool valid) => Assert.Equal(valid, AiMasking.IbanValid(iban));

    [Theory]
    [InlineData("234567890124", true)]
    [InlineData("234567890125", false)]
    public void Verhoeff(string digits, bool valid) => Assert.Equal(valid, AiMasking.Verhoeff(digits));
}

/// <summary>Masking and "Never send to AI" inside the extraction and classification calls.</summary>
public sealed class AiMaskingFlowTests
{
    private static readonly IReadOnlyList<OcrTextLine> Lines =
    [
        new(1, "Bank State Bank of India", 50, 40, 300, 20),
        new(1, "A/c No 123456789012 IFSC SBIN0001234", 50, 80, 400, 20),
        new(1, "Holder Ravi Kumar", 50, 120, 200, 20),
    ];

    private static readonly SchemaDefinition Schema = new("Bank", "Bank Statement",
    [
        new FieldDefinition("AccountNumber", FieldDataType.String, false, ["A/c No"], 1),
        new FieldDefinition("AccountHolder", FieldDataType.String, false, null, 2) { Sensitive = true },
    ]);

    private readonly InMemoryAiSettingsRepository _settings = new();
    private readonly FakeAiClient _client = new();
    private readonly AesGcmSecretProtector _protector = new(RandomNumberGenerator.GetBytes(32));
    private readonly AiInvoker _invoker;

    public AiMaskingFlowTests()
    {
        var tenant = new DefaultTenantProvider();
        var clock = new FixedAiClock();
        var variables = new InMemoryEnvironmentVariableRepository();
        var settingsService = new AiSettingsService(_settings, variables, _protector, new SecretResolver(variables, _protector), _client,
            new AdminAuditLog(new InMemoryAdminAuditEventRepository(), tenant, clock, NullLogger<AdminAuditLog>.Instance), tenant, clock);
        _invoker = new AiInvoker(_settings, settingsService, _client, new AiUsageService(new InMemoryAiUsageRepository(), tenant, clock), tenant);
    }

    private Task TurnOnAsync(AiMaskingMode masking) => _settings.SaveAsync(new TenantAiSettings
    {
        TenantId = DefaultTenant.Id, Enabled = true, Provider = AiProvider.OpenRouter, BaseUrl = "https://openrouter.ai/api/v1",
        Model = "vendor/model", EncryptedApiKey = _protector.Protect("sk"), MaskingMode = masking,
    });

    private static DocumentContext Document(params ExtractedField[] fields) => new()
    {
        ExtractionResult = new ExtractionResult(Guid.NewGuid(), "Syncfusion", fields.ToDictionary(f => f.Name, f => f.Value), fields.ToList()),
    };

    [Fact]
    public async Task Extraction_sends_placeholders_and_restores_the_real_value_before_grounding()
    {
        await TurnOnAsync(AiMaskingMode.All);
        var document = Document(new ExtractedField { Name = "AccountHolder", Value = "Ravi Kumar", Confidence = 0.95m });
        _client.Returns(AiCompletionResult.Ok("""{"f1":{"value":"[ACCOUNT_NUMBER#1]","source":"L2"}}""", 1, 1));

        var outcome = await new AiFieldExtractionService(_invoker).RunAsync(document, Schema, null, _ => Task.FromResult(Lines));

        var input = Assert.Single(_client.Calls).Request.Input;
        Assert.DoesNotContain("123456789012", input);
        Assert.DoesNotContain("SBIN0001234", input);
        Assert.DoesNotContain("Ravi Kumar", input);
        Assert.Contains("[L2] A/c No [ACCOUNT_NUMBER#1: 12 digits] IFSC [IFSC#1: 11 characters]", input);
        Assert.Contains("[L3] Holder [SENSITIVE#1: 9 characters]", input);
        Assert.Equal(1, outcome.Filled);
        var field = Assert.Single(document.ExtractionResult!.DetailedFields, f => f.Name == "AccountNumber");
        Assert.Equal("123456789012", field.Value);
        Assert.Equal(0.95m, field.Confidence);
        var entry = Assert.Single(document.AuditTrail);
        Assert.Equal("on", entry.Metadata["masking"]);
        Assert.Equal("3", entry.Metadata["maskedValues"]);
    }

    [Fact]
    public async Task With_masking_off_the_text_is_sent_as_it_is()
    {
        await TurnOnAsync(AiMaskingMode.Off);
        _client.Returns(AiCompletionResult.Ok("""{"f1":{"value":null,"source":null},"f2":{"value":null,"source":null}}""", 1, 1));

        await new AiFieldExtractionService(_invoker).RunAsync(Document(), Schema, null, _ => Task.FromResult(Lines));

        Assert.Contains("123456789012", _client.Calls.Single().Request.Input);
    }

    [Fact]
    public async Task A_package_marked_never_send_is_not_extracted_by_AI()
    {
        await TurnOnAsync(AiMaskingMode.Off);
        var invoice = new SystemSchemaPackageLibrary().FindByDocumentType("Invoice")!;

        var outcome = await new AiFieldExtractionService(_invoker).RunAsync(Document(), NeverSent(invoice), null, _ => Task.FromResult(Lines));

        Assert.Equal(AiExtractionStatus.NotRun, outcome.Status);
        Assert.Empty(_client.Calls);
    }

    [Fact]
    public async Task Classification_masks_the_text_and_leaves_never_send_types_out()
    {
        await TurnOnAsync(AiMaskingMode.All);
        _client.Returns(AiCompletionResult.Ok("""{"documentType":"Invoice"}""", 1, 1));
        var source = new NeverSendSource("Bank Statement");
        var text = new NormalizedExtractionResult("A/c No 123456789012\nTAX INVOICE", null, null, null, null);
        var rules = new ClassificationResult(Guid.Empty, "Unknown", 0m, "r", "1", "Classified", ["Unknown"]);

        await new AiDocumentClassifier(_invoker, source).ClassifyAsync(new DocumentContext(), rules, text);

        var request = Assert.Single(_client.Calls).Request;
        Assert.DoesNotContain("123456789012", request.Input);
        Assert.DoesNotContain("- Bank Statement", request.Input);
        Assert.Contains("- Invoice", request.Input);
    }

    [Fact]
    public async Task A_rules_type_marked_never_send_is_not_escalated()
    {
        await TurnOnAsync(AiMaskingMode.Off);
        var rules = new ClassificationResult(Guid.Empty, "Bank Statement", 0.2m, "r", "1", "Classified", ["Bank Statement"]) { ClassificationConfidence = 0.2m };

        var outcome = await new AiDocumentClassifier(_invoker, new NeverSendSource("Bank Statement"))
            .ClassifyAsync(new DocumentContext(), rules, new NormalizedExtractionResult("text", null, null, null, null));

        Assert.Equal(AiClassificationStatus.NotRun, outcome.Status);
        Assert.Empty(_client.Calls);
    }

    internal static SchemaPackage NeverSent(SchemaPackage p) =>
        new(p.Metadata, p.DocumentType, p.SchemaName, p.Schema,
            new ClassifierDefinition(p.Classifier.Keywords, p.Classifier.RegexPatterns, p.Classifier.ExamplePhrases, p.Classifier.Threshold,
                p.Classifier.ConfidenceRules, p.Classifier.LlmEscalation, null, p.Classifier.AutoAssignSchema, p.Classifier.ClassificationFields, neverSendToAi: true),
            p.Documentation);

    private sealed class NeverSendSource(string documentType) : ISchemaPackageSource
    {
        private readonly SystemSchemaPackageLibrary _inner = new();

        private SchemaPackage Map(SchemaPackage p) => p.DocumentType == documentType ? NeverSent(p) : p;

        public IReadOnlyList<SchemaPackage> GetAll() => _inner.GetAll().Select(Map).ToList();

        public SchemaPackage? FindByDocumentType(string type) => _inner.FindByDocumentType(type) is { } p ? Map(p) : null;

        public SchemaPackage? FindBySchemaName(string name) => _inner.FindBySchemaName(name) is { } p ? Map(p) : null;
    }
}

/// <summary>The Sensitive and Never-send flags are stored, kept through rebuilds, and invisible in old JSON.</summary>
public sealed class AiSchemaFlagTests
{
    [Fact]
    public void Sensitive_is_written_only_when_true_and_reads_back()
    {
        var plain = new FieldDefinition("Name", FieldDataType.String, false, null, 1);
        var sensitive = plain with { Sensitive = true };

        Assert.DoesNotContain("sensitive", JsonSerializer.Serialize(plain, JsonSerializerOptions.Web));
        var json = JsonSerializer.Serialize(sensitive, JsonSerializerOptions.Web);
        Assert.Contains("\"sensitive\":true", json);
        Assert.True(JsonSerializer.Deserialize<FieldDefinition>(json, JsonSerializerOptions.Web)!.Sensitive);
        Assert.NotEqual(plain, sensitive);
    }

    [Fact]
    public void Field_ids_keep_the_sensitive_flag()
    {
        var schema = new SchemaDefinition("S", "T", [new FieldDefinition("Name", FieldDataType.String, false, null, 1) { Sensitive = true }]);

        var withIds = SchemaFieldIds.Ensure(schema);

        Assert.True(withIds.Fields[0].Sensitive);
        Assert.NotNull(withIds.Fields[0].Id);
    }

    [Fact]
    public void Never_send_is_written_only_when_true_kept_by_settings_and_read_from_the_DTO()
    {
        var invoice = new SystemSchemaPackageLibrary().FindByDocumentType("Invoice")!;
        var marked = AiMaskingFlowTests.NeverSent(invoice).Classifier;

        Assert.DoesNotContain("neverSendToAi", JsonSerializer.Serialize(invoice.Classifier, JsonSerializerOptions.Web));
        Assert.Contains("\"neverSendToAi\":true", JsonSerializer.Serialize(marked, JsonSerializerOptions.Web));
        Assert.True(JsonSerializer.Deserialize<ClassifierDefinition>(JsonSerializer.Serialize(marked, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!.NeverSendToAi);
        Assert.True(invoice.Classifier.CarrySettings(marked).NeverSendToAi);
        Assert.NotEqual(invoice.Classifier, marked);
        var (fromDto, errors) = ClassifierDtoMapper.ToDefinition(new ClassifierDto([new KeywordDto("x", null)], null, null, null, null, null, NeverSendToAi: true));
        Assert.Empty(errors);
        Assert.True(fromDto!.NeverSendToAi);
    }
}
