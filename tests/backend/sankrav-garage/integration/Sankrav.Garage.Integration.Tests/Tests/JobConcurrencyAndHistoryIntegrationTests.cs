using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Infrastructure;
using static Sankrav.Garage.Integration.Tests.Tests.JobBookIntegrationTests;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class JobConcurrencyAndHistoryIntegrationTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task TwoAdvisersChangeTheSameRevision_FirstSavesSecondSeesBothVersions()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "asha@race.in", "Race Motors");
        var adviser = await actors.AddStaffAsync(owner, "Divya", "divya@race.in", WorkshopRole.Adviser);
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH12RR0001");

        var first = await PatchIntakeAsync(owner.Client, job, job.Revision, job.Intake, new DateOnly(2026, 12, 24));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(2, (await GarageActors.ReadAsync<JobDetailDto>(first)).Revision);

        var mine = job.Intake with { Complaint = "Clutch slips in second gear" };
        var second = await PatchIntakeAsync(adviser.Client, job, job.Revision, mine, job.ExpectedHandover);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var (code, current) = await ReadConflictAsync(second);
        Assert.Equal("Job.RevisionConflict", code);
        Assert.Equal(2, current.Revision);
        Assert.Equal(new DateOnly(2026, 12, 24), current.ExpectedHandover);
        Assert.Equal("Brakes squeal", current.Intake.Complaint);

        // The adviser decides to keep both changes and saves again against the revision they were shown.
        var retry = await PatchIntakeAsync(adviser.Client, job, current.Revision, mine, current.ExpectedHandover);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var saved = await GarageActors.ReadAsync<JobDetailDto>(retry);
        Assert.Equal(3, saved.Revision);
        Assert.Equal("Clutch slips in second gear", saved.Intake.Complaint);
        Assert.Equal(new DateOnly(2026, 12, 24), saved.ExpectedHandover);
    }

    [Fact]
    public async Task TwoAdvisersRaceAtTheSameMoment_ExactlyOneWins()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "asha@sim.in", "Sim Motors");
        var adviser = await actors.AddStaffAsync(owner, "Divya", "divya@sim.in", WorkshopRole.Adviser);
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH12SS0001");

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = Task.Run(async () =>
        {
            await gate.Task;
            return await PatchIntakeAsync(owner.Client, job, 1, job.Intake with { Belongings = "Owner's version" }, null);
        });
        var b = Task.Run(async () =>
        {
            await gate.Task;
            return await PatchIntakeAsync(adviser.Client, job, 1, job.Intake with { Belongings = "Adviser's version" }, null);
        });
        gate.SetResult();
        var results = await Task.WhenAll(a, b);

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        var loser = Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        var winner = await GarageActors.ReadAsync<JobDetailDto>(results.Single(r => r.StatusCode == HttpStatusCode.OK));
        var (_, current) = await ReadConflictAsync(loser);
        Assert.Equal(winner.Intake.Belongings, current.Intake.Belongings);
        Assert.Equal(2, current.Revision);
    }

    [Fact]
    public async Task CompletedJobRequiresManagerOrOwnerReopenBeforeAnyoneCanEdit()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "owner@lock.in", "Lock Motors");
        var manager = await actors.AddStaffAsync(owner, "Anu", "manager@lock.in", WorkshopRole.Manager);
        var adviser = await actors.AddStaffAsync(owner, "Dev", "advisor@lock.in", WorkshopRole.Adviser);
        var mechanic = await actors.AddStaffAsync(owner, "Mohan", "mechanic@lock.in", WorkshopRole.Mechanic);
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH12NN0007", mechanic.MemberId);
        var note = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Created, (await PostNoteAsync(owner.Client, job.Id, note, "Checked")).StatusCode);
        await PostStatusAsync(mechanic.Client, job.Id, 1, JobWorkStatus.InProgress);
        var result = await PostStatusAsync(mechanic.Client, job.Id, 2, JobWorkStatus.WorkComplete);
        var locked = await GarageActors.ReadAsync<JobDetailDto>(result);
        Assert.Empty(locked.AllowedStatuses);
        Assert.Equal(3, locked.Revision);
        foreach (var client in new[] { adviser.Client, mechanic.Client })
        {
            var refused = await PostStatusAsync(client, job.Id, 3, JobWorkStatus.InProgress);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        foreach (var client in new[] { owner.Client, manager.Client })
        {
            var current = await client.GetFromJsonAsync<JobDetailDto>($"/api/jobs/{job.Id}", GarageApiFactory.JsonOptions);
            Assert.Equal(JobWorkStatus.InProgress, Assert.Single(current!.AllowedStatuses));
            var delay = await PostStatusAsync(client, job.Id, 3, JobWorkStatus.WorkComplete, JobDelayReason.WaitingForParts);
            Assert.Equal("Job.Closed", await ReadCodeAsync(delay));
            var both = await PostStatusAsync(client, job.Id, 3, JobWorkStatus.InProgress, JobDelayReason.WaitingForParts);
            Assert.Equal(HttpStatusCode.Conflict, both.StatusCode);
            var intake = await PatchIntakeAsync(client, job, 3, job.Intake with { Complaint = "Changed" }, null);
            Assert.Equal(HttpStatusCode.Conflict, intake.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await PostNoteAsync(client, job.Id, Guid.NewGuid(), "New")).StatusCode);
            var assign = await client.PutAsJsonAsync(
                $"/api/jobs/{job.Id}/assignment", new AssignJobRequest(3, owner.MemberId), GarageApiFactory.JsonOptions);
            Assert.Equal(HttpStatusCode.Conflict, assign.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Created, (await PostNoteAsync(owner.Client, job.Id, note, "Checked")).StatusCode);
        var reopened = await PostStatusAsync(manager.Client, job.Id, 3, JobWorkStatus.InProgress);
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostNoteAsync(mechanic.Client, job.Id, Guid.NewGuid(), "New")).StatusCode);
        var edit = await PatchIntakeAsync(adviser.Client, job, 4, job.Intake with { Complaint = "Changed" }, null);
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
    }

    [Fact]
    public async Task TwoPhonesAddNotesAtTheSameMoment_BothAreSavedAndRevisionIsUntouched()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "asha@notes.in", "Note Motors");
        var mechanic = await actors.AddStaffAsync(owner, "Mohan", "mohan@notes.in", WorkshopRole.Mechanic);
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH12NN0001", mechanic.MemberId);
        var ownerNoteId = Guid.NewGuid();

        // Concurrent note inserts share the job lock and leave its revision untouched.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var notes = new[]
        {
            Task.Run(async () => { await gate.Task; return await PostNoteAsync(owner.Client, job.Id, ownerNoteId, "Customer approved"); }),
            Task.Run(async () => { await gate.Task; return await PostNoteAsync(mechanic.Client, job.Id, Guid.NewGuid(), "Pads worn"); }),
            Task.Run(async () => { await gate.Task; return await PostNoteAsync(owner.Client, job.Id, ownerNoteId, "Customer approved"); }),
        };
        gate.SetResult();
        var responses = await Task.WhenAll(notes);
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));

        var detail = await owner.Client.GetFromJsonAsync<JobDetailDto>($"/api/jobs/{job.Id}", GarageApiFactory.JsonOptions);
        Assert.Equal(2, detail!.Notes.Count);
        Assert.Equal(1, detail.Revision);
        Assert.Contains(detail.Notes, n => n.AuthorName == "Mohan" && n.Body == "Pads worn");

        var taken = await PostNoteAsync(owner.Client, job.Id, ownerNoteId, "A different note");
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal("Job.NoteIdTaken", await ReadCodeAsync(taken));

        var statusAfterNotes = await PostStatusAsync(mechanic.Client, job.Id, 1, JobWorkStatus.InProgress);
        Assert.Equal(HttpStatusCode.OK, statusAfterNotes.StatusCode);
    }

    [Fact]
    public async Task JobOpenedMonday_IsContinuedTuesdayOnAnotherPhone_WithNamedHistory()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "asha@handoff.in", "Handoff Motors");
        var adviser = await actors.AddStaffAsync(owner, "Divya", "divya@handoff.in", WorkshopRole.Adviser);
        var mechanic = await actors.AddStaffAsync(owner, "Mohan", "mohan@handoff.in", WorkshopRole.Mechanic);

        var job = await GarageActors.OpenJobAsync(adviser.Client, "Kiran", "MH12HH0001");
        var assigned = await adviser.Client.PutAsJsonAsync(
            $"/api/jobs/{job.Id}/assignment",
            new AssignJobRequest(1, mechanic.MemberId),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostNoteAsync(adviser.Client, job.Id, Guid.NewGuid(), "Keys on hook 4")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await adviser.Client.PostAsync("/api/auth/sign-out", null)).StatusCode);

        var phone2 = await actors.SignInOnNewPhoneAsync(mechanic, "mohan@handoff.in");
        var book = await phone2.Client.GetFromJsonAsync<JobBookDto>("/api/jobs?assigned=me", GarageApiFactory.JsonOptions);
        Assert.Equal(job.Id, Assert.Single(book!.Jobs).Id);
        var detail = await phone2.Client.GetFromJsonAsync<JobDetailDto>($"/api/jobs/{job.Id}", GarageApiFactory.JsonOptions);
        Assert.Equal(2, detail!.Revision);
        Assert.Equal(job.Intake, detail.Intake);
        Assert.Equal("Keys on hook 4", Assert.Single(detail.Notes).Body);
        Assert.Equal("Mohan", detail.Assignee?.DisplayName);

        var started = await PostStatusAsync(phone2.Client, job.Id, 2, JobWorkStatus.InProgress, JobDelayReason.WaitingForParts);
        Assert.Equal(3, (await GarageActors.ReadAsync<JobDetailDto>(started)).Revision);
        await AssertHistoryNamesEveryChangeAsync(owner.Client, job.Id);
    }

    private static async Task AssertHistoryNamesEveryChangeAsync(HttpClient client, Guid jobId)
    {
        var history = (await client.GetFromJsonAsync<List<JobEventDto>>(
            $"/api/jobs/{jobId}/history",
            GarageApiFactory.JsonOptions))!;
        Assert.Equal(
            [JobEventKind.Opened, JobEventKind.AssignmentChanged, JobEventKind.NoteAdded, JobEventKind.StatusChanged],
            history.Select(e => e.Kind));
        Assert.Equal(["Divya", "Divya", "Divya", "Mohan"], history.Select(e => e.MemberName));
        Assert.Contains(history[1].Changes, c => c.Field == "assignee" && c.From == null && c.To == "Mohan");
        Assert.All(history, e => Assert.NotEqual(default, e.At));
        Assert.Contains(history[3].Changes, c => c.Field == "workStatus" && c.From == "Open" && c.To == "InProgress");
        Assert.Contains(history[3].Changes, c => c.Field == "delayReason" && c.To == "WaitingForParts");
    }

    [Fact]
    public async Task EveryJobChangingRoute_RefusesAStaleRevisionAndChangesNothing()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "asha@walk.in", "Walk Motors");
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH12WW0001");
        var moved = await PostStatusAsync(owner.Client, job.Id, 1, JobWorkStatus.InProgress);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        Func<Task<HttpResponseMessage>>[] staleWrites =
        [
            () => PatchIntakeAsync(owner.Client, job, 1, job.Intake with { Complaint = "stale" }, null),
            () => PostStatusAsync(owner.Client, job.Id, 1, JobWorkStatus.WorkComplete),
            () => owner.Client.PutAsJsonAsync(
                $"/api/jobs/{job.Id}/assignment",
                new AssignJobRequest(1, owner.MemberId),
                GarageApiFactory.JsonOptions),
        ];

        foreach (var write in staleWrites)
        {
            var response = await write();
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var (code, current) = await ReadConflictAsync(response);
            Assert.Equal("Job.RevisionConflict", code);
            Assert.Equal(2, current.Revision);
        }

        var after = await owner.Client.GetFromJsonAsync<JobDetailDto>($"/api/jobs/{job.Id}", GarageApiFactory.JsonOptions);
        Assert.Equal(2, after!.Revision);
        Assert.Equal(JobWorkStatus.InProgress, after.WorkStatus);
        Assert.Null(after.Assignee);
        Assert.Equal("Brakes squeal", after.Intake.Complaint);
    }

    [Fact]
    public async Task JobStaysOpenAcrossThreeMidnights_AndTheAgeingAlertFollowsTheSetting()
    {
        // PostgreSQL stores whole microseconds. Start with an instant that round-trips exactly on every OS.
        var now = DateTimeOffset.UtcNow;
        var clock = new MutableTimeProvider(now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)));
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db, timeProvider: clock);
        var actors = new GarageActors(factory);
        var owner = await actors.CreateOwnerWithWorkshopAsync("Asha", "asha@age.in", "Age Motors");
        var adviser = await actors.AddStaffAsync(owner, "Divya", "divya@age.in", WorkshopRole.Adviser);
        var job = await GarageActors.OpenJobAsync(owner.Client, "Kiran", "MH12AG0001");

        var fresh = await owner.Client.GetFromJsonAsync<JobBookDto>("/api/jobs", GarageApiFactory.JsonOptions);
        Assert.Equal(7, fresh!.AgeingAfterDays);
        Assert.Equal("Asia/Kolkata", fresh.TimeZone);
        Assert.False(fresh.Jobs[0].IsAgeing);

        clock.Advance(TimeSpan.FromDays(3) + TimeSpan.FromHours(1));
        var threeDays = await owner.Client.GetFromJsonAsync<JobBookDto>("/api/jobs", GarageApiFactory.JsonOptions);
        var row = Assert.Single(threeDays!.Jobs);
        Assert.Equal(JobWorkStatus.Open, row.WorkStatus);
        Assert.Equal(job.JobNumber, row.JobNumber);
        Assert.Equal(job.OpenedAt, row.OpenedAt);
        Assert.Equal(3, row.DaysOpen);
        Assert.False(row.IsAgeing);

        var setting = await owner.Client.PatchAsJsonAsync(
            $"/api/workshops/{owner.Workshop.Id}",
            new WorkshopProfileRequest("Age Motors", "+919876543210", "12 Main Road, Pune", JobAgeingDays: 3),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, setting.StatusCode);

        var ownerView = await owner.Client.GetFromJsonAsync<JobBookDto>("/api/jobs", GarageApiFactory.JsonOptions);
        Assert.True(Assert.Single(ownerView!.Jobs).IsAgeing);
        var adviserView = await adviser.Client.GetFromJsonAsync<JobBookDto>("/api/jobs", GarageApiFactory.JsonOptions);
        Assert.False(Assert.Single(adviserView!.Jobs).IsAgeing);
    }

    private static Task<HttpResponseMessage> PatchIntakeAsync(
        HttpClient client,
        JobDetailDto job,
        int expectedRevision,
        JobIntakeDto intake,
        DateOnly? handover) =>
        client.PatchAsJsonAsync(
            $"/api/jobs/{job.Id}/intake",
            new ChangeJobIntakeRequest(expectedRevision, intake, handover),
            GarageApiFactory.JsonOptions);

    private static async Task<(string? Code, JobDetailDto Current)> ReadConflictAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var code = doc.RootElement.GetProperty("code").GetString();
        var current = doc.RootElement.GetProperty("current").Deserialize<JobDetailDto>(GarageApiFactory.JsonOptions)!;
        return (code, current);
    }
}
