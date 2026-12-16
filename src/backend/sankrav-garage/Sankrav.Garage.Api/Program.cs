using System.Globalization;
using Sankrav.Garage.Api.Observability;
using Sankrav.Garage.Api.Startup;
using JasperFx;
using Sankrav.Garage.Infrastructure.Observability;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

var redactor = new LogEventRedactor(maskPersonalData: true);
builder.Host.UseSerilog(
    (context, services, loggerConfig) =>
    {
        loggerConfig
            .ReadFrom.Configuration(context.Configuration)
            .Enrich.FromLogContext()
            .WriteToRedactedSinks(
                services,
                redactor,
                asyncBufferSize: 10_000,
                sinks => sinks.Console(formatProvider: CultureInfo.InvariantCulture));
    },
    preserveStaticLogger: true);

builder.Services.AddGarageApiHost(builder.Configuration, builder.Environment);

var app = builder.Build();
app.UseGarageApiPipeline();

// A JasperFx command such as `codegen write` (used by the Docker build) runs instead of the app.
// Option-style arguments (--environment=..., as passed by hosts and WebApplicationFactory) just run the app.
if (args.Length > 0 && !args[0].StartsWith('-'))
{
    return await app.RunJasperFxCommands(args);
}

await app.RunAsync();
return 0;
