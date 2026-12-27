using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Approvals.Messages;

namespace Sankrav.Garage.Application.Unit.Tests;

public sealed class ApprovalMessageComposerTests
{
    /// <summary>Together, the template's address and the button value must open the approval page.</summary>
    [Theory]
    [InlineData("https://garage.test/", "https://garage.test/a/token")]
    [InlineData("https://garage.test/a/", "https://garage.test/a/token")]
    [InlineData("https://garage.test/d/", null)]
    [InlineData("https://garage.test/a/#", null)]
    [InlineData("https://garage.test/?next=", null)]
    [InlineData("https://staff@garage.test/", null)]
    [InlineData("http://garage.test/", null)]
    [InlineData(null, null)]
    public void TheButton_OpensTheApprovalPage_OrTheTemplateIsNotUsed(string? prefix, string? expected)
    {
        var template = new MessageTemplate(ApprovalMessageComposer.TemplateKey, "en-US", "Text", 1, "UTILITY")
        {
            Named = true,
            Body = [new("workshop", "Text", 64), new("vehicle", "Text", 64), new("phone", "Text", 64)],
            Buttons = [new(0, "URL", prefix, 64)],
        };

        var content = ApprovalMessageComposer.Compose([template], "Apex Motors", "+919876543210", "MH12AB1234");

        Assert.Equal(expected is null, content is null);
        if (content is { } found)
        {
            var target = new ApprovalMessageTarget("+919000011111", Guid.NewGuid(), found.Template, found.Body)
            {
                ConsentAnswerId = Guid.NewGuid(),
                ConsentAnsweredAt = DateTimeOffset.UtcNow,
            };
            var button = Assert.Single(ApprovalMessageComposer.Message(target, "token", DateTimeOffset.UtcNow).Buttons);
            Assert.Equal(expected, prefix + button.Value);
        }
    }
}
