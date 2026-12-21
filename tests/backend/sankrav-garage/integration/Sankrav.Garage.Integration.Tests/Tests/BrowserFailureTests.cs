using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Sankrav.Garage.Integration.Tests.Infrastructure;

namespace Sankrav.Garage.Integration.Tests.Tests;

[Collection("Garage Integration")]
public sealed class BrowserFailureTests(SharedPostgresFixture postgres)
{
    private const string Root = "/api/identity/";
    private const string Complete = Root + "complete";
    private const string Address = "alex@garage.in";

    [Theory]
    [InlineData("contact_required", "email-needed")]
    [InlineData("temporarily_unavailable", "unavailable")]
    [InlineData("unmet_authentication_requirements", "second-factor-needed")]
    [InlineData("untrusted", "restart")]
    public async Task CorrelatedFailureUsesOriginalTabAndOnlyReturnsASafeOutcome(string error, string expected)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        var (tabSecret, path) = await factory.Accounts.StartAsync(browser, "Alex", Address);
        await SyntheticAccounts.CallbackAsync(browser, Failure(path, error));
        using var wrong = await browser.PostAsJsonAsync(Complete, new { tabSecret = new string('z', 43) });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        using var outcome = await browser.PostAsJsonAsync(Complete, new { tabSecret });
        await AssertSafeAsync(outcome, expected);
        using var replay = await browser.PostAsJsonAsync(Complete, new { tabSecret });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal(0, factory.Accounts.StatusCalls);
        Assert.NotEmpty(factory.LogSink.Events);
        Assert.All(factory.LogSink.Events, entry =>
        {
            var text = entry.RenderMessage(System.Globalization.CultureInfo.InvariantCulture);
            Assert.DoesNotContain("provider-detail", text, StringComparison.Ordinal);
            Assert.DoesNotContain(tabSecret, text, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("contact_required", "email-needed")]
    [InlineData("server_error", "unavailable")]
    [InlineData("unmet_authentication_requirements", "second-factor-needed")]
    [InlineData("access_denied", "restart")]
    [InlineData("missing_email", "email-needed")]
    public async Task AppReceivesAnOpaqueSingleUseReturnEvenWhenProviderRejectsSignIn(string error, string expected)
    {
        await using var db = await postgres.CloneDatabaseAsync();
        await using var factory = new GarageApiFactory(db);
        var accounts = factory.Accounts;
        using var browser = await SyntheticAccounts.BrowserAsync(factory);
        var pending = await IdentityBrowserTests.StartAndBindAsync(browser);
        accounts.VerifiedEmail = error != "missing_email";
        var (tabSecret, path) = await accounts.StartAsync(browser, "Alex", Address, flow: BrowserFlow.SharedApp);
        await SyntheticAccounts.CallbackAsync(browser, accounts.VerifiedEmail ? Failure(path, error) : path);
        using var completion = await browser.PostAsJsonAsync(Complete, new { tabSecret });
        var body = await AssertSafeAsync(completion, "app-return");
        var link = new Uri(body.GetProperty("returnUrl").GetString()!);
        Assert.Equal("https://garage.sankrav.test/app-return/android", link.GetLeftPart(UriPartial.Query));
        Assert.Equal(44, link.Fragment.Length);

        using var nativeClient = factory.CreateClient();
        nativeClient.BaseAddress = new Uri("https://garage.sankrav.test");
        var claim = pending with { ReturnCode = link.Fragment[1..] };
        using var result = await nativeClient.PostAsJsonAsync(Root + "app/complete", claim);
        await AssertSafeAsync(result, expected);
        using var replay = await nativeClient.PostAsJsonAsync(Root + "app/complete", claim);
        await AssertSafeAsync(replay, "restart");
        Assert.Equal(0, accounts.StatusCalls);
    }

    private static string Failure(string path, string error) =>
        path[..path.IndexOf("&code=", StringComparison.Ordinal)] + $"&error={error}&error_description=provider-detail";

    private static async Task<JsonElement> AssertSafeAsync(HttpResponseMessage response, string expected)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expected, result.GetProperty("outcome").GetString());
        Assert.True(!result.TryGetProperty("session", out var session) || session.ValueKind == JsonValueKind.Null);
        Assert.DoesNotContain("provider-detail", result.GetRawText(), StringComparison.Ordinal);
        return result;
    }
}
