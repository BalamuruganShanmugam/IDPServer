using System.Collections.Generic;
using BoldIdp.Application;
using BoldIdp.Application.Documents;
using BoldIdp.Domain;
using BoldIdp.Infrastructure;
using Bold.IDP.Infrastructure.Options;
using Bold.IDP.Application.Abstractions.Queue;
using Bold.IDP.Application.Abstractions.Storage;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using ApplicationDocumentRepository = BoldIdp.Application.Abstractions.Repositories.IDocumentRepository;
using ApplicationProcessingJobRepository = BoldIdp.Application.Abstractions.Repositories.IProcessingJobRepository;
using LegacyDocumentRepository = BoldIdp.Domain.IDocumentRepository;
using LegacyExtractionRepository = BoldIdp.Domain.IDocumentExtractionRepository;
using ApplicationDocumentStorageService = Bold.IDP.Application.Abstractions.Storage.IDocumentStorageService;
using DocumentStatus = BoldIdp.Domain.DocumentStatus;
using ProcessingStage = BoldIdp.Domain.ProcessingStage;
using UploadDocumentRequest = BoldIdp.Contracts.Documents.UploadDocumentRequest;

namespace BoldIdp.IntegrationTests;

public sealed class ProcessingPipelineIntegrationTests : IDisposable
{
    private readonly string _storageRoot;
    private readonly ServiceProvider _serviceProvider;

    public ProcessingPipelineIntegrationTests()
    {
        _storageRoot = Path.Combine(Path.GetTempPath(), $"boldidp-step12-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_storageRoot);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:RootPath"] = _storageRoot
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Audit:Integrity:ActiveKeyId"] = "test", ["Audit:Integrity:Keys:test"] = Convert.ToBase64String(new byte[32]) }).Build());
        services.AddApplication();
        services.AddInfrastructure(configuration);

        _serviceProvider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }

    [Fact]
    public void Services_Should_Be_Registered_For_Async_Processing_Pipeline()
    {
        var documentRepository1 = _serviceProvider.GetRequiredService<ApplicationDocumentRepository>();
        var documentRepository2 = _serviceProvider.GetRequiredService<ApplicationDocumentRepository>();
        var processingJobRepository1 = _serviceProvider.GetRequiredService<ApplicationProcessingJobRepository>();
        var processingJobRepository2 = _serviceProvider.GetRequiredService<ApplicationProcessingJobRepository>();
        var queue1 = _serviceProvider.GetRequiredService<IBackgroundJobQueue>();
        var queue2 = _serviceProvider.GetRequiredService<IBackgroundJobQueue>();
        var storageService1 = _serviceProvider.GetRequiredService<ApplicationDocumentStorageService>();
        var storageService2 = _serviceProvider.GetRequiredService<ApplicationDocumentStorageService>();
        var hostedServices = _serviceProvider.GetServices<IHostedService>().ToArray();
        var processor = hostedServices.SingleOrDefault(service => service.GetType().Name == "BackgroundDocumentProcessor");
        var options = _serviceProvider.GetRequiredService<IOptions<StorageOptions>>();
        var reviewWorkspace = _serviceProvider.GetRequiredService<IReviewWorkspaceService>();

        Assert.Same(documentRepository1, documentRepository2);
        Assert.Same(processingJobRepository1, processingJobRepository2);
        Assert.Same(queue1, queue2);
        Assert.Same(storageService1, storageService2);
        Assert.NotNull(processor);
        Assert.NotNull(reviewWorkspace);
        Assert.False(string.IsNullOrWhiteSpace(options.Value.RootPath));
    }

