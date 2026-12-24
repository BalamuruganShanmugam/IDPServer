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
    private static AiSensitiveValue V(string field, string value) => new(field, value);

    private static string Masked(string text, params AiSensitiveValue[] values) =>
        AiMasking.MaskText(text, values.OrderByDescending(v => v.Value.Length).ToList(), new AiMask());

    [Fact]
    public void Only_values_of_sensitive_fields_are_masked_named_after_their_field()
    {
        var text = "Holder Ravi Kumar A/c 1234-5678-9012 IFSC SBIN0001234 Invoice INV234 Total 2,750.00";

        var masked = Masked(text, V("AccountHolder", "Ravi Kumar"), V("LineItems[2].Account No", "1234-5678-9012"));

        Assert.Equal("Holder [ACCOUNT_HOLDER#1: 10 characters] A/c [ACCOUNT_NO#1: 12 digits] IFSC SBIN0001234 Invoice INV234 Total 2,750.00", masked);
    }

    [Fact]
    public void The_same_value_gets_the_same_placeholder_and_answers_are_restored()
    {
        var mask = new AiMask();
        var values = new[] { V("Pan", "ABCDE1234F") };

        var first = AiMasking.MaskText("PAN ABCDE1234F", values, mask);
        var second = AiMasking.MaskText("again abcde1234f", values, mask);

        Assert.Equal("PAN [PAN#1: 10 characters]", first);
        Assert.Equal("again [PAN#2: 10 characters]", second);
        Assert.Equal("ABCDE1234F", mask.Unmask("[PAN#1]"));
        Assert.Equal("abcde1234f and ABCDE1234F", mask.Unmask("[PAN#2: 10 characters] and [PAN#1]"));
        Assert.Equal("[OTHER#9]", mask.Unmask("[OTHER#9]"));
    }

    [Fact]
    public void Off_or_no_sensitive_values_masks_nothing_and_short_values_are_left_alone()
    {
        AiTextEntry[] entries = [new("L1", 1, "Holder Ravi Kumar No 12", new AiBox(1, 0, 0, 10, 10, null, null), [])];

        var (off, offMask) = AiMasking.Apply(entries, AiMaskingPolicy.Off, [V("AccountHolder", "Ravi Kumar")]);
        var (none, _) = AiMasking.Apply(entries, AiMaskingPolicy.On, []);
        var (on, onMask) = AiMasking.Apply(entries, AiMaskingPolicy.On, [V("AccountHolder", "Ravi Kumar"), V("Code", "12")]);

        Assert.Same(entries, off);
        Assert.Equal(0, offMask.Count);
        Assert.Same(entries, none);
        Assert.Equal("Holder [ACCOUNT_HOLDER#1: 10 characters] No 12", on.Single().Text);
        Assert.Equal(1, onMask.Count);
    }

    [Fact]
    public void Masked_entries_keep_ids_and_boxes()
    {
        var box = new AiBox(1, 10, 20, 30, 40, null, null);
        AiTextEntry[] entries = [new("T1.R2.C3", 1, "Ravi Kumar", box, [new AiWord(0, 4, box)])];

        var (masked, _) = AiMasking.Apply(entries, AiMaskingPolicy.On, [V("Name", "Ravi Kumar")]);

        var entry = Assert.Single(masked);
        Assert.Equal("T1.R2.C3", entry.Id);
        Assert.Same(box, entry.Box);
        Assert.Empty(entry.Words);
    }

    [Theory]
    [InlineData("AccountNumber", "ACCOUNT_NUMBER")]
    [InlineData("Vendor.TaxId", "TAX_ID")]
    [InlineData("LineItems[3].IBAN", "IBAN")]
    [InlineData("Amount (2)", "AMOUNT")]
    [InlineData("—", "SENSITIVE")]
    public void Labels_come_from_the_field_name(string field, string label) => Assert.Equal(label, AiMasking.Label(field));

    [Fact]
    public void Saved_modes_other_than_off_read_as_on()
    {
        Assert.False(AiMaskingPolicy.From(null).IsOn);
        Assert.False(AiMaskingPolicy.From(new TenantAiSettings { MaskingMode = AiMaskingMode.Off }).IsOn);
        Assert.True(AiMaskingPolicy.From(new TenantAiSettings { MaskingMode = AiMaskingMode.On }).IsOn);
        Assert.True(AiMaskingPolicy.From(new TenantAiSettings { MaskingMode = (AiMaskingMode)2 }).IsOn);
    }
}

