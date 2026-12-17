using ErrorOr;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Domain.Entities;

public sealed class WorkshopDocumentSettings
{
    public const int DefaultLinkDays = 30;
    public const int MinLinkDays = 1;
    public const int MaxLinkDays = 60;
    public const bool DefaultDeleteAfterDelivery = true;
    public const int DefaultDeleteAfterDeliveryDays = 7;

    private WorkshopDocumentSettings()
    {
    }

    public Guid WorkshopId { get; private set; }
    public int LinkDefaultDays { get; private set; } = DefaultLinkDays;
    public bool DeleteAfterDeliveryDefault { get; private set; } = DefaultDeleteAfterDelivery;
    public int DeleteAfterDeliveryDays { get; private set; } = DefaultDeleteAfterDeliveryDays;
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>How long an emailed approval link works: 1 to 14 days, 3 by default (stage 5).</summary>
    public int ApprovalLinkDays { get; private set; } = ApprovalRequest.DefaultLinkDays;

    /// <summary>When on, mechanics see no prices and can only price lines through favourites.</summary>
    public bool HidePricesFromMechanics { get; private set; }

    public static WorkshopDocumentSettings Defaults(Guid workshopId, DateTimeOffset now) =>
        new()
        {
            WorkshopId = workshopId,
            LinkDefaultDays = DefaultLinkDays,
            DeleteAfterDeliveryDefault = DefaultDeleteAfterDelivery,
            DeleteAfterDeliveryDays = DefaultDeleteAfterDeliveryDays,
            ApprovalLinkDays = ApprovalRequest.DefaultLinkDays,
            UpdatedAt = now,
        };

    public ErrorOr<Success> UpdateWorkSettings(int approvalLinkDays, bool hidePricesFromMechanics, DateTimeOffset now)
    {
        if (approvalLinkDays is < ApprovalRequest.MinLinkDays or > ApprovalRequest.MaxLinkDays)
        {
            return GarageErrors.DocumentSettings.InvalidApprovalLinkDays;
        }

        ApprovalLinkDays = approvalLinkDays;
        HidePricesFromMechanics = hidePricesFromMechanics;
        UpdatedAt = now;
        return Result.Success;
    }

    public static ErrorOr<WorkshopDocumentSettings> Create(
        Guid workshopId,
        int linkDefaultDays,
        bool deleteAfterDeliveryDefault,
        int deleteAfterDeliveryDays,
        DateTimeOffset now)
    {
        var validation = Validate(linkDefaultDays, deleteAfterDeliveryDays);
        if (validation.IsError)
        {
            return validation.Errors;
        }

        return new WorkshopDocumentSettings
        {
            WorkshopId = workshopId,
            LinkDefaultDays = linkDefaultDays,
            DeleteAfterDeliveryDefault = deleteAfterDeliveryDefault,
            DeleteAfterDeliveryDays = deleteAfterDeliveryDays,
            UpdatedAt = now,
        };
    }

    public ErrorOr<Success> Update(
        int linkDefaultDays,
        bool deleteAfterDeliveryDefault,
        int deleteAfterDeliveryDays,
        DateTimeOffset now)
    {
        var validation = Validate(linkDefaultDays, deleteAfterDeliveryDays);
        if (validation.IsError)
        {
            return validation.Errors;
        }

        LinkDefaultDays = linkDefaultDays;
        DeleteAfterDeliveryDefault = deleteAfterDeliveryDefault;
        DeleteAfterDeliveryDays = deleteAfterDeliveryDays;
        UpdatedAt = now;
        return Result.Success;
    }

    private static ErrorOr<Success> Validate(int linkDefaultDays, int deleteAfterDeliveryDays)
    {
        if (linkDefaultDays is < MinLinkDays or > MaxLinkDays)
        {
            return GarageErrors.DocumentSettings.InvalidLinkDefaultDays;
        }

        if (deleteAfterDeliveryDays is < MinLinkDays or > MaxLinkDays)
        {
            return GarageErrors.DocumentSettings.InvalidDeleteAfterDeliveryDays;
        }

        return Result.Success;
    }
}
