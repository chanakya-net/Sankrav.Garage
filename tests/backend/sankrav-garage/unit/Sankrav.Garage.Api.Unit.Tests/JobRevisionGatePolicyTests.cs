using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Sankrav.Garage.Api.Controllers;
using Sankrav.Garage.Application.Features.Jobs;
using Sankrav.Garage.Application.Features.Jobs.Handlers;

namespace Sankrav.Garage.Api.Unit.Tests;

/// <summary>
/// Proves no route can change a job without naming the revision the person was looking at.
/// Notes are the only job write allowed without one.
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
                || t == typeof(JobPhotosController) || t == typeof(DocumentsController))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>())
            .Select(a => a.Template ?? string.Empty);

        Assert.DoesNotContain(routes, r => r.Contains("workshopId", StringComparison.OrdinalIgnoreCase));
    }
}
