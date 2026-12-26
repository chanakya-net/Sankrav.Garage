using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Authorization;
using Sankrav.Garage.Application.Features.Documents.Contracts;
using Sankrav.Garage.Application.Features.Documents.Handlers;
using Sankrav.Garage.Domain.Enums;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

[ApiController]
public sealed class DocumentsController(IMessageBus bus) : ControllerBase
{
    [HttpPost("api/jobs/{jobId:guid}/documents/preview")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> PreviewDocument(
        Guid jobId,
        [FromBody] PreviewDocumentRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<DocumentPreviewDto>>(
            new PreviewDocumentQuery(
                jobId,
                request.Kind,
                request.ExpectedRevision,
                request.Language,
                request.PhotoIds ?? []),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPost("api/jobs/{jobId:guid}/documents")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> CreateDocument(
        Guid jobId,
        [FromBody] CreateDocumentRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<CreateDocumentResult>>(
            new CreateDocumentVersionCommand(
                jobId,
                request.Kind,
                request.ExpectedRevision,
                request.RequestKey,
                request.Language,
                request.PhotoIds ?? []),
            cancellationToken);
        if (result.IsError)
        {
            return ErrorOrActionResultExtensions.ToProblemResult(result.Errors, this);
        }

        var status = result.Value.Replayed ? StatusCodes.Status200OK : StatusCodes.Status201Created;
        return StatusCode(status, result.Value.Document);
    }

    [HttpGet("api/jobs/{jobId:guid}/documents")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> ListJobDocuments(Guid jobId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<JobDocumentsDto>>(
            new ListJobDocumentsQuery(jobId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpGet("api/documents/{documentId:guid}/pdf")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> DownloadDocumentPdf(Guid documentId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<DocumentPdfResult>>(
            new GetDocumentPdfQuery(documentId),
            cancellationToken);
        if (result.IsError)
        {
            return ErrorOrActionResultExtensions.ToProblemResult(result.Errors, this);
        }

        return File(result.Value.Bytes, "application/pdf", result.Value.FileName);
    }

    [HttpPost("api/documents/{documentId:guid}/links")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> CreateLink(
        Guid documentId,
        [FromBody] CreateDocumentLinkRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<CreatedDocumentLinkDto>>(
            new CreateDocumentLinkCommand(
                documentId,
                request.RecipientEmail,
                request.ExpiresInDays,
                request.DeleteAfterDeliveryDays,
                request.SaveEmailToCustomer),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status201Created);
    }

    [HttpPost("api/document-links/{linkId:guid}/shared")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> RecordLinkShared(
        Guid linkId,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
        RecordLinkSharedRequest? request,
        CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<Success>>(
            new RecordDocumentLinkSharedCommand(linkId, request?.Channel ?? "share"),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status204NoContent);
    }

    [HttpPost("api/document-links/{linkId:guid}/resend-code")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> ResendAccessCode(Guid linkId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<ResendAccessCodeResultDto>>(
            new ResendDocumentAccessCodeCommand(linkId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpDelete("api/document-links/{linkId:guid}")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> RevokeLink(Guid linkId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<Success>>(
            new RevokeDocumentLinkCommand(linkId),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status204NoContent);
    }

    [HttpGet("api/workshop/document-settings")]
    [RequireGaragePermission(GarageAction.WorkshopManage)]
    public async Task<IActionResult> GetDocumentSettings(CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<WorkshopDocumentSettingsDto>>(
            new GetWorkshopDocumentSettingsQuery(),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    [HttpPut("api/workshop/document-settings")]
    [RequireGaragePermission(GarageAction.WorkshopManage)]
    public async Task<IActionResult> UpdateDocumentSettings(
        [FromBody] UpdateDocumentSettingsRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await bus.InvokeAsync<ErrorOr<WorkshopDocumentSettingsDto>>(
            new UpdateWorkshopDocumentSettingsCommand(
                request.LinkDefaultDays,
                request.DeleteAfterDeliveryDefault,
                request.DeleteAfterDeliveryDays),
            cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }
}

public sealed record PreviewDocumentRequest(
    DocumentKind Kind,
    int? ExpectedRevision = null,
    string? Language = null,
    IReadOnlyList<Guid>? PhotoIds = null);

public sealed record CreateDocumentRequest(
    DocumentKind Kind,
    int ExpectedRevision,
    Guid RequestKey,
    string? Language = null,
    IReadOnlyList<Guid>? PhotoIds = null);

/// <summary>The email may be empty when the customer gets the access code by WhatsApp.</summary>
public sealed record CreateDocumentLinkRequest(
    string? RecipientEmail,
    int ExpiresInDays,
    int? DeleteAfterDeliveryDays = null,
    bool SaveEmailToCustomer = true);

public sealed record RecordLinkSharedRequest(string? Channel = null);

public sealed record UpdateDocumentSettingsRequest(
    int LinkDefaultDays,
    bool DeleteAfterDeliveryDefault,
    int DeleteAfterDeliveryDays);
