using System.Text.Json.Serialization;

namespace Sankrav.Garage.Api.Errors;

public sealed record PublicFieldError(string Code, string Description);

public sealed record PublicError(
    int Status,
    string Code,
    string Title,
    string TraceId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<PublicFieldError>? Errors = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    object? Current = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<Guid>? LineIds = null)
{
    public string Type => $"https://httpstatuses.com/{Status}";
}
