using System.Reflection;
using JasperFx;
using JasperFx.CodeGeneration;
using JasperFx.CodeGeneration.Model;
using Sankrav.Garage.Infrastructure.Observability;
using Serilog;
using Serilog.Configuration;
using Serilog.Core;
using Wolverine;
using Wolverine.Configuration;
using Wolverine.FluentValidation;

namespace Sankrav.Garage.Api.Observability;

public static class SerilogHostExtensions
{
    public static LoggerConfiguration WriteToRedactedSinks(
        this LoggerConfiguration loggerConfiguration,
        IServiceProvider services,
        LogEventRedactor redactor,
        int asyncBufferSize,
        Action<LoggerSinkConfiguration> exporters)
    {
        ArgumentNullException.ThrowIfNull(loggerConfiguration);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(redactor);
        ArgumentNullException.ThrowIfNull(exporters);

        loggerConfiguration.WriteTo.Async(
            asyncConfig => asyncConfig.Redacted(redactor, exporters),
            bufferSize: asyncBufferSize);

        foreach (var sink in services.GetServices<ILogEventSink>())
        {
            loggerConfiguration.WriteTo.Redacted(redactor, s => s.Sink(sink));
        }

        return loggerConfiguration;
    }
}

public static class WolverineHostExtensions
{
    public static IServiceCollection AddGarageWolverine(
        this IServiceCollection services,
        Assembly applicationAssembly,
        IHostEnvironment environment,
        bool useStaticInDevelopment = false)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(applicationAssembly);
        ArgumentNullException.ThrowIfNull(environment);

        services.CritterStackDefaults(defaults =>
        {
            defaults.Production.GeneratedCodeMode = TypeLoadMode.Static;
            defaults.Production.AssertAllPreGeneratedTypesExist = true;
            if (useStaticInDevelopment)
            {
                defaults.Development.GeneratedCodeMode = TypeLoadMode.Static;
                defaults.Development.AssertAllPreGeneratedTypesExist = true;
            }
        });

        services.AddWolverine(ExtensionDiscovery.ManualOnly, opts =>
        {
            opts.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;
            // Handlers live in the Application assembly; the generated code lives in the entry (Api)
            // assembly, where `codegen write` puts it and TypeLoadMode.Static looks for it.
            opts.Discovery.IncludeAssembly(applicationAssembly);
            opts.UseRuntimeCompilation();
            opts.UseFluentValidation(RegistrationBehavior.ExplicitRegistration);
            opts.Policies.MessageFailureLogLevel(LogLevel.None);
            opts.Tracking.RecordExceptionsOnSpans = false;

            opts.PublishMessage<Sankrav.Garage.Application.Features.Documents.Messages.DispatchDocumentAccessCodeEmailMessage>()
                .ToLocalQueue("customer-emails");
            opts.PublishMessage<Sankrav.Garage.Application.Features.Approvals.Messages.DispatchApprovalRequestEmailMessage>()
                .ToLocalQueue("customer-emails");
            opts.PublishMessage<Sankrav.Garage.Application.Features.Approvals.Messages.DispatchApprovalDecisionEmailMessage>()
                .ToLocalQueue("customer-emails");
            opts.LocalQueue("customer-emails").MaximumParallelMessages(4);
            opts.PublishMessage<Sankrav.Garage.Application.Features.Documents.Messages.DispatchDocumentWhatsAppMessage>()
                .ToLocalQueue("customer-messages");
            opts.PublishMessage<Sankrav.Garage.Application.Features.Approvals.Messages.DispatchApprovalWhatsAppMessage>()
                .ToLocalQueue("customer-messages");
            opts.LocalQueue("customer-messages").MaximumParallelMessages(2);

            opts.PublishMessage<Sankrav.Garage.Application.Features.Documents.Messages.RenderDocumentPdfMessage>()
                .ToLocalQueue("document-pdfs");
            opts.LocalQueue("document-pdfs").MaximumParallelMessages(2);

            if (!environment.IsDevelopment() || useStaticInDevelopment)
            {
                opts.CodeGeneration.TypeLoadMode = TypeLoadMode.Static;
            }
        });

        return services;
    }
}
