using BoldIdp.Api.Controllers;
using BoldIdp.Application.DTOs;
using BoldIdp.Application.StatusTracking;
using BoldIdp.UnitTests.TestSupport;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class DocumentStatusControllerTests
{
    [Fact]
    public async Task GetStatus_Should_Return_Status_For_Existing_Document()
    {
        var documentId = Guid.NewGuid();
        var mediator = new FakeMediator(request => request is GetDocumentStatusTrackingQuery ? new DocumentStatusDto
        {
            DocumentId = documentId,
            Status = "Processing",
            CurrentStage = "ExtractionProcessing",
            Progress = 75,
            LastUpdated = DateTimeOffset.Parse("2026-10-19T10:30:00Z")
        } : null);
        var controller = new DocumentStatusController(mediator, NullLogger<DocumentStatusController>.Instance);

        var result = await controller.GetStatus(documentId, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var payload = Assert.IsType<DocumentStatusDto>(ok.Value);
        Assert.Equal(documentId, payload.DocumentId);
        Assert.Equal("Processing", payload.Status);
        Assert.Equal("ExtractionProcessing", payload.CurrentStage);
        Assert.Equal(75, payload.Progress);
    }

    [Fact]
    public async Task GetStatus_Should_Return_NotFound_For_Missing_Document()
    {
        var controller = new DocumentStatusController(new FakeMediator(_ => null), NullLogger<DocumentStatusController>.Instance);

        var result = await controller.GetStatus(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result.Result);
    }
}
