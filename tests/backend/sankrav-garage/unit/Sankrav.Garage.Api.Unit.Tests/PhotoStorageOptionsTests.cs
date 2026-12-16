using Microsoft.Extensions.Hosting;
using NSubstitute;
using Sankrav.Garage.Application.Abstractions.Storage;
using Sankrav.Garage.Infrastructure.Storage;

namespace Sankrav.Garage.Api.Unit.Tests;

public sealed class PhotoStorageOptionsTests
{
    private const string Emulator =
        "DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=a2V5;BlobEndpoint=http://azurite:10000/devstoreaccount1;";

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void Disabled_IsAcceptedOnlyInDevelopmentAndTesting(string environmentName)
    {
        Assert.True(Validate(new PhotoStorageOptions(), environmentName).Succeeded);
        Assert.True(Validate(new PhotoStorageOptions(), "Production").Failed);
        Assert.True(Validate(new PhotoStorageOptions(), "Staging").Failed);
    }

    [Fact]
    public void Azure_RequiresAnHttpsServiceUri()
    {
        Assert.True(Validate(Azure(uri: "https://garagephotos.blob.core.windows.net"), "Production").Succeeded);
        Assert.True(Validate(Azure(uri: "http://garagephotos.blob.core.windows.net"), "Production").Failed);
        Assert.True(Validate(Azure(uri: null), "Production").Failed);
    }

    [Fact]
    public void ConnectionString_IsAcceptedOnlyForTheEmulatorAccount()
    {
        var emulator = Azure(uri: null);
        emulator.ConnectionString = Emulator;
        emulator.CreateContainerIfNotExists = true;
        emulator.EmulatorPublicBlobEndpoint = "http://localhost:10010/devstoreaccount1";
        Assert.True(Validate(emulator, "Development").Succeeded);
        Assert.True(Validate(emulator, "Production").Failed);
        emulator.AllowEmulator = true;
        Assert.True(Validate(emulator, "Production").Succeeded);

        var realAccount = Azure(uri: null);
        realAccount.ConnectionString =
            "DefaultEndpointsProtocol=https;AccountName=garagephotos;AccountKey=a2V5;EndpointSuffix=core.windows.net";
        Assert.True(Validate(realAccount, "Development").Failed);

        Assert.True(PhotoStorageOptionsValidator.IsEmulatorConnectionString("UseDevelopmentStorage=true"));
        Assert.False(PhotoStorageOptionsValidator.IsEmulatorConnectionString("not a = valid ; ; = string"));
    }

    [Fact]
    public void EmulatorOnlySwitches_AreRefusedForRealAccounts()
    {
        var create = Azure(uri: "https://garagephotos.blob.core.windows.net");
        create.CreateContainerIfNotExists = true;
        Assert.True(Validate(create, "Development").Failed);

        var rewrite = Azure(uri: "https://garagephotos.blob.core.windows.net");
        rewrite.EmulatorPublicBlobEndpoint = "http://localhost:10010/devstoreaccount1";
        Assert.True(Validate(rewrite, "Development").Failed);
    }

    [Theory]
    [InlineData("localhost:10010/devstoreaccount1")]
    [InlineData("/devstoreaccount1")]
    [InlineData("ftp://localhost:10010/devstoreaccount1")]
    public void EmulatorPublicEndpoint_MustBeAnAbsoluteHttpUri(string endpoint)
    {
        var options = Azure(uri: null);
        options.ConnectionString = Emulator;
        options.EmulatorPublicBlobEndpoint = endpoint;
        Assert.True(Validate(options, "Development").Failed);
    }

    [Theory]
    [InlineData("Garage-Photos", 5)]
    [InlineData("ga", 5)]
    [InlineData("garage--photos", 5)]
    [InlineData("garage-photos", 0)]
    [InlineData("garage-photos", 16)]
    [InlineData("garage-photos", 5, "S3")]
    public void BadContainerNamesLinkLifetimesAndProviders_AreRefused(string container, int minutes, string provider = "AzureBlob")
    {
        var options = Azure(uri: "https://garagephotos.blob.core.windows.net");
        options.ContainerName = container;
        options.ReadLinkMinutes = minutes;
        options.Provider = provider;
        Assert.True(Validate(options, "Production").Failed);
    }

    [Fact]
    public void BlobKeys_AreWorkshopThenJobThenPhoto()
    {
        var workshop = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var job = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var photo = Guid.Parse("33333333-3333-3333-3333-333333333333");
        Assert.Equal(
            "11111111-1111-1111-1111-111111111111/22222222-2222-2222-2222-222222222222/33333333-3333-3333-3333-333333333333",
            PhotoBlobKeys.Photo(workshop, job, photo));
        Assert.EndsWith(".preview", PhotoBlobKeys.Preview(workshop, job, photo), StringComparison.Ordinal);
    }

    private static PhotoStorageOptions Azure(string? uri) => new()
    {
        Provider = PhotoStorageOptions.AzureBlobProvider,
        BlobServiceUri = uri,
    };

    private static Microsoft.Extensions.Options.ValidateOptionsResult Validate(PhotoStorageOptions options, string environmentName)
    {
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(environmentName);
        return new PhotoStorageOptionsValidator(environment).Validate(null, options);
    }
}
