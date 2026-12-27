using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Sankrav.Garage.Application.Features.Customers.Contracts;
using Sankrav.Garage.Application.Features.Jobs.Contracts;
using Sankrav.Garage.Application.Features.Work.Contracts;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Integration.Tests.Tests;

namespace Sankrav.Garage.Integration.Tests.Infrastructure;

/// <summary>The customer's side of the approval page, driven by plain form posts like a browser without script.</summary>
internal static class ApprovalPage
{
    public const string RightDigits = "98470 12345";

    public static async Task<HttpResponseMessage> PostFormAsync(
        HttpClient client,
        string url,
        string? cookie,
        IEnumerable<KeyValuePair<string, string>> fields,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) };
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            request.Headers.Add(name, value);
        }

        return await client.SendAsync(request);
    }

    public static Task<HttpResponseMessage> DecideAsync(
        HttpClient client,
        string path,
        string? cookie,
        IEnumerable<KeyValuePair<string, string>> fields) =>
        PostFormAsync(client, $"{path}/decision", cookie, fields);

    public static Task<HttpResponseMessage> TryVerifyAsync(HttpClient client, string path, string jobNumber, string phone = RightDigits) =>
        PostFormAsync(client, $"{path}/verify", null, Identity(jobNumber, phone));

    public static async Task<string> BodyAsync(HttpResponseMessage response) => await response.Content.ReadAsStringAsync();

    public static async Task<HttpResponseMessage> GetAsync(HttpClient client, string url, string? cookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return await client.SendAsync(request);
    }

    /// <summary>Passes the identity check and returns the session cookie ("name=value").</summary>
    public static async Task<string> VerifyAsync(HttpClient client, string path, string jobNumber, string phone = RightDigits)
    {
        var response = await PostFormAsync(client, $"{path}/verify", null, Identity(jobNumber, phone));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.Single(response.Headers.GetValues("Set-Cookie")).Split(';')[0];
    }

    public static List<KeyValuePair<string, string>> Identity(string jobNumber, string phone = RightDigits) =>
        [new("jobNumber", jobNumber), new("phoneDigits", phone)];

    /// <summary>A form with one decision per line ("approve" or "decline"), optional notes and the overall comment.</summary>
    public static List<KeyValuePair<string, string>> Answers(
        IEnumerable<(Guid LineId, string Decision)> items,
        string comment,
        string? note = null)
    {
        var fields = new List<KeyValuePair<string, string>> { new("comment", comment) };
        foreach (var (lineId, decision) in items)
        {
            var id = lineId.ToString("N", CultureInfo.InvariantCulture);
            fields.Add(new("item", id));
            fields.Add(new("decision_" + id, decision));
            if (note is not null)
            {
                fields.Add(new("note_" + id, note));
            }
        }

        return fields;
    }

    public static async Task<string> SendAsync(GarageApiFactory factory, HttpClient staff, Guid documentId)
    {
        var response = await staff.PostAsync($"/api/estimates/{documentId}/approval-requests", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var mail = await factory.EmailSender.WaitForApprovalRequestAsync();
        return new Uri(mail.ApprovalUrl).AbsolutePath;
    }

    /// <summary>Adds the lines, makes an estimate and sends it. Returns the link path and the work after the estimate.</summary>
    public static async Task<(string Path, JobWorkDto Work, Guid DocumentId)> EstimateAndSendAsync(
        GarageApiFactory factory,
        HttpClient staff,
        Guid jobId,
        params (string Description, long Price)[] lines)
    {
        var work = await EstimatesWorkAndHandoverIntegrationTests.GetWorkAsync(staff, jobId);
        foreach (var (description, price) in lines)
        {
            work = await EstimatesWorkAndHandoverIntegrationTests.AddLineAsync(
                staff,
                jobId,
                work.Revision,
                EstimatesWorkAndHandoverIntegrationTests.Line(JobLineKind.Part, description, "pc", "1", price));
        }

        var estimate = await EstimatesWorkAndHandoverIntegrationTests.CreateEstimateAsync(staff, jobId, work.Revision);
        var path = await SendAsync(factory, staff, estimate.Document.Id);
        return (path, await EstimatesWorkAndHandoverIntegrationTests.GetWorkAsync(staff, jobId), estimate.Document.Id);
    }

    /// <summary>Makes a new version of the estimate and sends it, which replaces the open request.</summary>
    public static async Task<Guid> SendNewVersionAsync(GarageApiFactory factory, HttpClient staff, Guid jobId)
    {
        var work = await EstimatesWorkAndHandoverIntegrationTests.GetWorkAsync(staff, jobId);
        var estimate = await EstimatesWorkAndHandoverIntegrationTests.CreateEstimateAsync(staff, jobId, work.Revision);
        await SendAsync(factory, staff, estimate.Document.Id);
        return estimate.Document.Id;
    }

    /// <summary>Another customer, vehicle and job in the same workshop.</summary>
    public static async Task<(CustomerDto Customer, VehicleDto Vehicle, JobDetailDto Job)> OpenJobAsync(
        HttpClient staff,
        string plate,
        string email)
    {
        var customer = await GarageActors.ReadAsync<CustomerDto>(await staff.PostAsJsonAsync(
            "/api/customers",
            new Sankrav.Garage.Api.Controllers.CustomerRequest("Ravi Kumar", EstimatesWorkAndHandoverIntegrationTests.CustomerPhone, email),
            GarageApiFactory.JsonOptions));
        var vehicle = await GarageActors.CreateVehicleAsync(staff, customer.Id, plate);
        var opened = await staff.PostAsJsonAsync("/api/jobs", GarageActors.OpenRequest(customer, vehicle), GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        return (customer, vehicle, await GarageActors.ReadAsync<JobDetailDto>(opened));
    }

    /// <summary>Saves a new email (and the same name and phone) on the customer, as the customer screen does.</summary>
    public static async Task ChangeEmailAsync(HttpClient staff, Guid customerId, string email)
    {
        var update = await staff.PutAsJsonAsync(
            $"/api/customers/{customerId}",
            new { name = "Ravi Kumar", phone = EstimatesWorkAndHandoverIntegrationTests.CustomerPhone, email },
            GarageApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
    }

    public static async Task<StaffAlertsDto> AlertsAsync(HttpClient staff) =>
        await GarageActors.ReadAsync<StaffAlertsDto>(await staff.GetAsync("/api/alerts"));
}
