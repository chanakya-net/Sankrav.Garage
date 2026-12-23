using JasperFx.CommandLine;
using Sankrav.Garage.Infrastructure.Notifications.Messaging;

namespace Sankrav.Garage.Api.Startup;

/// <summary>
/// <c>dotnet Sankrav.Garage.Api.dll messaging-check</c>. A command rather than an endpoint, so no web caller can start it.
/// </summary>
[Description("Checks the connection to Sankrav Messages without sending anything", Name = "messaging-check")]
public sealed class MessagingCheckCommand : JasperFxAsyncCommand<NetCoreInput>
{
    public override async Task<bool> Execute(NetCoreInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        using var host = input.BuildHost();
        var results = await host.Services.GetRequiredService<MessagingConnectionCheck>().RunAsync(CancellationToken.None);
        foreach (var result in results)
        {
            Console.WriteLine($"{(result.Passed ? "ok  " : "FAIL")} {result.Step}: {result.Detail}");
        }

        return results.All(result => result.Passed);
    }
}