public sealed class AiMaskingFlowTests
{
    private static readonly IReadOnlyList<OcrTextLine> Lines =
    [
        new(1, "Bank State Bank of India", 50, 40, 300, 20),
        new(1, "Contact ravi.kumar@example.com SSN 078-05-1120", 50, 80, 400, 20),
        new(1, "Holder Ravi Kumar", 50, 120, 200, 20),
    ];

    // No field is flagged: with masking On, the SDK finds the personal data (email, SSN, ...) in the text itself.
    private static readonly SchemaDefinition Schema = new("Bank", "Bank Statement",
    [
        new FieldDefinition("ContactEmail", FieldDataType.String, false, ["Contact"], 1),
        new FieldDefinition("AccountHolder", FieldDataType.String, false, null, 2),
    ]);
    private readonly InMemoryAiSettingsRepository _settings = new();
    private readonly FakeAiClient _client = new();
    private readonly AesGcmSecretProtector _protector = new(RandomNumberGenerator.GetBytes(32));
    private readonly AiInvoker _invoker;

    public AiMaskingFlowTests() => _invoker = Invoker(_client);

    private AiInvoker Invoker(IAiClient client)
    {
        var tenant = new DefaultTenantProvider();
        var clock = new FixedAiClock();
        var variables = new InMemoryEnvironmentVariableRepository();
        var settingsService = new AiSettingsService(_settings, variables, _protector, new SecretResolver(variables, _protector), client,
            new AdminAuditLog(new InMemoryAdminAuditEventRepository(), tenant, clock, NullLogger<AdminAuditLog>.Instance), tenant, clock);
        return new AiInvoker(_settings, settingsService, client, new AiUsageService(new InMemoryAiUsageRepository(), tenant, clock), tenant);
    }

    private Task TurnOnAsync(AiMaskingMode masking) => _settings.SaveAsync(new TenantAiSettings
    {
        TenantId = DefaultTenant.Id,
        Enabled = true,
        Provider = AiProvider.OpenAI,
        BaseUrl = "https://OpenAI.ai/api/v1",
        Model = "vendor/model",
        EncryptedApiKey = _protector.Protect("sk"),
        MaskingMode = masking,
    });

    private static DocumentContext Document(params ExtractedField[] fields) => new()
    {
        ExtractionResult = new ExtractionResult(Guid.NewGuid(), "Syncfusion", fields.ToDictionary(f => f.Name, f => f.Value), fields.ToList()),
    };

    [Fact]
    public async Task Extraction_sends_placeholders_for_detected_data_and_restores_the_real_value_before_grounding()
    {
        await TurnOnAsync(AiMaskingMode.On);
        var document = Document(new ExtractedField { Name = "AccountHolder", Value = "Ravi Kumar", Confidence = 0.95m },
            new ExtractedField { Name = "ContactEmail", Value = "ravi.kumar@example.com", Confidence = 0.40m });
        _client.Returns(AiCompletionResult.Ok("""{"f1":{"value":"[EMAIL_ADDRESS#1]","source":"L2"}}""", 1, 1));

        var outcome = await new AiFieldExtractionService(_invoker, new SyncfusionSensitiveDetector()).RunAsync(document, Schema, null, _ => Task.FromResult(Lines));

        var input = Assert.Single(_client.Calls).Request.Input;
        Assert.DoesNotContain("ravi.kumar@example.com", input);
        Assert.DoesNotContain("078-05-1120", input);
        Assert.Contains("[L2] Contact [EMAIL_ADDRESS#1: 22 characters] SSN [US_SSN#1: 9 digits]", input);
        // A person's name is not a pattern the SDK detects, so it is sent as it is.
        Assert.Contains("[L3] Holder Ravi Kumar", input);
        Assert.Equal(1, outcome.Filled);
        var field = Assert.Single(document.ExtractionResult!.DetailedFields, f => f.Name == "ContactEmail");
        Assert.Equal("ravi.kumar@example.com", field.Value);
        Assert.Equal(0.95m, field.Confidence);
        var entry = Assert.Single(document.AuditTrail);
        Assert.Equal("on", entry.Metadata["masking"]);
        Assert.Equal("2", entry.Metadata["maskedValues"]);
    }

