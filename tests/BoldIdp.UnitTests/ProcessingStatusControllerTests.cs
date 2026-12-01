using BoldIdp.Api.Controllers;
using BoldIdp.Application.DTOs;
using BoldIdp.Application.StatusTracking;
using BoldIdp.UnitTests.TestSupport;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ProcessingStatusControllerTests
{
    [Fact]
    public async Task GetProgress_Should_Return_Progress_For_Existing_Job()
    {
        var jobId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var mediator = new FakeMediator(request => request is GetProcessingJobProgressQuery ? new ProcessingJobProgressDto
        {
            JobId = jobId,
            DocumentId = documentId,
            Status = "Processing",
            CurrentStage = "ClassificationProcessing",
            Progress = 50,
            CreatedAtUtc = DateTimeOffset.Parse("2026-10-19T09:00:00Z"),
            LastUpdatedUtc = DateTimeOffset.Parse("2026-10-19T09:05:00Z")
        } : null);
        var controller = new ProcessingStatusController(mediator, NullLogger<ProcessingStatusController>.Instance);

        var result = await controller.GetProgress(jobId, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var payload = Assert.IsType<ProcessingJobProgressDto>(ok.Value);
        Assert.Equal(jobId, payload.JobId);
        Assert.Equal(documentId, payload.DocumentId);
        Assert.Equal("Processing", payload.Status);
        Assert.Equal("ClassificationProcessing", payload.CurrentStage);
        Assert.Equal(50, payload.Progress);
    }

    [Fact]
    public async Task GetProgress_Should_Return_NotFound_For_Missing_Job()
    {
        var controller = new ProcessingStatusController(new FakeMediator(_ => null), NullLogger<ProcessingStatusController>.Instance);

        var result = await controller.GetProgress(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result.Result);
    }
}
