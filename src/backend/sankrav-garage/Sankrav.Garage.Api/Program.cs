using System.Globalization;
using Sankrav.Garage.Api.Observability;
using Sankrav.Garage.Api.Startup;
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

await app.RunAsync();