    [Fact]
    public async Task Upload_Process_And_Review_Workflow_Should_Reach_ReviewRequired()
    {
        using var scope = _serviceProvider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var documentRepository = scope.ServiceProvider.GetRequiredService<ApplicationDocumentRepository>();
        var processingJobRepository = scope.ServiceProvider.GetRequiredService<ApplicationProcessingJobRepository>();
        var queue = scope.ServiceProvider.GetRequiredService<IBackgroundJobQueue>();
        var legacyRepository = scope.ServiceProvider.GetRequiredService<LegacyDocumentRepository>();
        var extractionRepository = scope.ServiceProvider.GetRequiredService<LegacyExtractionRepository>();
        var storageService = scope.ServiceProvider.GetRequiredService<ApplicationDocumentStorageService>();
        var reviewWorkspace = scope.ServiceProvider.GetRequiredService<IReviewWorkspaceService>();
        var processor = scope.ServiceProvider.GetServices<IHostedService>()
            .Single(service => service.GetType().Name == "BackgroundDocumentProcessor");

        var tenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var userId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var uploadRequest = new UploadDocumentRequest
        {
            TenantId = tenantId,
            UserId = userId,
            FileName = "InsuranceClaim.pdf",
            ContentType = "application/pdf",
            ContentBytes = SamplePdf.WithText("Insurance Claim Number: CLM-1001\nClaimant: Contoso\nAmount: 1250.00"),
            SourceSystem = "Portal",
            SourceDocumentType = "InsuranceClaim"
        };

        var uploadResponse = await mediator.Send(new UploadDocumentCommand(uploadRequest), CancellationToken.None);

        Assert.NotEqual(Guid.Empty, uploadResponse.DocumentId);
        Assert.Equal("Queued", uploadResponse.DocumentStatus);
        Assert.Equal("Queued", uploadResponse.CurrentStage);
        Assert.Equal(0, uploadResponse.Progress);

        var document = await documentRepository.GetAsync(uploadResponse.DocumentId, CancellationToken.None);
        var processingJob = (await processingJobRepository.GetAllAsync(CancellationToken.None))
            .Single(job => job.DocumentId == uploadResponse.DocumentId);
        var queueJobId = await queue.DequeueAsync(CancellationToken.None);

        Assert.NotNull(document);
        Assert.Equal("Processing", document!.Status);
        Assert.Equal("Queued", document.CurrentStage);
        Assert.True(await storageService.ExistsAsync(document.StoragePath, CancellationToken.None));
        Assert.Equal(processingJob.JobId, queueJobId);

        var processMethod = processor.GetType().GetMethod("ProcessJobAsync", new[] { typeof(Guid), typeof(CancellationToken) });
        Assert.NotNull(processMethod);

        var processingTask = (Task?)processMethod!.Invoke(processor, new object[] { queueJobId, CancellationToken.None });
        Assert.NotNull(processingTask);
        await processingTask!;

        var processedDocument = await documentRepository.GetAsync(uploadResponse.DocumentId, CancellationToken.None);
        var processedJob = await processingJobRepository.GetAsync(processingJob.JobId, CancellationToken.None);
        var legacyDocument = await legacyRepository.GetByIdAsync(uploadResponse.DocumentId, CancellationToken.None);
        var extraction = await extractionRepository.GetByDocumentIdAsync(uploadResponse.DocumentId, CancellationToken.None);

        Assert.NotNull(processedDocument);
        Assert.Equal("ReviewRequired", processedDocument!.Status);
        Assert.Equal("ExtractionCompleted", processedDocument.CurrentStage);
        Assert.Equal(100, processedDocument.Progress);

        Assert.NotNull(processedJob);
        Assert.Equal("Completed", processedJob!.Status);
        Assert.Equal("Completed", processedJob.CurrentStage);
        Assert.Equal(100, processedJob.Progress);

        Assert.NotNull(legacyDocument);
        Assert.Equal(DocumentStatus.ReviewRequired, legacyDocument!.Status);
        Assert.Equal(ProcessingStage.ExtractionCompleted, legacyDocument.CurrentStage);
        Assert.Equal(100, legacyDocument.Progress);
        var stageEvents = new[] { HistoryEventTypes.OcrStarted, HistoryEventTypes.ClassificationStarted,
            HistoryEventTypes.ExtractionStarted, "ValidationStarted", HistoryEventTypes.ReviewRequired };
        Assert.Equal(stageEvents, legacyDocument.AuditTrail.Select(entry => entry.Action).Where(stageEvents.Contains));

        Assert.NotNull(extraction);
        Assert.True(extraction!.Fields.Count > 0);

        var workspaceResult = await reviewWorkspace.BuildAsync(
            new GetDocumentReviewWorkspaceQuery(
                uploadResponse.DocumentId,
                ViewerId: "reviewer",
                TenantId: tenantId,
                CanView: true,
                CanDownload: true,
                CanReview: true),
            CancellationToken.None);

        Assert.True(workspaceResult.Found);
        Assert.False(workspaceResult.Forbidden);
        Assert.False(workspaceResult.Conflict);
        Assert.NotNull(workspaceResult.Data);
        Assert.Equal("ReviewRequired", workspaceResult.Data!.Lifecycle.DocumentStatus);
        Assert.Equal("ExtractionCompleted", workspaceResult.Data.Lifecycle.CurrentStage);
        Assert.Equal(100, workspaceResult.Data.Lifecycle.Progress);
    }

