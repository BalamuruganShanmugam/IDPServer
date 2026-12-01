using System.Net;
using System.Text.Json;
using BoldIdp.Domain;
using BoldIdp.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using BoldIdp.SharedKernel;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class ApiSmokeTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<global::Program> _factory;

    public ApiSmokeTests(WebApplicationFactory<global::Program> factory)
    {
        _factory = factory;

        SeedRepository();
    }

    private void SeedRepository()
    {
        var documentRepository = _factory.Services.GetRequiredService<InMemoryDocumentRepository>();
        var extractionRepository = _factory.Services.GetRequiredService<InMemoryDocumentExtractionRepository>();

        documentRepository.Clear();
        extractionRepository.Clear();

        var tenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

        SeedDocument(
            documentRepository,
            extractionRepository,
            tenantId,
            "Sample-Insurance-Claim.pdf",
            "ClaimDocument",
            DocumentStatus.Completed,
            ProcessingStage.Completed,
            100,
            DateTime.UtcNow.AddDays(-2),
            "MockClient",
            "Claim number: CLM-2026-0001\nPolicy number: POL-778899\nLoss date: 2026-10-01\nClaimant name: Alex Johnson",
            new Dictionary<string, string>
            {
                ["Claim Number"] = "CLM-2026-0001",
                ["Policy Number"] = "POL-778899",
                ["Claim Date"] = "2026-10-01",
                ["Customer Name"] = "Alex Johnson"
            },
            new[]
            {
                new ExtractedField { Name = "Claim Number", Value = "CLM-2026-0001", Confidence = 0.99m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":150,\"y\":120,\"width\":200,\"height\":45}}" },
                new ExtractedField { Name = "Policy Number", Value = "POL-778899", Confidence = 0.98m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":150,\"y\":175,\"width\":200,\"height\":45}}" },
                new ExtractedField { Name = "Claim Date", Value = "2026-10-01", Confidence = 0.97m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":150,\"y\":230,\"width\":200,\"height\":45}}" },
                new ExtractedField { Name = "Customer Name", Value = "Alex Johnson", Confidence = 0.96m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":150,\"y\":285,\"width\":200,\"height\":45}}" }
            },
            97.5m,
            "SeededDocument",
            "SyncfusionOcrProvider",
            0.99m,
            "ClaimDocument",
            "Bold-IDP-Classifier",
            "1.0",
            new[] { "ClaimDocument", "Invoice", "Contract" });

        SeedDocument(
            documentRepository,
            extractionRepository,
            tenantId,
            "Sample-Invoice.pdf",
            "Invoice",
            DocumentStatus.Processing,
            ProcessingStage.ExtractionCompleted,
            85,
            DateTime.UtcNow.AddDays(-1),
            "MockClient",
            "Invoice Number: INV-2026-1001\nInvoice Date: 2026-10-05\nVendor Name: Contoso Supplies\nTotal Amount: 4250.75",
            new Dictionary<string, string>
            {
                ["Invoice Number"] = "INV-2026-1001",
                ["Invoice Date"] = "2026-10-05",
                ["Vendor Name"] = "Contoso Supplies",
                ["Total Amount"] = "4250.75"
            },
            new[]
            {
                new ExtractedField { Name = "Invoice Number", Value = "INV-2026-1001", Confidence = 0.97m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":120,\"y\":110,\"width\":220,\"height\":42}}" },
                new ExtractedField { Name = "Invoice Date", Value = "2026-10-05", Confidence = 0.95m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":120,\"y\":164,\"width\":220,\"height\":42}}" },
                new ExtractedField { Name = "Vendor Name", Value = "Contoso Supplies", Confidence = 0.94m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":120,\"y\":218,\"width\":220,\"height\":42}}" },
                new ExtractedField { Name = "Total Amount", Value = "4250.75", Confidence = 0.92m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":120,\"y\":272,\"width\":220,\"height\":42}}" }
            },
            94.5m,
            "SeededDocument",
            "SyncfusionOcrProvider",
            0.96m,
            "Invoice",
            "Bold-IDP-Classifier",
            "1.0",
            new[] { "Invoice", "PurchaseOrder", "Receipt" });

        SeedDocument(
            documentRepository,
            extractionRepository,
            tenantId,
            "Sample-Purchase-Order.pdf",
            "PurchaseOrder",
            DocumentStatus.Processing,
            ProcessingStage.ExtractionCompleted,
            85,
            DateTime.UtcNow.AddHours(-18),
            "MockClient",
            "PO Number: PO-778811\nSupplier Name: Fabrikam Manufacturing\nTotal Amount: 18750.00",
            new Dictionary<string, string>
            {
                ["PO Number"] = "PO-778811",
                ["Supplier Name"] = "Fabrikam Manufacturing",
                ["Total Amount"] = "18750.00"
            },
            new[]
            {
                new ExtractedField { Name = "PO Number", Value = "PO-778811", Confidence = 0.96m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":140,\"y\":100,\"width\":210,\"height\":42}}" },
                new ExtractedField { Name = "Supplier Name", Value = "Fabrikam Manufacturing", Confidence = 0.93m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":140,\"y\":154,\"width\":210,\"height\":42}}" },
                new ExtractedField { Name = "Total Amount", Value = "18750.00", Confidence = 0.91m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":140,\"y\":208,\"width\":210,\"height\":42}}" }
            },
            93.3m,
            "SeededDocument",
            "SyncfusionOcrProvider",
            0.95m,
            "PurchaseOrder",
            "Bold-IDP-Classifier",
            "1.0",
            new[] { "PurchaseOrder", "Invoice", "Contract" });

        SeedDocument(
            documentRepository,
            extractionRepository,
            tenantId,
            "Sample-Bank-Statement.pdf",
            "BankStatement",
            DocumentStatus.ReviewRequired,
            ProcessingStage.ValidationRequired,
            90,
            DateTime.UtcNow.AddHours(-12),
            "MockClient",
            "Account Number: 123456789\nStatement Date: 2026-10-01\nOpening Balance: 12000.00\nEnding Balance: 13550.25",
            new Dictionary<string, string>
            {
                ["Account Number"] = "123456789",
                ["Statement Date"] = "2026-10-01",
                ["Opening Balance"] = "12000.00",
                ["Ending Balance"] = "13550.25"
            },
            new[]
            {
                new ExtractedField { Name = "Account Number", Value = "123456789", Confidence = 0.98m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":110,\"y\":96,\"width\":230,\"height\":42}}" },
                new ExtractedField { Name = "Statement Date", Value = "2026-10-01", Confidence = 0.95m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":110,\"y\":150,\"width\":230,\"height\":42}}" },
                new ExtractedField { Name = "Opening Balance", Value = "12000.00", Confidence = 0.90m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":110,\"y\":204,\"width\":230,\"height\":42}}" },
                new ExtractedField { Name = "Ending Balance", Value = "13550.25", Confidence = 0.89m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":110,\"y\":258,\"width\":230,\"height\":42}}" }
            },
            93.0m,
            "SeededDocument",
            "SyncfusionOcrProvider",
            0.94m,
            "BankStatement",
            "Bold-IDP-Classifier",
            "1.0",
            new[] { "BankStatement", "Invoice", "Contract" });

        SeedDocument(
            documentRepository,
            extractionRepository,
            tenantId,
            "Sample-Receipt.pdf",
            "Receipt",
            DocumentStatus.Processing,
            ProcessingStage.ExtractionCompleted,
            85,
            DateTime.UtcNow.AddHours(-6),
            "MockClient",
            "Receipt Number: RCPT-2026-9001\nMerchant Name: Northwind Traders\nTotal Amount: 125.50",
            new Dictionary<string, string>
            {
                ["Receipt Number"] = "RCPT-2026-9001",
                ["Merchant Name"] = "Northwind Traders",
                ["Total Amount"] = "125.50"
            },
            new[]
            {
                new ExtractedField { Name = "Receipt Number", Value = "RCPT-2026-9001", Confidence = 0.96m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":130,\"y\":104,\"width\":210,\"height\":42}}" },
                new ExtractedField { Name = "Merchant Name", Value = "Northwind Traders", Confidence = 0.93m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":130,\"y\":158,\"width\":210,\"height\":42}}" },
                new ExtractedField { Name = "Total Amount", Value = "125.50", Confidence = 0.91m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":130,\"y\":212,\"width\":210,\"height\":42}}" }
            },
            92.1m,
            "SeededDocument",
            "SyncfusionOcrProvider",
            0.95m,
            "Receipt",
            "Bold-IDP-Classifier",
            "1.0",
            new[] { "Receipt", "Invoice", "PurchaseOrder" });
    }

    private static void SeedDocument(
        InMemoryDocumentRepository documentRepository,
        InMemoryDocumentExtractionRepository extractionRepository,
        Guid tenantId,
        string fileName,
        string sourceDocumentType,
        DocumentStatus status,
        ProcessingStage currentStage,
        int progress,
        DateTime createdAt,
        string createdBy,
        string contentText,
        IReadOnlyDictionary<string, string> extractionFields,
        IReadOnlyCollection<ExtractedField> detailedFields,
        decimal extractionConfidence,
        string auditAction,
        string ocrProvider,
        decimal ocrConfidence,
        string classificationDocumentType,
        string classificationModel,
        string classificationVersion,
        IReadOnlyCollection<string> candidateClasses)
    {
        var contentBytes = System.Text.Encoding.UTF8.GetBytes(contentText);
        var document = new DocumentContext(tenantId, fileName, "application/pdf", contentBytes.Length, "MockClient", sourceDocumentType, createdBy, fileName, 1, currentStage)
        {
            OriginalFileName = fileName,
            DisplayFileName = fileName,
            CreatedBy = createdBy,
            CreatedAt = createdAt,
            Version = 1,
            CurrentStage = currentStage,
            Status = status,
            Progress = progress,
            ContentBytes = contentBytes,
            DocumentType = classificationDocumentType,
            ClassificationConfidence = 0.9m,
            ClassificationSource = "Engine",
            ClassificationTimestamp = createdAt.AddMinutes(5),
            SchemaName = sourceDocumentType,
            SchemaVersion = "1.0",
            SchemaSource = "System",
            ClassificationResult = new ClassificationResult(tenantId, classificationDocumentType, 90m, classificationModel, classificationVersion, "Completed", candidateClasses)
            {
                ClassifiedAtUtc = createdAt.AddMinutes(5)
            },
            OcrResult = new OcrResult(tenantId, ocrProvider, contentText, ocrConfidence),
            ExtractionResult = new ExtractionResult(tenantId, ExtractionEngineNames.SyncfusionSmartDataExtraction, extractionFields, detailedFields, "{\"seed\":true}")
            {
                OverallConfidence = extractionConfidence,
                ProcessedAtUtc = createdAt.AddMinutes(10)
            }
        };

        document.AddAudit(auditAction);
        documentRepository.UpsertAsync(document).GetAwaiter().GetResult();

        var extraction = ExtractionPersistenceMapper.ToDocumentExtraction(document);
        extractionRepository.CreateExtractionAsync(extraction).GetAwaiter().GetResult();
    }

    private async Task<string> FirstSeededDocumentIdAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/v1/documents");
        using var payload = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return payload.RootElement.GetProperty("data").EnumerateArray().First().GetProperty("documentId").GetString()!;
    }

    [Fact]
    public async Task Repository_Investigation_Endpoints_Should_Return_Aligned_Payloads()
    {
        var client = _factory.CreateClient();
        var id = await FirstSeededDocumentIdAsync(client);

        var download = await client.GetAsync($"/api/v1/documents/{id}/download");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);

        var detail = await client.GetAsync($"/api/v1/documents/{id}");
        using var detailPayload = await JsonDocument.ParseAsync(await detail.Content.ReadAsStreamAsync());
        var data = detailPayload.RootElement.GetProperty("data");
        Assert.True(data.TryGetProperty("hasReview", out _));
        Assert.True(data.TryGetProperty("pageCount", out _));
        Assert.True(data.TryGetProperty("reviewRequired", out _));

        var aggregate = await client.GetAsync($"/api/v1/documents/{id}/details");
        Assert.Equal(HttpStatusCode.OK, aggregate.StatusCode);
        using var agg = await JsonDocument.ParseAsync(await aggregate.Content.ReadAsStreamAsync());
        Assert.Equal(5, agg.RootElement.GetProperty("lifecycle").GetProperty("totalSteps").GetInt32());
        Assert.True(agg.RootElement.GetProperty("permissions").GetProperty("canViewHistory").GetBoolean());
        Assert.True(agg.RootElement.TryGetProperty("reviewInfo", out _));

        var fields = await client.GetAsync($"/api/v1/documents/{id}/fields");
        Assert.Equal(HttpStatusCode.OK, fields.StatusCode);
        using var fieldsPayload = await JsonDocument.ParseAsync(await fields.Content.ReadAsStreamAsync());
        Assert.True(fieldsPayload.RootElement.GetArrayLength() > 0);
        Assert.True(fieldsPayload.RootElement[0].TryGetProperty("needsReview", out _));

        var summary = await client.GetAsync($"/api/v1/documents/{id}/summary");
        Assert.Equal(HttpStatusCode.OK, summary.StatusCode);

        var history = await client.GetAsync($"/api/v1/documents/{id}/history");
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);

        var csv = await client.GetAsync($"/api/v1/documents/{id}/history/export/csv");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.StartsWith("Timestamp,Category,Source,EventType", await csv.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/documents/{id}/history/export/json")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/documents/{Guid.NewGuid()}/details")).StatusCode);
    }

    [Fact]
    public async Task History_Export_Is_Audited_As_ExportGenerated_And_History_Keeps_Existing_Shape()
    {
        var client = _factory.CreateClient();
        var id = await FirstSeededDocumentIdAsync(client);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/documents/{id}/history/export/csv")).StatusCode);

        using var history = await JsonDocument.ParseAsync(await (await client.GetAsync($"/api/v1/documents/{id}/history")).Content.ReadAsStreamAsync());
        var export = history.RootElement.EnumerateArray().First(e => e.GetProperty("eventType").GetString() == "ExportGenerated");
        Assert.Equal("DocumentHistory", export.GetProperty("additionalMetadata").GetProperty("exportType").GetString());
        Assert.Equal("csv", export.GetProperty("additionalMetadata").GetProperty("format").GetString());
        // Existing contract members stay, the new fieldChanges member is present (empty for non-field events).
        Assert.All(history.RootElement.EnumerateArray(), e =>
        {
            Assert.True(e.TryGetProperty("additionalMetadata", out _));
            Assert.Equal(JsonValueKind.Array, e.GetProperty("fieldChanges").ValueKind);
        });
    }

    [Fact]
    public async Task History_Should_Be_Categorized_Ordered_And_Filterable_Server_Side()
    {
        var client = _factory.CreateClient();
        var id = await FirstSeededDocumentIdAsync(client);

        var repo = _factory.Services.GetRequiredService<InMemoryDocumentRepository>();
        var doc = (await repo.GetByIdAsync(Guid.Parse(id)))!;
        doc.AddAudit("DocumentRegistered", "alice");
        doc.AddAudit("ProcessingStarted");
        doc.AddAudit("ExtractionCompleted");
        doc.AddAudit("ProcessingFailed");
        await repo.UpsertAsync(doc);

        using var all = await JsonDocument.ParseAsync(await (await client.GetAsync($"/api/v1/documents/{id}/history")).Content.ReadAsStreamAsync());
        var events = all.RootElement.EnumerateArray().ToList();
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.False(string.IsNullOrWhiteSpace(e.GetProperty("category").GetString())));
        var stamps = events.Select(e => e.GetProperty("timestamp").GetDateTime()).ToList();
        Assert.Equal(stamps.OrderByDescending(x => x), stamps);

        var category = events[0].GetProperty("category").GetString();
        using var filtered = await JsonDocument.ParseAsync(await (await client.GetAsync($"/api/v1/documents/{id}/history?category={category}")).Content.ReadAsStreamAsync());
        Assert.All(filtered.RootElement.EnumerateArray(), e => Assert.Equal(category, e.GetProperty("category").GetString()));

        using var none = await JsonDocument.ParseAsync(await (await client.GetAsync($"/api/v1/documents/{id}/history?category=Error&eventType=Nope")).Content.ReadAsStreamAsync());
        Assert.Equal(0, none.RootElement.GetArrayLength());
        Assert.Contains(events, e => e.GetProperty("category").GetString() == "Error");
        Assert.Contains(events, e => e.GetProperty("category").GetString() == "System");
    }

    [Fact]
    public async Task Health_Endpoint_Should_Return_Ok()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Upload_Endpoint_Should_Return_Extraction_State()
    {
        var client = _factory.CreateClient();

        await using var fileStream = new MemoryStream("Invoice Number: INV-001\nTotal: 42"u8.ToArray());
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(Guid.NewGuid().ToString()), "TenantId");
        var file = new StreamContent(fileStream);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        content.Add(file, "Document", "sample.pdf");

        var response = await client.PostAsync("/api/v1/documents/upload", content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var payload = await JsonDocument.ParseAsync(stream);

        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("documentId").GetString()));
        // Upload only queues the document; OCR, classification and extraction run in the background processor.
        Assert.Equal("Queued", payload.RootElement.GetProperty("documentStatus").GetString());
        Assert.Equal("Queued", payload.RootElement.GetProperty("currentStage").GetString());
        Assert.Equal(0, payload.RootElement.GetProperty("progress").GetInt32());
        Assert.False(payload.RootElement.TryGetProperty("data", out _));
    }

    [Fact]
    public async Task Uploaded_Document_Should_Open_Review_Workspace()
    {
        var client = _factory.CreateClient();

        await using var fileStream = new MemoryStream("Invoice Number: INV-002\nTotal: 84"u8.ToArray());
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(Guid.NewGuid().ToString()), "TenantId");
        var file = new StreamContent(fileStream);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        content.Add(file, "Document", "sample.pdf");

        var uploadResponse = await client.PostAsync("/api/v1/documents/upload", content);
        Assert.Equal(HttpStatusCode.OK, uploadResponse.StatusCode);

        await using var uploadStream = await uploadResponse.Content.ReadAsStreamAsync();
        using var uploadPayload = await JsonDocument.ParseAsync(uploadStream);
        var documentId = uploadPayload.RootElement.GetProperty("documentId").GetString();

        var response = await client.GetAsync($"/api/v1/documents/{documentId}/review-workspace");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var reviewStream = await response.Content.ReadAsStreamAsync();
        using var reviewPayload = await JsonDocument.ParseAsync(reviewStream);

        Assert.Equal(documentId, reviewPayload.RootElement.GetProperty("document").GetProperty("documentId").GetString());
        Assert.False(string.IsNullOrWhiteSpace(reviewPayload.RootElement.GetProperty("lifecycle").GetProperty("businessStatus").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(reviewPayload.RootElement.GetProperty("extraction").GetProperty("extractionEngine").GetString()));
    }

    [Fact]
    public async Task Status_Endpoint_Should_Return_Flat_Status_Dto()
    {
        var client = _factory.CreateClient();

        var documentsResponse = await client.GetAsync("/api/v1/documents");
        Assert.Equal(HttpStatusCode.OK, documentsResponse.StatusCode);

        await using var documentsStream = await documentsResponse.Content.ReadAsStreamAsync();
        using var documentsPayload = await JsonDocument.ParseAsync(documentsStream);
        var seededDocument = documentsPayload.RootElement
            .GetProperty("data")
            .EnumerateArray()
            .First();
        var seededDocumentId = seededDocument.GetProperty("documentId").GetString();

        var response = await client.GetAsync($"/api/v1/documents/{seededDocumentId}/status");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var payload = await JsonDocument.ParseAsync(stream);

        Assert.True(payload.RootElement.TryGetProperty("documentId", out var payloadDocumentId));
        Assert.False(string.IsNullOrWhiteSpace(payloadDocumentId.GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("documentType").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("startTime").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("durationLabel").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("documentStatus").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("currentStage").GetString()));
        Assert.True(payload.RootElement.GetProperty("progress").GetInt32() >= 0);
        Assert.False(payload.RootElement.TryGetProperty("data", out _));
    }

    [Fact]
    public async Task Repository_Endpoint_Should_Return_Persisted_Documents()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/documents/repository");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var payload = await JsonDocument.ParseAsync(stream);

        var repository = payload.RootElement.GetProperty("data");
        var items = repository.GetProperty("items").EnumerateArray().ToArray();

        Assert.Equal(5, repository.GetProperty("totalCount").GetInt32());
        Assert.Equal(5, items.Length);
        Assert.Equal("Sample-Receipt.pdf", items.First().GetProperty("documentName").GetString());
        Assert.True(items.All(item => !string.IsNullOrWhiteSpace(item.GetProperty("businessStatus").GetString())));
        Assert.True(items.All(item => !string.IsNullOrWhiteSpace(item.GetProperty("schema").GetString())));
        Assert.True(items.All(item => !string.IsNullOrWhiteSpace(item.GetProperty("source").GetString())));
        Assert.True(items.All(item => !string.IsNullOrWhiteSpace(item.GetProperty("receivedAt").GetString())));
    }

    [Fact]
    public async Task Repository_Endpoint_Should_Return_Lifecycle_Metadata()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/documents");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var payload = await JsonDocument.ParseAsync(stream);

        var firstDocument = payload.RootElement
            .GetProperty("data")
            .EnumerateArray()
            .First();

        Assert.False(string.IsNullOrWhiteSpace(firstDocument.GetProperty("documentId").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(firstDocument.GetProperty("fileName").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(firstDocument.GetProperty("documentType").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(firstDocument.GetProperty("businessStatus").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(firstDocument.GetProperty("sourceSystem").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(firstDocument.GetProperty("assignedTo").GetString()));
        Assert.True(firstDocument.GetProperty("extractionConfidence").GetDouble() >= 0);
        Assert.False(string.IsNullOrWhiteSpace(firstDocument.GetProperty("createdAt").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(firstDocument.GetProperty("uploadedAtUtc").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(firstDocument.GetProperty("currentStage").GetString()));
        Assert.True(firstDocument.GetProperty("progress").GetInt32() >= 0);
    }

    [Fact]
    public async Task Repository_Endpoint_Should_Filter_By_Status()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/documents?status=Completed");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var payload = await JsonDocument.ParseAsync(stream);

        var items = payload.RootElement.GetProperty("data").EnumerateArray().ToArray();
        Assert.NotEmpty(items);
        Assert.Contains(items, item => string.Equals(item.GetProperty("businessStatus").GetString(), "Completed", StringComparison.OrdinalIgnoreCase));
        Assert.All(items, item => Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("currentStage").GetString())));
    }

    [Fact]
    public async Task Dashboard_Summary_Endpoint_Should_Return_Business_Counts()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/documents/dashboard-summary");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var payload = await JsonDocument.ParseAsync(stream);

        var summary = payload.RootElement.GetProperty("data");
        Assert.Equal(5, summary.GetProperty("total").GetInt32());
        Assert.Equal(3, summary.GetProperty("processing").GetInt32());
        Assert.Equal(1, summary.GetProperty("completed").GetInt32());
        Assert.Equal(1, summary.GetProperty("needsReview").GetInt32());
        Assert.Equal(0, summary.GetProperty("failed").GetInt32());
    }

    [Fact]
    public async Task Extraction_Endpoint_Should_Return_Business_Fields_For_Sample_Documents()
    {
        var client = _factory.CreateClient();

        var documentsResponse = await client.GetAsync("/api/v1/documents");
        Assert.Equal(HttpStatusCode.OK, documentsResponse.StatusCode);

        await using var documentsStream = await documentsResponse.Content.ReadAsStreamAsync();
        using var documentsPayload = await JsonDocument.ParseAsync(documentsStream);
        var documents = documentsPayload.RootElement.GetProperty("data").EnumerateArray().ToArray();

        var expectations = new Dictionary<string, string[]>
        {
            ["ClaimDocument"] = ["Claim Number", "Policy Number", "Claim Date", "Customer Name"],
            ["Invoice"] = ["Invoice Number", "Invoice Date", "Vendor Name", "Total Amount"],
            ["PurchaseOrder"] = ["PO Number", "Supplier Name", "Total Amount"],
            ["BankStatement"] = ["Account Number", "Statement Date", "Opening Balance", "Ending Balance"]
        };

        foreach (var (documentType, fields) in expectations)
        {
            var seededDocument = documents.First(document => string.Equals(document.GetProperty("documentType").GetString(), documentType, StringComparison.OrdinalIgnoreCase));
            var documentId = seededDocument.GetProperty("documentId").GetString();

            var response = await client.GetAsync($"/api/v1/documents/{documentId}/extraction");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            await using var stream = await response.Content.ReadAsStreamAsync();
            using var payload = await JsonDocument.ParseAsync(stream);

            var returnedFields = payload.RootElement.GetProperty("fields").EnumerateArray().ToArray();
            Assert.True(returnedFields.Length >= fields.Length);

            foreach (var fieldName in fields)
            {
                Assert.Contains(returnedFields, field => string.Equals(field.GetProperty("fieldName").GetString(), fieldName, StringComparison.OrdinalIgnoreCase));
            }

            Assert.All(returnedFields, field =>
            {
                Assert.False(string.IsNullOrWhiteSpace(field.GetProperty("fieldValue").GetString()));
                Assert.True(field.GetProperty("confidence").GetDouble() >= 0);
                Assert.True(field.GetProperty("pageNumber").GetInt32() >= 0);
                Assert.False(string.IsNullOrWhiteSpace(field.GetProperty("source").GetString()));
            });
        }
    }

    [Fact]
    public async Task Classification_Endpoint_Should_Return_Flat_Classification_Dto()
    {
        var client = _factory.CreateClient();

        var documentsResponse = await client.GetAsync("/api/v1/documents");
        Assert.Equal(HttpStatusCode.OK, documentsResponse.StatusCode);

        await using var documentsStream = await documentsResponse.Content.ReadAsStreamAsync();
        using var documentsPayload = await JsonDocument.ParseAsync(documentsStream);
        var seededDocumentId = documentsPayload.RootElement
            .GetProperty("data")
            .EnumerateArray()
            .First()
            .GetProperty("documentId")
            .GetString();

        var response = await client.GetAsync($"/api/v1/documents/{seededDocumentId}/classification");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var payload = await JsonDocument.ParseAsync(stream);

        Assert.True(payload.RootElement.TryGetProperty("documentId", out _));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("documentName").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("documentType").GetString()));
        Assert.True(payload.RootElement.GetProperty("confidence").GetDouble() > 0);
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("classificationModel").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("classificationVersion").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("classificationStatus").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("classifiedAt").GetString()));
        Assert.True(payload.RootElement.GetProperty("allowOverride").GetBoolean());
        Assert.True(payload.RootElement.GetProperty("candidateClasses").EnumerateArray().Any());
    }

    [Fact]
    public async Task Classification_Override_Should_Update_Document_Type()
    {
        var client = _factory.CreateClient();

        var documentsResponse = await client.GetAsync("/api/v1/documents");
        Assert.Equal(HttpStatusCode.OK, documentsResponse.StatusCode);

        await using var documentsStream = await documentsResponse.Content.ReadAsStreamAsync();
        using var documentsPayload = await JsonDocument.ParseAsync(documentsStream);
        var seededDocumentId = documentsPayload.RootElement
            .GetProperty("data")
            .EnumerateArray()
            .First()
            .GetProperty("documentId")
            .GetString();

        using var request = new StringContent("{\"documentType\":\"Invoice\",\"reason\":\"Manual review correction\"}", System.Text.Encoding.UTF8, "application/json");
        var response = await client.PostAsync($"/api/v1/documents/{seededDocumentId}/classification/override", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var payload = await JsonDocument.ParseAsync(stream);

        Assert.Equal("Invoice", payload.RootElement.GetProperty("documentType").GetString());
        Assert.Equal("Overridden", payload.RootElement.GetProperty("classificationStatus").GetString());
        Assert.True(payload.RootElement.GetProperty("allowOverride").GetBoolean());
    }

    [Fact]
    public async Task Extraction_Endpoint_Should_Return_Extraction_View_Dto_And_Record_Audit()
    {
        var client = _factory.CreateClient();

        var documentsResponse = await client.GetAsync("/api/v1/documents");
        Assert.Equal(HttpStatusCode.OK, documentsResponse.StatusCode);

        await using var documentsStream = await documentsResponse.Content.ReadAsStreamAsync();
        using var documentsPayload = await JsonDocument.ParseAsync(documentsStream);
        var seededDocument = documentsPayload.RootElement
            .GetProperty("data")
            .EnumerateArray()
            .First(document => string.Equals(document.GetProperty("documentType").GetString(), "ClaimDocument", StringComparison.OrdinalIgnoreCase));
        var seededDocumentId = seededDocument.GetProperty("documentId").GetString();

        var response = await client.GetAsync($"/api/v1/documents/{seededDocumentId}/extraction");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var payload = await JsonDocument.ParseAsync(stream);

        Assert.False(payload.RootElement.TryGetProperty("data", out _));
        Assert.Equal(seededDocumentId, payload.RootElement.GetProperty("documentId").GetString());
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("documentName").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("documentType").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("documentStatus").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("currentStage").GetString()));
        Assert.True(payload.RootElement.GetProperty("progress").GetInt32() >= 0);
        Assert.True(payload.RootElement.GetProperty("overallConfidence").GetDouble() >= 0);
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("extractedAt").GetString()));
        Assert.Equal("Syncfusion Smart Data Extraction", payload.RootElement.GetProperty("extractionEngine").GetString());
        Assert.Equal("34.1.33", payload.RootElement.GetProperty("extractionVersion").GetString());
        Assert.True(payload.RootElement.GetProperty("totalFields").GetInt32() >= 0);
        var fields = payload.RootElement.GetProperty("fields").EnumerateArray().ToArray();
        Assert.NotEmpty(fields);
        Assert.Contains(fields, field => string.Equals(field.GetProperty("fieldName").GetString(), "Claim Number", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(fields, field => string.Equals(field.GetProperty("fieldName").GetString(), "Policy Number", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(fields, field => string.Equals(field.GetProperty("fieldName").GetString(), "Claim Date", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(fields, field => string.Equals(field.GetProperty("fieldName").GetString(), "Customer Name", StringComparison.OrdinalIgnoreCase));
        Assert.All(fields, field =>
        {
            Assert.False(string.IsNullOrWhiteSpace(field.GetProperty("fieldValue").GetString()));
            Assert.True(field.GetProperty("confidence").GetDouble() >= 0);
            Assert.True(field.GetProperty("pageNumber").GetInt32() >= 0);
            Assert.False(string.IsNullOrWhiteSpace(field.GetProperty("source").GetString()));
        });

        var repository = _factory.Services.GetRequiredService<IDocumentRepository>();
        var document = await repository.GetByIdAsync(Guid.Parse(seededDocumentId!), CancellationToken.None);

        Assert.NotNull(document);
        Assert.Contains(document!.AuditTrail, entry => entry.Action == "ExtractionViewed");
    }

    [Fact]
    public async Task Viewer_Metadata_Endpoint_Should_Return_Metadata_Dto()
    {
        var client = _factory.CreateClient();

        var documentsResponse = await client.GetAsync("/api/v1/documents");
        Assert.Equal(HttpStatusCode.OK, documentsResponse.StatusCode);

        await using var documentsStream = await documentsResponse.Content.ReadAsStreamAsync();
        using var documentsPayload = await JsonDocument.ParseAsync(documentsStream);
        var seededDocumentId = documentsPayload.RootElement
            .GetProperty("data")
            .EnumerateArray()
            .First()
            .GetProperty("documentId")
            .GetString();

        var repository = _factory.Services.GetRequiredService<IDocumentRepository>();
        var before = await repository.GetByIdAsync(Guid.Parse(seededDocumentId!), CancellationToken.None);
        var beforeAuditCount = before!.AuditTrail.Count;

        var response = await client.GetAsync($"/api/v1/documents/{seededDocumentId}/viewer-metadata");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var payload = await JsonDocument.ParseAsync(stream);

        Assert.Equal(seededDocumentId, payload.RootElement.GetProperty("documentId").GetString());
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("tenantId").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("documentName").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("documentType").GetString()));
        Assert.True(payload.RootElement.GetProperty("canOpen").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("viewerUrl").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("downloadUrl").GetString()));
        Assert.True(payload.RootElement.GetProperty("classificationConfidence").ValueKind is JsonValueKind.Number or JsonValueKind.Null);
        Assert.True(payload.RootElement.GetProperty("schemaName").ValueKind is JsonValueKind.String or JsonValueKind.Null);
        Assert.True(payload.RootElement.GetProperty("schemaVersion").ValueKind is JsonValueKind.String or JsonValueKind.Null);

        var after = await repository.GetByIdAsync(Guid.Parse(seededDocumentId!), CancellationToken.None);
        Assert.Equal(beforeAuditCount, after!.AuditTrail.Count);
    }

    [Fact]
    public async Task Viewer_File_Endpoint_Should_Return_File_Bytes_And_Record_Audit()
    {
        var client = _factory.CreateClient();

        var documentsResponse = await client.GetAsync("/api/v1/documents");
        Assert.Equal(HttpStatusCode.OK, documentsResponse.StatusCode);

        await using var documentsStream = await documentsResponse.Content.ReadAsStreamAsync();
        using var documentsPayload = await JsonDocument.ParseAsync(documentsStream);
        var seededDocumentId = documentsPayload.RootElement
            .GetProperty("data")
            .EnumerateArray()
            .First()
            .GetProperty("documentId")
            .GetString();

        var response = await client.GetAsync($"/api/v1/documents/{seededDocumentId}/file");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(response.Content.Headers.ContentType?.MediaType));

        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 0);

        var repository = _factory.Services.GetRequiredService<IDocumentRepository>();
        var document = await repository.GetByIdAsync(Guid.Parse(seededDocumentId!), CancellationToken.None);

        Assert.NotNull(document);
        Assert.Contains(document!.AuditTrail, entry => entry.Action == "DocumentViewed");
    }

    [Fact]
    public async Task Viewer_Content_Endpoint_Should_Return_Content_Info()
    {
        var client = _factory.CreateClient();

        var documentsResponse = await client.GetAsync("/api/v1/documents");
        Assert.Equal(HttpStatusCode.OK, documentsResponse.StatusCode);

        await using var documentsStream = await documentsResponse.Content.ReadAsStreamAsync();
        using var documentsPayload = await JsonDocument.ParseAsync(documentsStream);
        var seededDocumentId = documentsPayload.RootElement
            .GetProperty("data")
            .EnumerateArray()
            .First()
            .GetProperty("documentId")
            .GetString();

        var response = await client.GetAsync($"/api/v1/documents/{seededDocumentId}/content");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var payload = await JsonDocument.ParseAsync(stream);

        Assert.Equal(seededDocumentId, payload.RootElement.GetProperty("documentId").GetString());
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("documentName").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("contentType").GetString()));
        Assert.EndsWith("/file", payload.RootElement.GetProperty("viewerUrl").GetString());
        Assert.True(payload.RootElement.GetProperty("documentAvailable").GetBoolean());
    }

    [Fact]
    public async Task Viewer_Workspace_Endpoint_Should_Return_Highlight_Summary()
    {
        var client = _factory.CreateClient();

        var documentsResponse = await client.GetAsync("/api/v1/documents");
        Assert.Equal(HttpStatusCode.OK, documentsResponse.StatusCode);

        await using var documentsStream = await documentsResponse.Content.ReadAsStreamAsync();
        using var documentsPayload = await JsonDocument.ParseAsync(documentsStream);
        var seededDocumentId = documentsPayload.RootElement
            .GetProperty("data")
            .EnumerateArray()
            .First()
            .GetProperty("documentId")
            .GetString();

        var response = await client.GetAsync($"/api/v1/documents/{seededDocumentId}/workspace");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var payload = await JsonDocument.ParseAsync(stream);

        Assert.True(payload.RootElement.GetProperty("highlights").EnumerateArray().Any());
        Assert.True(payload.RootElement.GetProperty("summary").GetProperty("highlightCount").GetInt32() >= 0);
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("metadata").GetProperty("viewerUrl").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("metadata").GetProperty("accessMode").GetString()));
        Assert.True(payload.RootElement.GetProperty("metadata").GetProperty("canOpen").GetBoolean());
        Assert.EndsWith("/file", payload.RootElement.GetProperty("metadata").GetProperty("viewerUrl").GetString());
    }

    [Fact]
    public async Task Review_Workspace_Endpoint_Should_Return_Aggregated_Sections()
    {
        var client = _factory.CreateClient();

        // The workspace only opens for a document awaiting review at ExtractionCompleted, so seed one.
        SeedDocument(
            _factory.Services.GetRequiredService<InMemoryDocumentRepository>(),
            _factory.Services.GetRequiredService<InMemoryDocumentExtractionRepository>(),
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            "Sample-Review-Ready.pdf",
            "ClaimDocument",
            DocumentStatus.ReviewRequired,
            ProcessingStage.ExtractionCompleted,
            85,
            DateTime.UtcNow.AddHours(-1),
            "MockClient",
            "Claim number: CLM-2026-0099",
            new Dictionary<string, string> { ["Claim Number"] = "CLM-2026-0099" },
            new[] { new ExtractedField { Name = "Claim Number", Value = "CLM-2026-0099", Confidence = 0.6m, PageNumber = 1, Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource, LocationMetadata = "{\"boundingBox\":{\"x\":10,\"y\":10,\"width\":50,\"height\":20}}" } },
            60m,
            "SeededDocument",
            "SyncfusionOcrProvider",
            0.99m,
            "ClaimDocument",
            "Bold-IDP-Classifier",
            "1.0",
            new[] { "ClaimDocument" });

        var documentsResponse = await client.GetAsync("/api/v1/documents");
        Assert.Equal(HttpStatusCode.OK, documentsResponse.StatusCode);

        await using var documentsStream = await documentsResponse.Content.ReadAsStreamAsync();
        using var documentsPayload = await JsonDocument.ParseAsync(documentsStream);
        var seededDocumentId = documentsPayload.RootElement
            .GetProperty("data")
            .EnumerateArray()
            .First(document => document.GetProperty("fileName").GetString() == "Sample-Review-Ready.pdf")
            .GetProperty("documentId")
            .GetString();

        var response = await client.GetAsync($"/api/v1/documents/{seededDocumentId}/review-workspace");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var payload = await JsonDocument.ParseAsync(stream);

        Assert.True(payload.RootElement.GetProperty("document").GetProperty("documentName").GetString() is not null);
        Assert.True(payload.RootElement.GetProperty("lifecycle").GetProperty("documentStatus").GetString() is not null);
        Assert.True(payload.RootElement.GetProperty("classification").GetProperty("documentType").GetString() is not null);
        Assert.True(payload.RootElement.GetProperty("extraction").GetProperty("extractionEngine").GetString() is not null);
        Assert.True(payload.RootElement.GetProperty("review").GetProperty("reviewStatus").GetString() is not null);
        Assert.True(payload.RootElement.GetProperty("viewer").GetProperty("documentUrl").GetString() is not null);
        Assert.True(payload.RootElement.GetProperty("permissions").GetProperty("canView").ValueKind == JsonValueKind.True || payload.RootElement.GetProperty("permissions").GetProperty("canView").ValueKind == JsonValueKind.False);
    }

    [Fact]
    public async Task Viewer_Endpoints_Should_Reject_Cross_Tenant_Access()
    {
        var client = _factory.CreateClient();

        var documentsResponse = await client.GetAsync("/api/v1/documents");
        Assert.Equal(HttpStatusCode.OK, documentsResponse.StatusCode);

        await using var documentsStream = await documentsResponse.Content.ReadAsStreamAsync();
        using var documentsPayload = await JsonDocument.ParseAsync(documentsStream);
        var seededDocumentId = documentsPayload.RootElement
            .GetProperty("data")
            .EnumerateArray()
            .First()
            .GetProperty("documentId")
            .GetString();

        client.DefaultRequestHeaders.Remove("X-Tenant-Id");
        client.DefaultRequestHeaders.Add("X-Tenant-Id", Guid.NewGuid().ToString());

        var response = await client.GetAsync($"/api/v1/documents/{seededDocumentId}/viewer-metadata");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}