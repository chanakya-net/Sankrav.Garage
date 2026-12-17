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

public interface IAuthEmailSender
{
    Task SendEmailVerificationAsync(VerificationEmailMessage message, CancellationToken cancellationToken);
    Task SendPasswordResetAsync(PasswordResetEmailMessage message, CancellationToken cancellationToken);
    Task SendStaffInvitationAsync(StaffInvitationEmailMessage message, CancellationToken cancellationToken);
    Task SendDocumentAccessCodeAsync(DocumentAccessCodeEmailMessage message, CancellationToken cancellationToken);
}
