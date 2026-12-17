using System.Globalization;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Sankrav.Garage.Integration.Tests.Infrastructure;

/// <summary>
/// One Azurite blob emulator for the whole test run, the same image the local stack uses.
/// Each test uses its own container name, so tests stay independent and parallel.
/// </summary>
public sealed class SharedAzuriteFixture : IAsyncLifetime
{
    public const string AccountKey =
        "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";

    private readonly IContainer _container = new ContainerBuilder("mcr.microsoft.com/azure-storage/azurite:3.34.0")
        .WithCommand("azurite-blob", "--blobHost", "0.0.0.0", "--skipApiVersionCheck", "--inMemoryPersistence")
        .WithPortBinding(10000, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(10000))
        .Build();

    public string ConnectionString { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        var port = _container.GetMappedPublicPort(10000);
        ConnectionString = string.Create(
            CultureInfo.InvariantCulture,
            $"DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey={AccountKey};" +
            $"BlobEndpoint=http://{_container.Hostname}:{port}/devstoreaccount1;");
    }

    public static string NewContainerName() => $"it-{Guid.NewGuid():N}";

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();
}
