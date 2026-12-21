using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Approvals.Handlers;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Integration.Tests.Infrastructure;

/// <summary>Small staff-side calls the Stage 5 review tests share.</summary>
internal static class WorkCalls
{
    public static async Task AssignAsync(HttpClient client, Guid jobId, Guid memberId)
    {
        var job = await GarageActors.ReadAsync<JobDetailDto>(await client.GetAsync($"/api/jobs/{jobId}"));
        var assigned = await client.PutAsJsonAsync(
            $"/api/jobs/{jobId}/assignment",
            new AssignJobRequest(job.Revision, memberId),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
    }

    public static async Task HidePricesFromMechanicsAsync(HttpClient owner, bool hide = true)
    {
        var settings = await owner.PutAsJsonAsync(
            "/api/workshop/work-settings",
            new WorkSettingsDto(3, hide),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
    }

    public static Task<HttpResponseMessage> RecordApprovalAsync(
        HttpClient client,
        Guid documentId,
        params (Guid LineId, bool Approve)[] items) =>
        client.PostAsJsonAsync(
            $"/api/estimates/{documentId}/approval",
            new RecordApprovalRequest(
                "Ravi Kumar",
                ApprovalMethod.Phone,
                "Customer rang",
                items.Select(i => new StaffItemDecision(
                    i.LineId,
                    i.Approve ? ApprovalLineDecision.Approved : ApprovalLineDecision.Declined,
                    null)).ToArray()),
            GarageApiFactory.JsonOptions);

    public static async Task<HttpResponseMessage> RemoveLineAsync(HttpClient client, Guid jobId, Guid lineId, int revision)
    {
        using var remove = new HttpRequestMessage(HttpMethod.Delete, $"/api/jobs/{jobId}/lines/{lineId}");
        remove.Content = JsonContent.Create(new RevisionOnlyRequest(revision), options: GarageApiFactory.JsonOptions);
        return await client.SendAsync(remove);
    }

    public static Task<HttpResponseMessage> UpdateLineAsync(
        HttpClient client,
        Guid jobId,
        Guid lineId,
        int revision,
        JobLineRequest line) =>
        client.PatchAsJsonAsync(
            $"/api/jobs/{jobId}/lines/{lineId}",
            line with { ExpectedRevision = revision },
            GarageApiFactory.JsonOptions);

    public static async Task<FavouriteDto> CreateFavouriteAsync(HttpClient owner, string description, long price)
    {
        var created = await owner.PostAsJsonAsync(
            "/api/favourites",
            new FavouriteRequest(JobLineKind.Part, description, $"The {description} is worn", "The engine loses power", "pc", price),
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return await GarageActors.ReadAsync<FavouriteDto>(created);
    }

    public static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}
