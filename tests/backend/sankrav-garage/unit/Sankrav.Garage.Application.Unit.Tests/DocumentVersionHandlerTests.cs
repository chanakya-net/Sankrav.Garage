using ErrorOr;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sankrav.Garage.Application.Abstractions.Documents;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Documents.Abstractions;
using Sankrav.Garage.Application.Features.Documents.Contracts;
using Sankrav.Garage.Application.Features.Documents.Handlers;
using Sankrav.Garage.Application.Features.Jobs.Abstractions;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;
using Sankrav.Garage.Domain.Photos;
using Wolverine;

namespace Sankrav.Garage.Application.Unit.Tests;

public sealed class DocumentVersionHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 4, 30, 0, TimeSpan.Zero);
    private readonly IDocumentPersistence _documents = Substitute.For<IDocumentPersistence>();
    private readonly IDocumentBlobStore _blobs = Substitute.For<IDocumentBlobStore>();
    private readonly ICurrentStaffContext _staff = Substitute.For<ICurrentStaffContext>();
    private readonly Guid _workshopId = Guid.NewGuid();

    public DocumentVersionHandlerTests()
    {
        _staff.IsAuthenticated.Returns(true);
        _staff.WorkshopId.Returns(_workshopId);
        _staff.MemberId.Returns(Guid.NewGuid());
        _staff.WorkshopRole.Returns(WorkshopRole.Owner);
    }

    [Fact]
    public async Task IntakeReceipt_OnAWorkCompleteJob_IsRefusedBeforeAnyPhotoIsCopied()
    {
        var source = WorkCompleteSource();
        var job = source.Job;
        var photo = source.ChosenPhotos.Single();
        _documents.LoadSnapshotSourceAsync(default!, default, default!, default).ReturnsForAnyArgs(source);
        _documents.CheckExistingRequestKeyAsync(default!, default, default!, default)
            .ReturnsForAnyArgs((ErrorOr<DocumentVersionDto?>)(DocumentVersionDto?)null);

        var result = await Handler().Handle(
            new CreateDocumentVersionCommand(job.Id, DocumentKind.Intake, job.Revision, Guid.NewGuid(), "en-IN", [photo.Id]),
            CancellationToken.None);

        Assert.Equal(GarageErrors.Job.Closed.Code, result.FirstError.Code);
        Assert.Empty(_blobs.ReceivedCalls());
        await _documents.DidNotReceiveWithAnyArgs().CreateVersionAsync(default!, default);
    }

    private CreateDocumentVersionCommandHandler Handler() =>
        new(
            _documents,
            Substitute.For<IJobPersistence>(),
            _blobs,
            Substitute.For<IDocumentRenderer>(),
            Substitute.For<IMessageBus>(),
            _staff,
            TimeProvider.System,
            NullLogger<CreateDocumentVersionCommandHandler>.Instance);

    private DocumentSnapshotSource WorkCompleteSource()
    {
        var (job, intake) = OpenJob();
        var photo = Photo(job);
        var owner = new JobActor(Guid.NewGuid(), WorkshopRole.Owner);
        job.ChangeStatus(1, JobWorkStatus.InProgress, null, owner, Now);
        job.ChangeStatus(2, JobWorkStatus.WorkComplete, null, owner, Now);
        var workshop = Workshop.Create(_workshopId, new WorkshopProfileInput("Apex", "999", "Road 1"), Now).Value;
        return new DocumentSnapshotSource(workshop, job, intake, [photo]);
    }

    private (Job Job, JobIntake Intake) OpenJob()
    {
        var customer = Customer.Create(_workshopId, "Asha Rao", "+91 98765 43210", Now).Value;
        var vehicle = Vehicle.Create(_workshopId, customer.Id, "MH 12 AB 1234", "Swift", Now).Value;
        var opened = Job.Open(
            new JobOpenInput(
                Guid.NewGuid(),
                "1042",
                customer,
                vehicle,
                new JobIntakeDetails(42_500, 4, "Brake squeal", "Check pads", null, null),
                null,
                null,
                new JobActor(Guid.NewGuid(), WorkshopRole.Adviser)),
            Now).Value;
        return (opened.Job, opened.Intake);
    }

    private static JobPhoto Photo(Job job) =>
        JobPhoto.Create(
            Guid.NewGuid(),
            job,
            new PhotoDetails(
                PhotoKind.FuelGauge,
                new PhotoFile(new string('a', 64), 120_000, 800, 600, 15_000),
                new PhotoEvidence(Now, PhotoTimeSource.File, 9.9312m, 76.2673m, 8.5m, PhotoLocationSource.Device)),
            Guid.NewGuid(),
            Now).Value;
}
