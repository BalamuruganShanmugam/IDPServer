using Asp.Versioning;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// Provides deterministic mock payloads used by the contract-style sample controllers.
/// </summary>
internal static class MockContractPayloads
{
    private const string DemoTenantId = "demo";
    private const string DemoTenantName = "Mock tenant";
    private const string DemoTenantCode = "MOCK";
    private const string DemoUserId = "1";
    private const string DemoUserName = "John";
    private const string DemoUserEmail = "john@bold-idp.local";
    private const string DemoDocumentId = "3f6d2d36-7e0a-4e68-a7c9-2d3e5f8b5a10";
    private const string DemoReceiptId = "REC002";
    private const string DemoFileName = "invoice-1001.pdf";
    private const string DemoFileSignature = "demo|invoice-1001.pdf|45821|application/pdf|1728892800000";
    private const string DemoReceiptFileName = "receipt-225.pdf";
    private const string DemoReceiptFileSignature = "demo|receipt-225.pdf|22111|application/pdf|1728892900000";

    public static object LoginResponse() => new
    {
        user = new
        {
            userId = DemoUserId,
            userName = DemoUserName,
            email = DemoUserEmail,
            role = "TenantAdmin",
            tenantId = DemoTenantId,
            tenantName = DemoTenantName
        },
        tenant = new
        {
            tenantId = DemoTenantId,
            tenantName = DemoTenantName
        }
    };

    public static object LogoutResponse() => new
    {
        success = true,
        message = "Signed out successfully."
    };

    public static object ForgotPasswordResponse() => new
    {
        message = "If the account exists, reset instructions were sent.",
        deliveryChannel = "email"
    };

    public static object ResetPasswordResponse() => new
    {
        message = "Password reset successfully."
    };

    public static object CurrentTenantResponse() => new
    {
        tenantId = DemoTenantId,
        tenantName = DemoTenantName,
        tenantCode = DemoTenantCode,
        status = "Active",
        region = "local",
        modules = new[] { "documents", "upload", "processing", "review" }
    };

    public static object TenantDetailResponse(string tenantId) => new
    {
        tenantId = string.IsNullOrWhiteSpace(tenantId) ? DemoTenantId : tenantId,
        tenantName = DemoTenantName,
        tenantCode = DemoTenantCode,
        status = "Active",
        region = "local",
        createdAt = "2026-10-14T08:00:00Z"
    };

    public static object TenantDashboardResponse() => new
    {
        tenantId = DemoTenantId,
        documentCount = 1248,
        activeUsers = 12,
        pendingReviews = 7,
        lastUpdated = "2026-10-14T08:15:00Z"
    };

    public static object DocumentRepositoryResponse() => new
    {
        success = true,
        data = new[]
        {
            new
            {
                documentId = "DOC001",
                originalFileName = "Invoice.pdf",
                displayFileName = "Invoice (2).pdf",
                version = 2,
                documentStatus = "Processing",
                currentStage = "Registered",
                progress = 5,
                createdBy = "Demo User",
                createdAtUtc = "2026-10-15T08:00:00Z"
            }
        }
    };

    public static object DocumentDetailResponse(string documentId) => new
    {
        documentId = string.IsNullOrWhiteSpace(documentId) ? "DOC001" : documentId,
        originalFileName = "Invoice.pdf",
        displayFileName = "Invoice (2).pdf",
        version = 2,
        documentStatus = "Processing",
        currentStage = "Registered",
        progress = 5,
        createdBy = "Demo User",
        createdAtUtc = "2026-10-15T08:00:00Z"
    };

    public static object DocumentStatusResponse(string documentId) => new
    {
        documentId = string.IsNullOrWhiteSpace(documentId) ? "DOC001" : documentId,
        documentName = "Invoice.pdf",
        documentStatus = "Processing",
        currentStage = "ClassificationProcessing",
        progress = 60,
        confidence = 96,
        startedAt = "2026-10-15T08:00:00Z",
        lastUpdated = "2026-10-15T08:03:00Z",
        messages = Array.Empty<string>()
    };

    public static object DocumentsList() => new
    {
        items = new[]
        {
            CreateRepositoryDocument(
                DemoDocumentId,
                DemoFileName,
                DemoFileSignature,
                "Completed",
                "Completed",
                100,
                96,
                "web",
                "2026-10-14T08:10:00Z",
                DemoUserName,
                DemoTenantId),
            CreateRepositoryDocument(
                DemoReceiptId,
                DemoReceiptFileName,
                DemoReceiptFileSignature,
                "Processing",
                "Queued",
                10,
                87,
                "drag-and-drop",
                "2026-10-14T08:11:00Z",
                DemoUserName,
                DemoTenantId)
        }
    };

    public static object DocumentDetail(string documentId) => CreateRepositoryDocument(
        string.IsNullOrWhiteSpace(documentId) ? DemoDocumentId : documentId,
        DemoFileName,
        DemoFileSignature,
        "Completed",
        "Completed",
        100,
        96,
        "web",
        "2026-10-14T08:10:00Z",
        DemoUserName,
        DemoTenantId);

    public static object ProcessingOcrResponse() => new
    {
        documentId = DemoDocumentId,
        status = "Completed",
        confidence = 95,
        rawText = "Northwind Traders\nInvoice INV-1001\nTotal USD 4500.00"
    };

