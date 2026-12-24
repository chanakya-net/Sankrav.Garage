using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Jobs;
using Sankrav.Garage.Application.Features.Jobs.Handlers;
using Sankrav.Garage.Application.Features.Approvals.Handlers;
using Sankrav.Garage.Application.Features.Work.Handlers;

namespace Sankrav.Garage.Api.Unit.Tests;

/// <summary>
/// Proves no route can change a job without naming the revision the person was looking at.
/// Notes and work entries (added, never edited, retried by their phone-made ID) are the only job writes allowed
/// without one. A customer message (JobMessagesController) changes nothing on the job.
/// Approval and favourite routes never take a job ID: an approval reaches the job through its estimate
/// version and raises the revision under the job lock.
/// </summary>
public sealed class JobRevisionGatePolicyTests
{
    private static readonly string[] RevisionFreeJobWrites =
    [
        nameof(JobsController.OpenJob),
        nameof(JobsController.AddNote),
    ];

    [Fact]
    public void EveryJobWriteRoute_TakesAnExpectedRevision()
    {
        var writes = typeof(JobsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>()
                .Any(a => a.HttpMethods.Any(verb => verb is "POST" or "PUT" or "PATCH" or "DELETE")))
            .ToArray();

        Assert.NotEmpty(writes);
        var gated = writes.Where(m => !RevisionFreeJobWrites.Contains(m.Name)).ToArray();
        Assert.Equal(3, gated.Length);

        foreach (var action in gated)
        {
            var template = action.GetCustomAttributes<HttpMethodAttribute>().Single().Template ?? string.Empty;
            Assert.Contains("{jobId:guid}", template, StringComparison.Ordinal);
            Assert.Contains(
                action.GetParameters(),
                p => typeof(IRevisionedJobRequest).IsAssignableFrom(p.ParameterType)
                    && p.GetCustomAttribute<FromBodyAttribute>() is not null);
        }
    }

    [Fact]
    public void EveryWorkTabWriteRoute_TakesAnExpectedRevision_ExceptWorkEntries()
    {
        var writes = WriteActions(typeof(JobWorkController));
        Assert.NotEmpty(writes);
        var gated = writes.Where(m => m.Name != nameof(JobWorkController.RecordEntry)).ToArray();
        Assert.Equal(6, gated.Length);

        foreach (var action in gated)
        {
            var template = action.GetCustomAttributes<HttpMethodAttribute>().Single().Template ?? string.Empty;
            Assert.Contains("{jobId:guid}", template, StringComparison.Ordinal);
            Assert.Contains(
                action.GetParameters(),
                p => typeof(IRevisionedJobRequest).IsAssignableFrom(p.ParameterType)
                    && p.GetCustomAttribute<FromBodyAttribute>() is not null);
        }
    }

    [Fact]
    public void ApprovalAndFavouriteRoutes_NeverTakeAJobIdOrARevisionFreeJobBody()
    {
        var writes = WriteActions(typeof(ApprovalsController)).Concat(WriteActions(typeof(FavouritesController))).ToArray();
        Assert.NotEmpty(writes);
        foreach (var action in writes)
        {
            var template = action.GetCustomAttributes<HttpMethodAttribute>().Single().Template ?? string.Empty;
            Assert.DoesNotContain("jobId", template, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(action.GetParameters(), p => p.Name == "jobId");
        }
    }

    [Fact]
    public void EveryWorkCommandWithAJobId_CarriesAnExpectedRevision_ExceptWorkEntries()
    {
        var commands = CommandsWithJobId(typeof(AddJobLineCommand));
        Assert.Contains(typeof(CreateEstimateCommand), commands);
        Assert.Contains(typeof(CompleteJobCommand), commands);
        Assert.Contains(typeof(DeliverJobCommand), commands);
        var ungated = commands
            .Where(t => t != typeof(RecordWorkEntryCommand) && !typeof(IRevisionedJobCommand).IsAssignableFrom(t))
            .Select(t => t.Name)
            .ToArray();
        Assert.Empty(ungated);
    }

    [Fact]
    public void ApprovalCommands_NeverTakeAJobId()
    {
        var commands = typeof(SendApprovalRequestCommand).Assembly
            .GetTypes()
            .Where(t => t.Namespace == typeof(SendApprovalRequestCommand).Namespace
                && t.Name.EndsWith("Command", StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(commands);
        Assert.DoesNotContain(commands, t => t.GetProperty("JobId") is not null);
    }

    [Fact]
    public void EveryJobChangingCommand_CarriesAnExpectedRevision()
    {
        var commands = typeof(ChangeJobStatusCommand).Assembly
            .GetTypes()
            .Where(t => t.Namespace == typeof(ChangeJobStatusCommand).Namespace
                && t.Name.EndsWith("Command", StringComparison.Ordinal)
                && t.GetProperty("JobId") is not null)
            .ToArray();

        Assert.NotEmpty(commands);
        var ungated = commands
            .Where(t => t != typeof(AddJobNoteCommand) && !typeof(IRevisionedJobCommand).IsAssignableFrom(t))
            .Select(t => t.Name)
            .ToArray();
        Assert.Empty(ungated);
    }

    [Fact]
    public void JobsAreScopedToTheSessionWorkshopAndNeverTakeAWorkshopIdFromTheRoute()
    {
        var routes = typeof(JobsController).Assembly
            .GetTypes()
            .Where(t => t == typeof(JobsController) || t == typeof(CustomersController) || t == typeof(VehiclesController)
                || t == typeof(JobPhotosController) || t == typeof(DocumentsController) || t == typeof(JobWorkController)
                || t == typeof(ApprovalsController) || t == typeof(FavouritesController)
                || t == typeof(JobMessagesController))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>())
            .Select(a => a.Template ?? string.Empty);

        Assert.DoesNotContain(routes, r => r.Contains("workshopId", StringComparison.OrdinalIgnoreCase));
    }

    private static MethodInfo[] WriteActions(Type controller) =>
        controller
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>()
                .Any(a => a.HttpMethods.Any(verb => verb is "POST" or "PUT" or "PATCH" or "DELETE")))
            .ToArray();

    private static Type[] CommandsWithJobId(Type sample) =>
        sample.Assembly
            .GetTypes()
            .Where(t => t.Namespace == sample.Namespace
                && t.Name.EndsWith("Command", StringComparison.Ordinal)
                && t.GetProperty("JobId") is not null)
            .ToArray();
}
