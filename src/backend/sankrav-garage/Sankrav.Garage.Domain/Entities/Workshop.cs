using ErrorOr;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Entities;

public sealed record WorkshopProfileInput(
    string Name,
    string Phone,
    string Address,
    string? TimeZone = null,
    string? DocumentLanguage = null,
    int? JobAgeingDays = null);

public sealed class Workshop
{
    public const string DefaultTimeZone = "Asia/Kolkata";
    public const string DefaultDocumentLanguage = "en-IN";

    /// <summary>
    /// Proposed default for the manager ageing alert until it is agreed with the pilot garage.
    /// </summary>
    public const int DefaultJobAgeingDays = 7;
    public const int MaxJobAgeingDays = 365;

    private Workshop()
    {
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string Phone { get; private set; } = string.Empty;
    public string Address { get; private set; } = string.Empty;
    public string TimeZone { get; private set; } = DefaultTimeZone;
    public string DocumentLanguage { get; private set; } = DefaultDocumentLanguage;
    public int JobAgeingDays { get; private set; } = DefaultJobAgeingDays;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static ErrorOr<Workshop> Create(Guid id, WorkshopProfileInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        var validation = ValidateProfile(input);
        if (validation.IsError)
        {
            return validation.Errors;
        }

        return new Workshop
        {
            Id = id == Guid.Empty ? Guid.NewGuid() : id,
            Name = input.Name.Trim(),
            Phone = input.Phone.Trim(),
            Address = input.Address.Trim(),
            TimeZone = NormalizeOrDefault(input.TimeZone, DefaultTimeZone),
            DocumentLanguage = NormalizeOrDefault(input.DocumentLanguage, DefaultDocumentLanguage),
            JobAgeingDays = input.JobAgeingDays ?? DefaultJobAgeingDays,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    public ErrorOr<Success> UpdateProfile(WorkshopProfileInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        var validation = ValidateProfile(input);
        if (validation.IsError)
        {
            return validation.Errors;
        }

        Name = input.Name.Trim();
        Phone = input.Phone.Trim();
        Address = input.Address.Trim();
        TimeZone = NormalizeOrDefault(input.TimeZone, TimeZone);
        DocumentLanguage = NormalizeOrDefault(input.DocumentLanguage, DocumentLanguage);
        JobAgeingDays = input.JobAgeingDays ?? JobAgeingDays;
        UpdatedAt = now;
        return Result.Success;
    }

    private static ErrorOr<Success> ValidateProfile(WorkshopProfileInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
        {
            return GarageErrors.Workshop.InvalidName;
        }

        if (string.IsNullOrWhiteSpace(input.Phone))
        {
            return GarageErrors.Workshop.InvalidPhone;
        }

        if (string.IsNullOrWhiteSpace(input.Address))
        {
            return GarageErrors.Workshop.InvalidAddress;
        }

        if (input.JobAgeingDays is < 1 or > MaxJobAgeingDays)
        {
            return GarageErrors.Workshop.InvalidJobAgeingDays;
        }

        return Result.Success;
    }

    private static string NormalizeOrDefault(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
