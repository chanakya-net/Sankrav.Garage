using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Sankrav.Garage.Application.Features.Approvals;
using Sankrav.Garage.Infrastructure.Observability;

namespace Sankrav.Garage.Api.Observability;

/// <summary>Traces through the safe span processor, and the app's own meters. Meter tags carry no personal data.</summary>
internal static class GarageTelemetryExtensions
{
    public static void AddGarageTelemetry(this IServiceCollection services)
    {
        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("sankrav-garage-api"))
            .WithTracing(tracing =>
            {
                tracing
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddEntityFrameworkCoreInstrumentation()
                    .AddProcessor(new SafeSpanProcessor());
            })
            .WithMetrics(metrics => metrics.AddMeter(ApprovalMetrics.MeterName, "Sankrav.Garage.Identity"));
    }
}
