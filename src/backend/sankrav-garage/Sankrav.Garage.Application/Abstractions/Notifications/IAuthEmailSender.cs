using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Abstractions.Notifications;

public sealed record VerificationEmailMessage(
    string RecipientEmail,
    string DisplayName,
    string Code,
    DateTimeOffset ExpiresAt)
{
    public override string ToString() => nameof(VerificationEmailMessage);
}

public sealed record PasswordResetEmailMessage(
    string RecipientEmail,
    string DisplayName,
    string Code,
    DateTimeOffset ExpiresAt)
{
    public override string ToString() => nameof(PasswordResetEmailMessage);
}

public sealed record StaffInvitationEmailMessage(
    string RecipientEmail,
    string WorkshopName,
    string InvitedByName,
    WorkshopRole Role,
    string InvitationToken,
    DateTimeOffset ExpiresAt)
{
    public override string ToString() => nameof(StaffInvitationEmailMessage);
}

public sealed record DocumentAccessCodeEmailMessage(
    string RecipientEmail,
    string WorkshopName,
    string AccessCode,
    DateTimeOffset LinkEndsAt,
    string TimeZone,
    string Language)
{
    public override string ToString() => nameof(DocumentAccessCodeEmailMessage);
}

/// <summary>The approval request email. It names the garage, vehicle, estimated total and link end, never the job card number.</summary>
public sealed record ApprovalRequestEmailMessage(
    string RecipientEmail,
    string WorkshopName,
    string VehicleRegistration,
    long EstimatedTotalPaise,
    string ApprovalUrl,
    DateTimeOffset LinkEndsAt,
    string TimeZone,
    string Language)
{
    public override string ToString() => nameof(ApprovalRequestEmailMessage);
}

/// <summary>Tells the staff member who sent a request how the customer answered. No customer email or phone.</summary>
public sealed record ApprovalDecisionEmailMessage(
    string RecipientEmail,
    string WorkshopName,
    string JobNumber,
    int EstimateVersion,
    int ApprovedCount,
    int ItemCount,
    string CustomerComment)
{
    public override string ToString() => nameof(ApprovalDecisionEmailMessage);
}

public interface IAuthEmailSender
{
    Task SendEmailVerificationAsync(VerificationEmailMessage message, CancellationToken cancellationToken);
    Task SendPasswordResetAsync(PasswordResetEmailMessage message, CancellationToken cancellationToken);
    Task SendStaffInvitationAsync(StaffInvitationEmailMessage message, CancellationToken cancellationToken);
    Task SendDocumentAccessCodeAsync(DocumentAccessCodeEmailMessage message, CancellationToken cancellationToken);
    Task SendApprovalRequestAsync(ApprovalRequestEmailMessage message, CancellationToken cancellationToken);
    Task SendApprovalDecisionAsync(ApprovalDecisionEmailMessage message, CancellationToken cancellationToken);
}