    [Fact]
    public async Task Upload_Of_A_Blank_Pdf_Page_Fails_With_NoExtractableContent_And_Never_Reaches_Review()
    {
        using var scope = _serviceProvider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var documentRepository = scope.ServiceProvider.GetRequiredService<ApplicationDocumentRepository>();
        var queue = scope.ServiceProvider.GetRequiredService<IBackgroundJobQueue>();
        var legacyRepository = scope.ServiceProvider.GetRequiredService<LegacyDocumentRepository>();
        var processor = scope.ServiceProvider.GetServices<IHostedService>()
            .Single(service => service.GetType().Name == "BackgroundDocumentProcessor");

        var blankPdf = System.Text.Encoding.ASCII.GetBytes(
            "%PDF-1.4\n" +
            "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
            "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
            "3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >> endobj\n" +
            "trailer << /Root 1 0 R >>\n" +
            "%%EOF\n");
        var request = new UploadDocumentRequest
        {
            TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            UserId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            FileName = "Blank-Page.pdf",
            ContentType = "application/pdf",
            ContentBytes = blankPdf,
            SourceSystem = "Portal",
            SourceDocumentType = "InsuranceClaim"
        };

        var upload = await mediator.Send(new UploadDocumentCommand(request), CancellationToken.None);
        var jobId = await queue.DequeueAsync(CancellationToken.None);
        var processMethod = processor.GetType().GetMethod("ProcessJobAsync", new[] { typeof(Guid), typeof(CancellationToken) });
        await (Task)processMethod!.Invoke(processor, new object[] { jobId, CancellationToken.None })!;

        var processed = await documentRepository.GetAsync(upload.DocumentId, CancellationToken.None);
        var legacy = await legacyRepository.GetByIdAsync(upload.DocumentId, CancellationToken.None);

        Assert.Equal("Failed", processed!.Status);
        Assert.NotEqual("ReviewRequired", processed.Status);
        Assert.Equal(DocumentStatus.Failed, legacy!.Status);
        Assert.Equal(DocumentFailureReasons.NoExtractableContent, legacy.AuditTrail
            .Single(a => a.Action == HistoryEventTypes.ProcessingFailed).Metadata[DocumentFailureReasons.MetadataKey]);
    }

    [Fact]
    public async Task Upload_Registers_Document_With_Creator_And_CreatedAt_Before_It_Is_Queued_And_Keeps_Them_After_Processing()
    {
        using var scope = _serviceProvider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var queue = scope.ServiceProvider.GetRequiredService<IBackgroundJobQueue>();
        var legacyRepository = scope.ServiceProvider.GetRequiredService<LegacyDocumentRepository>();
        var processor = scope.ServiceProvider.GetServices<IHostedService>()
            .Single(service => service.GetType().Name == "BackgroundDocumentProcessor");
        var userId = Guid.NewGuid();
        var before = DateTime.UtcNow.AddSeconds(-5);

        var request = CreateUploadRequest("Creator-Check.pdf", "InsuranceClaim") with { UserId = userId };
        var upload = await mediator.Send(new UploadDocumentCommand(request), CancellationToken.None);

        // The record exists with its creator and creation time as soon as the job can be dequeued.
        var jobId = await queue.DequeueAsync(CancellationToken.None);
        var registered = await legacyRepository.GetByIdAsync(upload.DocumentId, CancellationToken.None);
        Assert.NotNull(registered);
        Assert.Equal(userId.ToString(), registered!.CreatedBy);
        Assert.True(registered.CreatedAt > before);

        var process = processor.GetType().GetMethod("ProcessJobAsync", new[] { typeof(Guid), typeof(CancellationToken) })!;
        await (Task)process.Invoke(processor, new object[] { jobId, CancellationToken.None })!;

        var processed = await legacyRepository.GetByIdAsync(upload.DocumentId, CancellationToken.None);
        Assert.Equal(userId.ToString(), processed!.CreatedBy);
        Assert.Equal(registered.CreatedAt, processed.CreatedAt);
    }

    [Fact]
    public async Task Queue_Should_Preserve_Fifo_Order_For_Sequential_Uploads()
    {
        using var scope = _serviceProvider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var queue = scope.ServiceProvider.GetRequiredService<IBackgroundJobQueue>();

        var first = await mediator.Send(new UploadDocumentCommand(CreateUploadRequest("Claim-1.pdf", "InsuranceClaim")), CancellationToken.None);
        var second = await mediator.Send(new UploadDocumentCommand(CreateUploadRequest("Claim-2.pdf", "InsuranceClaim")), CancellationToken.None);

        var firstJob = (await scope.ServiceProvider.GetRequiredService<ApplicationProcessingJobRepository>().GetAllAsync(CancellationToken.None))
            .Single(job => job.DocumentId == first.DocumentId);
        var secondJob = (await scope.ServiceProvider.GetRequiredService<ApplicationProcessingJobRepository>().GetAllAsync(CancellationToken.None))
            .Single(job => job.DocumentId == second.DocumentId);

        var dequeuedFirst = await queue.DequeueAsync(CancellationToken.None);
        var dequeuedSecond = await queue.DequeueAsync(CancellationToken.None);

        Assert.Equal(firstJob.JobId, dequeuedFirst);
        Assert.Equal(secondJob.JobId, dequeuedSecond);
    }

    private static UploadDocumentRequest CreateUploadRequest(string fileName, string sourceDocumentType)
    {
        return new UploadDocumentRequest
        {
            TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            UserId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            FileName = fileName,
            ContentType = "application/pdf",
            ContentBytes = System.Text.Encoding.UTF8.GetBytes($"{fileName} content for pipeline validation"),
            SourceSystem = "Portal",
            SourceDocumentType = sourceDocumentType
        };
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();

        if (Directory.Exists(_storageRoot))
        {
            Directory.Delete(_storageRoot, recursive: true);
        }
    }
}