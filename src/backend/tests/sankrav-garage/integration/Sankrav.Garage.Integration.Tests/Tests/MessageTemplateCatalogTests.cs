using Microsoft.Extensions.DependencyInjection;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Infrastructure.Notifications.Messaging;
using Sankrav.Garage.Infrastructure.Persistence;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

/// <summary>The saved copy of the published templates, through the restricted runtime role.</summary>
[Collection("Garage Integration")]
public sealed class MessageTemplateCatalogTests(SharedPostgresFixture postgres)
{
    [Fact]
    public async Task Download_ReplacesTheSavedCopy_AndAFailedDownloadKeepsIt()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var messages = new PublishedTemplates { Templates = [Template("job_received", 1), Template("job_ready", 1)] };

        Assert.Equal(2, await DownloadAsync(factory, messages));
        Assert.Equal([("job_ready", 1), ("job_received", 1)], await SavedAsync(factory));

        // One template has a new revision and the other was withdrawn.
        messages.Templates = [Template("job_received", 2)];
        await DownloadAsync(factory, messages);
        Assert.Equal([("job_received", 2)], await SavedAsync(factory));

        messages.Templates = null;
        await Assert.ThrowsAsync<HttpRequestException>(() => DownloadAsync(factory, messages));

        await using var scope = factory.Services.CreateAsyncScope();
        var saved = Assert.Single(await scope.ServiceProvider.GetRequiredService<IMessageTemplateCatalog>()
            .ListAsync(TestContext.Current.CancellationToken));
        Assert.True(saved.Named);
        Assert.Equal(new MessageTemplateField("job", "Text", 64), Assert.Single(saved.Body));
        Assert.Equal(new MessageTemplateButton(0, "URL", null, 32), Assert.Single(saved.Buttons));
    }

    [Fact]
    public async Task ReplicasThatStartTogether_DoNotFail()
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var messages = new PublishedTemplates { Templates = [Template("job_received", 1)] };

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => DownloadAsync(factory, messages)));

        Assert.Equal([("job_received", 1)], await SavedAsync(factory));
    }

    private static async Task<int> DownloadAsync(GarageApiFactory factory, ICustomerMessaging messages)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var catalog = new MessageTemplateCatalog(
            scope.ServiceProvider.GetRequiredService<GarageDbContext>(), messages, TimeProvider.System);
        return await catalog.DownloadAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<(string Key, int Number)[]> SavedAsync(GarageApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IMessageTemplateCatalog>()
            .ListAsync(TestContext.Current.CancellationToken);
        return [.. saved.Select(t => (t.Key, t.Number))];
    }

    private static MessageTemplate Template(string key, int number) => new(key, "en-US", "Text", number, "UTILITY")
    {
        Named = true,
        Body = [new("job", "Text", 64)],
        Buttons = [new(0, "URL", null, 32)],
    };

    private sealed class PublishedTemplates : ICustomerMessaging
    {
        public IReadOnlyList<MessageTemplate>? Templates { get; set; }

        public bool IsEnabled => true;

        public string? ConsentNotice => null;

        public Task<ConsentOutcome> RegisterConsentAsync(CustomerConsent consent, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CustomerMessageOutcome> SendAsync(CustomerMessage message, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<MessageTemplate>> GetTemplatesAsync(CancellationToken cancellationToken) =>
            Templates is null ? throw new HttpRequestException("Messages is down") : Task.FromResult(Templates);

        public Task<MessageDeliveryStatus?> GetStatusAsync(Guid messageId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
