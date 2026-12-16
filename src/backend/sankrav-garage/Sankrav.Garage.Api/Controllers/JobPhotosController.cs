using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Sankrav.Garage.Api.Errors;
using Sankrav.Garage.Api.Security;
using Sankrav.Garage.Application.Authorization;
using Sankrav.Garage.Application.Features.Photos.Contracts;
using Sankrav.Garage.Application.Features.Photos.Handlers;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Wolverine;

namespace Sankrav.Garage.Api.Controllers;

/// <summary>
/// Job photos. Photos never change the job revision, like notes. Files go to private storage and are read
/// through short-lived links; the API never streams a photo back.
/// </summary>
[ApiController]
[Route("api/jobs/{jobId:guid}/photos")]
public sealed class JobPhotosController(IMessageBus bus) : ControllerBase
{
    /// <summary>Photo, preview and form fields; anything larger is cut off before it is read.</summary>
    public const long MaxRequestBytes = JobPhoto.MaxBytes + JobPhoto.MaxPreviewBytes + (64 * 1024);

    [HttpGet]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    public async Task<IActionResult> ListPhotos(Guid jobId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<IReadOnlyList<JobPhotoDto>>>(new ListJobPhotosQuery(jobId), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status200OK);
    }

    /// <summary>
    /// Uploads a photo made on the phone. The first save answers 201; a retry with the same content answers
    /// 200 with the same photo; the same ID with different content answers 409.
    /// </summary>
    [HttpPut("{photoId:guid}")]
    [RequireGaragePermission(GarageAction.JobWorkExecute)]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    public async Task<IActionResult> UploadPhoto(
        Guid jobId,
        Guid photoId,
        [FromForm] UploadJobPhotoForm form,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (form.Photo is null || form.Preview is null)
        {
            return ErrorOrActionResultExtensions.ToProblemResult([Domain.Errors.GarageErrors.Photo.BodyIncomplete], this);
        }

        if (form.Photo.Length > JobPhoto.MaxBytes)
        {
            return ErrorOrActionResultExtensions.ToProblemResult([Domain.Errors.GarageErrors.Photo.TooLarge], this);
        }

        var files = new UploadedPhotoFiles(
            await ReadAsync(form.Photo, cancellationToken),
            form.Sha256 ?? string.Empty,
            await ReadAsync(form.Preview, cancellationToken));
        var evidence = new PhotoEvidenceDto(
            form.TakenAt,
            form.TakenAtSource,
            form.Latitude,
            form.Longitude,
            form.LocationAccuracyM,
            form.LocationSource);

        var result = await bus.InvokeAsync<ErrorOr<PhotoUploadResult>>(
            new UploadJobPhotoCommand(jobId, photoId, form.Kind, files, evidence),
            cancellationToken);
        if (result.IsError)
        {
            return ErrorOrActionResultExtensions.ToProblemResult(result.Errors, this);
        }

        return StatusCode(result.Value.Replayed ? StatusCodes.Status200OK : StatusCodes.Status201Created, result.Value.Photo);
    }

    /// <summary>Hides the photo and records who did it in the job history. Advisers and up.</summary>
    [HttpDelete("{photoId:guid}")]
    [RequireGaragePermission(GarageAction.JobCreateShareDeliver)]
    public async Task<IActionResult> RemovePhoto(Guid jobId, Guid photoId, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<ErrorOr<Success>>(new RemoveJobPhotoCommand(jobId, photoId), cancellationToken);
        return result.ToActionResult(this, StatusCodes.Status204NoContent);
    }

    private static async Task<ReadOnlyMemory<byte>> ReadAsync(IFormFile file, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream(checked((int)file.Length));
        await file.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }
}

public sealed class UploadJobPhotoForm
{
    public IFormFile? Photo { get; init; }
    public IFormFile? Preview { get; init; }

    /// <summary>Lowercase hex SHA-256 of the photo bytes, made on the phone.</summary>
    public string? Sha256 { get; init; }

    public PhotoKind Kind { get; init; }
    public DateTimeOffset TakenAt { get; init; }
    public PhotoTimeSource TakenAtSource { get; init; }
    public decimal? Latitude { get; init; }
    public decimal? Longitude { get; init; }
    public decimal? LocationAccuracyM { get; init; }
    public PhotoLocationSource LocationSource { get; init; }
}
