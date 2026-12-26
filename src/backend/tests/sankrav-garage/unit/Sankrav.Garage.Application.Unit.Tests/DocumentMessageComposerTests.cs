using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Application.Features.Documents.Messages;

namespace Sankrav.Garage.Application.Unit.Tests;

/// <summary>Messages takes the values of the access code template only in exactly the form that it published.</summary>
public sealed class DocumentMessageComposerTests
{
    private const string Purpose = "opening your service intake document";
    private static readonly MessageTemplateField Code = new("1", "Text", 15);

    [Fact]
    public void ATemplateWithAFixedPurpose_GetsOnlyTheCode() =>
        Assert.Equal([new MessageField("1", "123456")], BodyFor(Code));

    [Fact]
    public void ATemplateWithoutAFixedPurpose_AlsoGetsThePurpose() =>
        Assert.Equal([new("1", "123456"), new("2", Purpose)], BodyFor(Code, new MessageTemplateField("2", "Text", 60)));

    [Theory]
    [InlineData("2", "Text", 36, true)]
    [InlineData("2", "Text", 35, false)]
    [InlineData("2", "Currency", 60, false)]
    [InlineData("reference", "Text", 60, false)]
    public void ASecondValueThatGarageCannotFill_MakesTheTemplateUnusable(string name, string type, int limit, bool usable) =>
        Assert.Equal(usable, DocumentMessageComposer.FindCodeTemplate([Template(Code, new(name, type, limit))]) is not null);

    [Fact]
    public void AThirdValueOrATooShortCode_MakesTheTemplateUnusable()
    {
        var purpose = new MessageTemplateField("2", "Text", 60);

        Assert.Null(DocumentMessageComposer.FindCodeTemplate([Template(Code, purpose, new("3", "Text", 60))]));
        Assert.Null(DocumentMessageComposer.FindCodeTemplate([Template(Code with { Limit = 5 }, purpose)]));
        Assert.Null(DocumentMessageComposer.FindCodeTemplate([Template()]));
    }

    private static IReadOnlyList<MessageField> BodyFor(params MessageTemplateField[] fields)
    {
        var template = DocumentMessageComposer.FindCodeTemplate([Template(fields)]);
        Assert.NotNull(template);
        var target = new DocumentMessageTarget("+919876543210", Guid.NewGuid(), template)
        {
            ConsentAnswerId = Guid.NewGuid(),
            ConsentAnsweredAt = DateTimeOffset.UnixEpoch,
        };
        return DocumentMessageComposer.CodeMessage(target, "123456", DateTimeOffset.UnixEpoch).Body;
    }

    private static MessageTemplate Template(params MessageTemplateField[] fields) =>
        new(DocumentMessageComposer.CodeTemplateKey, "en-US", "Text", 1, "AUTHENTICATION") { Body = fields };
}