    /// <summary>Every request for a document (its type, then its fields) through the real client: the HTTP bodies hold no personal data.</summary>
    [Fact]
    public async Task Personal_data_is_masked_when_AI_chooses_the_document_type()
    {
        await _settings.SaveAsync(new TenantAiSettings
        {
            TenantId = DefaultTenant.Id,
            Enabled = true,
            Provider = AiProvider.AzureOpenAI,
            BaseUrl = "https://contoso.openai.azure.com",
            DeploymentName = "dep",
            EncryptedApiKey = _protector.Protect("sk"),
            MaskingMode = AiMaskingMode.On,
        });
        static string Reply(string json) => JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { role = "assistant", content = json }, finish_reason = "stop" } },
            usage = new { prompt_tokens = 1, completion_tokens = 1 },
        });
        var http = new ScriptedHandler()
            .Then(System.Net.HttpStatusCode.OK, Reply("""{"documentType":"Invoice"}"""))
            .Then(System.Net.HttpStatusCode.OK, Reply("""{"f1":{"value":"[EMAIL_ADDRESS#1]","source":"L2"},"f2":{"value":null,"source":null}}"""));
        var invoker = Invoker(new SyncfusionAiClient(http));
        var detector = new SyncfusionSensitiveDetector();
        var document = Document();
        var text = new NormalizedExtractionResult(string.Join('\n', Lines.Select(l => l.Text)), null, null, null, null);
        var rules = new ClassificationResult(Guid.Empty, "Unknown", 0m, "r", "1", "Classified", ["Unknown"]);

        var type = await new AiDocumentClassifier(invoker, new SystemSchemaPackageLibrary(), detector).ClassifyAsync(document, rules, text);
        await new AiFieldExtractionService(invoker, detector).RunAsync(document, Schema, null, _ => Task.FromResult(Lines));

        Assert.Equal(AiClassificationStatus.Classified, type.Status);
        Assert.Equal(2, http.Sent.Count);
        Assert.All(http.Sent, sent =>
        {
            Assert.DoesNotContain("ravi.kumar@example.com", sent.Body);
            Assert.DoesNotContain("078-05-1120", sent.Body);
            Assert.Contains("[EMAIL_ADDRESS#1: 22 characters]", sent.Body);
            Assert.Contains("[US_SSN#1: 9 digits]", sent.Body);
        });
        Assert.All(document.AuditTrail, e => Assert.Equal("2", e.Metadata["maskedValues"]));
        Assert.Equal("ravi.kumar@example.com", Assert.Single(document.ExtractionResult!.DetailedFields).Value);
    }

    [Fact]
    public async Task With_masking_off_the_text_is_sent_as_it_is()
    {
        await TurnOnAsync(AiMaskingMode.Off);
        _client.Returns(AiCompletionResult.Ok("""{"f1":{"value":null,"source":null},"f2":{"value":null,"source":null}}""", 1, 1));

        await new AiFieldExtractionService(_invoker).RunAsync(Document(), Schema, null, _ => Task.FromResult(Lines));

        Assert.Contains("ravi.kumar@example.com", _client.Calls.Single().Request.Input);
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
    public async Task Classification_leaves_never_send_types_out()
    {
        await TurnOnAsync(AiMaskingMode.On);
        _client.Returns(AiCompletionResult.Ok("""{"documentType":"Invoice"}""", 1, 1));
        var source = new NeverSendSource("Bank Statement");
        var text = new NormalizedExtractionResult("A/c No 123456789012\nTAX INVOICE", null, null, null, null);
        var rules = new ClassificationResult(Guid.Empty, "Unknown", 0m, "r", "1", "Classified", ["Unknown"]);

        await new AiDocumentClassifier(_invoker, source).ClassifyAsync(new DocumentContext(), rules, text);

        var request = Assert.Single(_client.Calls).Request;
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

/// <summary>The Never-send flag is stored, kept through rebuilds, and invisible in old JSON.</summary>
public sealed class AiSchemaFlagTests
{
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