    public static object ProcessingExtractionResponse() => new
    {
        documentId = DemoDocumentId,
        vendorName = "Northwind",
        invoiceNumber = "INV-1001",
        invoiceDate = "2026-10-11",
        currency = "USD",
        tax = 450,
        totalAmount = 4500,
        confidence = 96
    };

    public static object ProcessingStagesResponse() => new
    {
        items = new[]
        {
            "Uploaded",
            "Queued",
            "OCR Processing",
            "Extraction Processing",
            "Completed"
        }
    };

    public static object ReviewQueueResponse() => new
    {
        items = new[]
        {
            new
            {
                documentId = DemoDocumentId,
                fileName = DemoFileName,
                status = "Queued",
                confidence = 87,
                reviewState = "Pending"
            }
        }
    };

    public static object ReviewWorkbenchResponse() => new
    {
        documentId = DemoDocumentId,
        reviewState = "Pending",
        assignee = DemoUserName,
        comments = Array.Empty<string>()
    };

    public static object ReviewApprovalResponse() => new
    {
        success = true,
        documentId = DemoDocumentId,
        reviewState = "Approved",
        message = "Review completed successfully."
    };

    public static object AdminSummaryResponse() => new
    {
        activeTenants = 42,
        activeUsers = 128,
        systemStatus = "Healthy",
        lastChecked = "2026-10-14T08:30:00Z"
    };

    public static object AdminHealthResponse() => new
    {
        status = "Healthy",
        services = new[]
        {
            new { name = "auth", status = "Healthy" },
            new { name = "documents", status = "Healthy" },
            new { name = "processing", status = "Healthy" }
        }
    };

    private static object CreateRepositoryDocument(string documentId, string fileName, string fileSignature, string documentStatus, string currentStage, int progress, int confidence, string source, string receivedAt, string uploadedBy, string tenantId) => new
    {
        documentId,
        fileName,
        fileSignature,
        documentStatus,
        currentStage,
        progress,
        confidence,
        source,
        receivedAt,
        uploadedBy,
        tenantId
    };
}

/// <summary>
/// Exposes mock tenant endpoints for contract and documentation scenarios.
/// </summary>
[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/tenants")]
public sealed class TenantsController : ControllerBase
{
    /// <summary>
    /// Returns the current tenant.
    /// </summary>
    /// <returns>The current tenant response.</returns>
    [HttpGet("current")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Current() => Ok(MockContractPayloads.CurrentTenantResponse());

    /// <summary>
    /// Returns a tenant detail payload.
    /// </summary>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <returns>The tenant detail response.</returns>
    [HttpGet("{tenantId}")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Detail([FromRoute] string tenantId) => Ok(MockContractPayloads.TenantDetailResponse(tenantId));

    /// <summary>
    /// Returns a tenant dashboard payload.
    /// </summary>
    /// <returns>The tenant dashboard response.</returns>
    [HttpGet("dashboard")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Dashboard() => Ok(MockContractPayloads.TenantDashboardResponse());
}

/// <summary>
/// Exposes mock processing endpoints for contract and documentation scenarios.
/// </summary>
[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/processing")]
public sealed class ProcessingController : ControllerBase
{
    /// <summary>
    /// Returns a mock OCR payload.
    /// </summary>
    /// <returns>The OCR response.</returns>
    [HttpGet("ocr")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Ocr() => Ok(MockContractPayloads.ProcessingOcrResponse());

    /// <summary>
    /// Returns a mock extraction payload.
    /// </summary>
    /// <returns>The extraction response.</returns>
    [HttpGet("extraction")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Extraction() => Ok(MockContractPayloads.ProcessingExtractionResponse());

    /// <summary>
    /// Returns a mock processing stages payload.
    /// </summary>
    /// <returns>The processing stages response.</returns>
    [HttpGet("stages")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Stages() => Ok(MockContractPayloads.ProcessingStagesResponse());
}

/// <summary>
/// Exposes mock review endpoints for contract and documentation scenarios.
/// </summary>
[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/review")]
public sealed class ReviewController : ControllerBase
{
    /// <summary>
    /// Returns the mock review queue.
    /// </summary>
    /// <returns>The review queue response.</returns>
    [HttpGet("queue")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Queue() => Ok(MockContractPayloads.ReviewQueueResponse());

    /// <summary>
    /// Returns the mock review workbench.
    /// </summary>
    /// <returns>The review workbench response.</returns>
    [HttpGet("workbench")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Workbench() => Ok(MockContractPayloads.ReviewWorkbenchResponse());

    /// <summary>
    /// Submits a mock review approval.
    /// </summary>
    /// <returns>The approval response.</returns>
    [HttpPost("approvals")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Approvals() => Ok(MockContractPayloads.ReviewApprovalResponse());
}

/// <summary>
/// Exposes mock admin endpoints for contract and documentation scenarios.
/// </summary>
[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin")]
public sealed class AdminController : ControllerBase
{
    /// <summary>
    /// Returns a mock admin summary payload.
    /// </summary>
    /// <returns>The admin summary response.</returns>
    [HttpGet("summary")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Summary() => Ok(MockContractPayloads.AdminSummaryResponse());

    /// <summary>
    /// Returns a mock admin health payload.
    /// </summary>
    /// <returns>The admin health response.</returns>
    [HttpGet("health")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Health() => Ok(MockContractPayloads.AdminHealthResponse());
}
