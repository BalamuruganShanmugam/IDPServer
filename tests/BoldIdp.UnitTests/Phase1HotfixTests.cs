using System.Text;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using BoldIdp.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Phase 1 hotfixes: IDP-EX-001 (no silent extraction failure) and IDP-EX-003 (fallback is detectable).</summary>
public sealed class Phase1ExtractionTests
{
    internal sealed class CapturingLogger<T> : ILogger<T>
    {
        public readonly List<(LogLevel Level, string Text, Exception? Exception)> Entries = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception));
    }

    private sealed class FakeOcr(string? text) : IOcrProvider
    {
        public Task<OcrResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default) =>
            Task.FromResult(new OcrResult { RawText = text ?? string.Empty });
    }

    private static DocumentContext Doc(string name = "bad.pdf", string type = "application/pdf") => new()
    {
        Id = Guid.NewGuid(),
        FileName = name,
        DisplayFileName = name,
        ContentType = type,
        ContentBytes = Encoding.UTF8.GetBytes("this is not a real pdf"),
        ContentLength = 22
    };

    private static (SyncfusionDocumentExtractionProvider Provider, CapturingLogger<SyncfusionDocumentExtractionProvider> Log) Provider(string? ocrText)
    {
        var log = new CapturingLogger<SyncfusionDocumentExtractionProvider>();
        return (new SyncfusionDocumentExtractionProvider(new FakeOcr(ocrText), new SyncfusionLayoutFieldExtractor(), log), log);
    }

    // ---------- IDP-EX-001 ----------

    [Fact]
    public async Task Extractor_Failure_Is_Logged_With_Document_Details_And_The_Exception()
    {
        var (provider, log) = Provider("Invoice Number: INV-9");
        var doc = Doc("broken.pdf");

        await provider.ProcessAsync(doc);

        var error = Assert.Single(log.Entries, e => e.Level == LogLevel.Error);
        Assert.NotNull(error.Exception);
        Assert.Contains(doc.Id.ToString(), error.Text);
        Assert.Contains("broken.pdf", error.Text);
        Assert.Contains("application/pdf", error.Text);
        Assert.Contains(error.Exception!.GetType().Name, error.Text);
        Assert.Contains(error.Exception.Message, error.Text);
        Assert.Contains("StackTraceId=", error.Text);
    }

    [Fact]
    public async Task Extractor_Failure_Keeps_The_Exception_Type_Message_And_StackTraceId_On_The_Result()
    {
        var (provider, log) = Provider("Invoice Number: INV-9");

        var result = await provider.ProcessAsync(Doc());

        var logged = Assert.Single(log.Entries, e => e.Level == LogLevel.Error).Exception!;
        Assert.True(result.Metadata.IsFallback);
        Assert.Equal(logged.GetType().Name, result.Metadata.ErrorType);
        Assert.StartsWith(logged.GetType().Name + ": ", result.Metadata.FailureReason);
        Assert.Contains(logged.Message, result.Metadata.FailureReason);
        Assert.False(string.IsNullOrWhiteSpace(result.Metadata.StackTraceId));
    }

    [Fact]
    public async Task Cancellation_Is_Not_Treated_As_An_Extraction_Failure()
    {
        var (provider, log) = Provider("Invoice Number: INV-9");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await Record.ExceptionAsync(() => provider.ProcessAsync(Doc(), cts.Token));

        Assert.True(result is null || result is OperationCanceledException);
        Assert.DoesNotContain(log.Entries, e => e.Level == LogLevel.Error && e.Exception is OperationCanceledException);
    }

    [Fact]
    public void No_Bare_Catch_Remains_In_The_Extraction_Infrastructure()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "BoldIdp.Infrastructure", "Infrastructure.cs"));

        Assert.DoesNotMatch(@"catch\s*\r?\n\s*\{", source);
        Assert.DoesNotMatch(@"catch\s*\{", source);

        var start = source.IndexOf("public sealed class SyncfusionDocumentExtractionProvider", StringComparison.Ordinal);
        var end = source.IndexOf("private static ExtractionResult BuildFallbackExtraction", StringComparison.Ordinal);
        Assert.Contains("_logger.LogError(", source[start..end]);
    }

    private static ExtractionResult Normalize(SyncfusionDocumentExtractionProvider provider, DocumentContext doc, string rawPayload)
    {
        var method = typeof(SyncfusionDocumentExtractionProvider).GetMethod("NormalizeExtractionPayload", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return (ExtractionResult)method.Invoke(provider, [doc, rawPayload, "Syncfusion Smart Data Extraction", "DataExtractor"])!;
    }

    [Fact]
    public void Unreadable_Extractor_Output_Is_Logged_And_Flagged_Not_Passed_On_As_Real()
    {
        var (provider, log) = Provider(null);
        var doc = Doc("scan.pdf");

        var result = Normalize(provider, doc, "{ this is not valid json");

        var error = Assert.Single(log.Entries, e => e.Level == LogLevel.Error);
        Assert.IsAssignableFrom<System.Text.Json.JsonException>(error.Exception);
        Assert.Contains(doc.Id.ToString(), error.Text);
        Assert.Contains("scan.pdf", error.Text);
        Assert.Contains("StackTraceId=", error.Text);

        Assert.True(result.Metadata.IsFallback);
        Assert.StartsWith(SyncfusionDocumentExtractionProvider.UnreadableOutputReason, result.Metadata.FailureReason);
        Assert.Equal("JsonReaderException", result.Metadata.ErrorType);
        Assert.False(string.IsNullOrWhiteSpace(result.Metadata.StackTraceId));
        Assert.NotEqual(ExtractionOutcome.Real, result.Outcome);
    }

    [Fact]
    public void Unreadable_Output_That_Holds_Text_Fields_Is_A_Fallback_Not_Empty()
    {
        var (provider, _) = Provider(null);

        var result = Normalize(provider, Doc(), "Invoice Number: INV-7\nVendor: ACME");

        Assert.Equal(ExtractionSource.OcrTextFallback, result.Metadata.Source);
        Assert.Equal(ExtractionOutcome.Fallback, result.Outcome);
        Assert.Contains(result.DetailedFields, f => f.Name.Contains("Invoice", StringComparison.OrdinalIgnoreCase) && f.Value == "INV-7");
    }

    [Fact]
    public void Readable_Extractor_Output_Stays_A_Real_Extraction_And_Logs_Nothing()
    {
        var (provider, log) = Provider(null);
        const string payload = "{\"Pages\":[{\"PageNumber\":1,\"PageObjects\":[{\"Type\":\"Text\",\"Content\":{\"Text\":\"Invoice Number: INV-1\"}}]}]}";

        var result = Normalize(provider, Doc(), payload);

        Assert.False(result.Metadata.IsFallback);
        Assert.Equal(ExtractionOutcome.Real, result.Outcome);
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Warning);
    }

    // ---------- IDP-EX-003: the flag survives persistence ----------

    [Fact]
    public void Fallback_Flag_Survives_Being_Saved_And_Read_Back()
    {
        var result = new ExtractionResult(Guid.NewGuid(), "p", new Dictionary<string, string> { ["Invoice Number"] = "1" },
            [new ExtractedField { Name = "Invoice Number", Value = "1", Confidence = 0.9m }])
        {
            Metadata = ExtractionResultMetadata.Fallback(ExtractionSource.OcrTextFallback, "DllNotFoundException: libSkiaSharp", "DllNotFoundException", "trace-9")
        };
        var document = new DocumentContext { Id = result.DocumentId, DisplayFileName = "a.pdf", ExtractionResult = result };

        var stored = ExtractionPersistenceMapper.ToDocumentExtraction(document);
        var reloaded = ExtractionPersistenceMapper.ToExtractionResult(stored);

        Assert.True(reloaded.Metadata.IsFallback);
        Assert.Equal(ExtractionSource.OcrTextFallback, reloaded.Metadata.Source);
        Assert.Equal("DllNotFoundException: libSkiaSharp", reloaded.Metadata.FailureReason);
        Assert.Equal("DllNotFoundException", reloaded.Metadata.ErrorType);
        Assert.Equal("trace-9", reloaded.Metadata.StackTraceId);
        Assert.Equal(ExtractionOutcome.Fallback, reloaded.Outcome);
    }

    [Fact]
    public async Task Fallback_Flag_Survives_The_Real_Extraction_Store()
    {
        var documents = new InMemoryDocumentRepository();
        var store = new InMemoryDocumentExtractionRepository(documents);
        var service = new ExtractionStorageService(store, documents);
        var result = new ExtractionResult(Guid.NewGuid(), "p", new Dictionary<string, string> { ["Invoice Number"] = "1" },
            [new ExtractedField { Name = "Invoice Number", Value = "1", Confidence = 0.9m }])
        {
            Metadata = ExtractionResultMetadata.Fallback(ExtractionSource.OcrTextFallback, "TimeoutException: slow", "TimeoutException", "trace-3")
        };
        var document = new DocumentContext { Id = result.DocumentId, DisplayFileName = "a.pdf", ExtractionResult = result };
        await documents.UpsertAsync(document);

        await service.SaveExtractionAsync(ExtractionPersistenceMapper.ToDocumentExtraction(document));

        var byDocument = await service.GetExtractionByDocumentIdAsync(result.DocumentId);
        Assert.NotNull(byDocument);
        Assert.True(byDocument!.ResultMetadata.IsFallback);
        Assert.Equal("TimeoutException: slow", byDocument.ResultMetadata.FailureReason);

        var onDocument = (await documents.GetByIdAsync(result.DocumentId))!.ExtractionResult!;
        Assert.True(onDocument.Metadata.IsFallback);
        Assert.Equal(ExtractionOutcome.Fallback, onDocument.Outcome);
    }

    [Fact]
    public void Empty_Fallback_Stays_Empty_After_Reload()
    {
        var result = new ExtractionResult(Guid.NewGuid(), "p", new Dictionary<string, string> { ["FileName"] = "a.pdf" },
            [new ExtractedField { Name = "FileName", Value = "a.pdf", Confidence = 1m }])
        {
            Metadata = ExtractionResultMetadata.Fallback(ExtractionSource.MetadataOnly, "NoOutput")
        };
        var document = new DocumentContext { Id = result.DocumentId, DisplayFileName = "a.pdf", ExtractionResult = result };

        var reloaded = ExtractionPersistenceMapper.ToExtractionResult(ExtractionPersistenceMapper.ToDocumentExtraction(document));

        Assert.Equal(ExtractionOutcome.Empty, reloaded.Outcome);
        Assert.Equal(ExtractionSource.MetadataOnly, reloaded.Metadata.Source);
    }

    [Fact]
    public void An_Extraction_Stored_Before_The_Flag_Existed_Reads_As_Real()
    {
        var legacy = new DocumentExtraction(Guid.NewGuid(), "Invoice", "e", "1", 90m, DateTimeOffset.UtcNow,
            [new DocumentExtractionField { FieldName = "Invoice Number", FieldValue = "1", Confidence = 90m }]);

        var reloaded = ExtractionPersistenceMapper.ToExtractionResult(legacy);

        Assert.False(reloaded.Metadata.IsFallback);
        Assert.Equal(ExtractionOutcome.Real, reloaded.Outcome);
    }

    // ---------- IDP-EX-003 ----------

    [Fact]
    public async Task Fallback_Result_Is_Flagged_With_Source_And_Reason()
    {
        var (provider, _) = Provider("Invoice Number: INV-9\nVendor: ACME");

        var result = await provider.ProcessAsync(Doc());

        Assert.True(result.Metadata.IsFallback);
        Assert.Equal(ExtractionSource.OcrTextFallback, result.Metadata.Source);
        Assert.False(string.IsNullOrWhiteSpace(result.Metadata.FailureReason));
        Assert.Equal(ExtractionOutcome.Fallback, result.Outcome);
        Assert.Contains(result.DetailedFields, f => f.Name.Contains("Invoice", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Fallback_With_Only_Document_Metadata_Is_Empty_Not_A_Success()
    {
        var (provider, _) = Provider(string.Empty);

        var result = await provider.ProcessAsync(Doc());

        Assert.True(result.Metadata.IsFallback);
        Assert.Equal(ExtractionSource.MetadataOnly, result.Metadata.Source);
        Assert.Equal(ExtractionOutcome.Empty, result.Outcome);
        Assert.NotEmpty(result.DetailedFields);
        Assert.All(result.DetailedFields, f => Assert.False(ConfidenceCalculator.IsBusinessField(f.Name) && f.Source == "FallbackMetadata"));
    }

    [Fact]
    public async Task Fallback_Is_Logged_As_A_Warning_With_Source_And_Reason()
    {
        var (provider, log) = Provider("Invoice Number: INV-9");
        var doc = Doc("scan.pdf");

        await provider.ProcessAsync(doc);

        var warning = Assert.Single(log.Entries, e => e.Level == LogLevel.Warning && e.Text.StartsWith("Fallback extraction used", StringComparison.Ordinal));
        Assert.Contains(doc.Id.ToString(), warning.Text);
        Assert.Contains("scan.pdf", warning.Text);
        Assert.Contains("OcrTextFallback", warning.Text);
    }

    [Fact]
    public void Outcome_Distinguishes_Real_Fallback_And_Empty()
    {
        ExtractionResult Build(ExtractionResultMetadata meta, params (string Name, string Value)[] fields) => new(Guid.NewGuid(), "p", new Dictionary<string, string>(),
            fields.Select(f => new ExtractedField { Name = f.Name, Value = f.Value, Confidence = 1m }).ToList())
        { Metadata = meta };

        Assert.Equal(ExtractionOutcome.Real, Build(ExtractionResultMetadata.Real, ("Invoice Number", "INV-1")).Outcome);
        Assert.Equal(ExtractionOutcome.Fallback, Build(ExtractionResultMetadata.Fallback(ExtractionSource.OcrTextFallback, "x"), ("Invoice Number", "INV-1")).Outcome);
        Assert.Equal(ExtractionOutcome.Empty, Build(ExtractionResultMetadata.Real).Outcome);
        Assert.Equal(ExtractionOutcome.Empty, Build(ExtractionResultMetadata.Real, ("FileName", "a.pdf"), ("File Size", "10"), ("Document Type", "application/pdf")).Outcome);
        Assert.Equal(ExtractionOutcome.Empty, Build(ExtractionResultMetadata.Fallback(ExtractionSource.MetadataOnly, "NoOutput"), ("FileName", "a.pdf")).Outcome);
    }

    [Fact]
    public void A_Result_Built_Without_Metadata_Is_A_Real_Extraction()
    {
        var legacy = new ExtractionResult(Guid.NewGuid(), "p", new Dictionary<string, string>(), [new ExtractedField { Name = "Total", Value = "5", Confidence = 1m }]);

        Assert.False(legacy.Metadata.IsFallback);
        Assert.Equal(ExtractionSource.DataExtractor, legacy.Metadata.Source);
        Assert.Equal(ExtractionOutcome.Real, legacy.Outcome);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "BoldIdp.Infrastructure")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
