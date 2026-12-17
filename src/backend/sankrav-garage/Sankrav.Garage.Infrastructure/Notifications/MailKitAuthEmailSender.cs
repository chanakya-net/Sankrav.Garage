using System.ComponentModel.DataAnnotations;
using System.Globalization;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using Sankrav.Garage.Application.Abstractions.Notifications;
using Sankrav.Garage.Infrastructure.Documents;

namespace Sankrav.Garage.Infrastructure.Notifications;

public sealed class EmailOptions
{
    public const string SectionName = "Email";

    public string Host { get; init; } = string.Empty;

    [Range(1, 65535)]
    public int Port { get; init; } = 587;

    public string Username { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public string FromAddress { get; init; } = "no-reply@garage.sankrav.local";
    public string FromName { get; init; } = "Sankrav Garage";
    public string PublicAppBaseUrl { get; init; } = "http://localhost:4200";
    public bool UseStartTls { get; init; } = true;
}

public sealed partial class MailKitAuthEmailSender(
    IOptions<EmailOptions> options,
    ILogger<MailKitAuthEmailSender> logger) : IAuthEmailSender
{
    private readonly EmailOptions _options = options.Value;

    public Task SendEmailVerificationAsync(VerificationEmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var subject = "Verify your Sankrav Garage email";
        var body = $"Hello {message.DisplayName},\n\n" +
                   $"Your verification code is: {message.Code}\n" +
                   $"This code expires at {message.ExpiresAt:u}.\n\n" +
                   "If you did not request this, you can safely ignore this email.";

        return SendAsync(message.RecipientEmail, subject, body, "email-verification", cancellationToken);
    }

    public Task SendPasswordResetAsync(PasswordResetEmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var subject = "Reset your Sankrav Garage password";
        var body = $"Hello {message.DisplayName},\n\n" +
                   $"Your password reset code is: {message.Code}\n" +
                   $"This code expires at {message.ExpiresAt:u}.\n\n" +
                   "If you did not request a password reset, you can safely ignore this email.";

        return SendAsync(message.RecipientEmail, subject, body, "password-reset", cancellationToken);
    }

    public Task SendStaffInvitationAsync(StaffInvitationEmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var baseUrl = _options.PublicAppBaseUrl.TrimEnd('/');
        var inviteLink = $"{baseUrl}/accept-invitation?token={Uri.EscapeDataString(message.InvitationToken)}";
        var subject = $"You are invited to join {message.WorkshopName} on Sankrav Garage";
        var body = $"Hello,\n\n" +
                   $"{message.InvitedByName} invited you to join {message.WorkshopName} as {message.Role}.\n" +
                   $"Open this link to accept: {inviteLink}\n" +
                   $"This invitation expires at {message.ExpiresAt:u}.";

        return SendAsync(message.RecipientEmail, subject, body, "staff-invitation", cancellationToken);
    }

    public Task SendDocumentAccessCodeAsync(DocumentAccessCodeEmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var strings = DocumentLocalizer.For(message.Language);
        var endsDate = DocumentLocalizer.FormatWorkshopDate(message.LinkEndsAt, message.TimeZone);
        var subject = string.Format(CultureInfo.InvariantCulture, strings.EmailSubjectFormat, message.WorkshopName);
        var codeLine = string.Format(
            CultureInfo.InvariantCulture,
            strings.EmailCodeLineFormat,
            message.WorkshopName,
            message.AccessCode);
        var endsLine = string.Format(CultureInfo.InvariantCulture, strings.EmailEndsLineFormat, endsDate);
        var body = $"{strings.EmailGreeting}\n\n"
                   + $"{codeLine}\n"
                   + $"{endsLine}\n\n"
                   + $"{strings.EmailDoNotShareWarning}";

        var fromName = string.IsNullOrWhiteSpace(message.WorkshopName)
            ? _options.FromName
            : message.WorkshopName.Replace("\r", string.Empty, StringComparison.Ordinal)
                .Replace("\n", string.Empty, StringComparison.Ordinal)
                .Trim();
        return SendAsync(message.RecipientEmail, subject, body, "document-access-code", cancellationToken, fromName);
    }

    public Task SendApprovalRequestAsync(ApprovalRequestEmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var (subject, body) = ComposeApprovalRequest(message);
        var fromName = string.IsNullOrWhiteSpace(message.WorkshopName) ? _options.FromName : SingleLine(message.WorkshopName);
        return SendAsync(message.RecipientEmail, subject, body, "approval-request", cancellationToken, fromName);
    }

    /// <summary>The approval email's subject and body. It names the garage and vehicle, never the job card number.</summary>
    internal static (string Subject, string Body) ComposeApprovalRequest(ApprovalRequestEmailMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var strings = WorkLocalizer.For(message.Language);
        var endsDate = DocumentLocalizer.FormatWorkshopDateTime(message.LinkEndsAt, message.TimeZone);
        var subject = string.Format(
            CultureInfo.InvariantCulture,
            strings.EmailSubjectFormat,
            SingleLine(message.WorkshopName),
            SingleLine(message.VehicleRegistration));
        var body = string.Join(
            "\n",
            string.Format(CultureInfo.InvariantCulture, strings.EmailIntroFormat, message.WorkshopName, message.VehicleRegistration),
            string.Format(CultureInfo.InvariantCulture, strings.EmailTotalFormat, WorkLocalizer.Money(message.EstimatedTotalPaise)),
            string.Empty,
            string.Format(CultureInfo.InvariantCulture, strings.EmailLinkFormat, message.ApprovalUrl),
            string.Format(CultureInfo.InvariantCulture, strings.EmailEndsFormat, endsDate),
            string.Empty,
            strings.EmailIdentityHint,
            strings.EmailSafetyWarning);
        return (subject, body);
    }

    public Task SendApprovalDecisionAsync(ApprovalDecisionEmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var subject = $"Job #{SingleLine(message.JobNumber)}: the customer answered estimate v{message.EstimateVersion}";
        var body = $"The customer answered estimate version {message.EstimateVersion} for job #{message.JobNumber}.\n"
                   + $"Approved {message.ApprovedCount} of {message.ItemCount} items.\n\n"
                   + $"Customer comment: {message.CustomerComment}\n\n"
                   + "Open the job in Sankrav Garage to see each item.";
        return SendAsync(message.RecipientEmail, subject, body, "approval-decision", cancellationToken);
    }

    private static string SingleLine(string value) =>
        value.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal).Trim();

    private async Task SendAsync(
        string recipientEmail,
        string subject,
        string body,
        string templateKind,
        CancellationToken cancellationToken,
        string? fromNameOverride = null)
    {
        if (string.IsNullOrWhiteSpace(_options.Host))
        {
            LogEmailSkippedNoHost(logger, templateKind);
            return;
        }

        using var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(fromNameOverride ?? _options.FromName, _options.FromAddress));
        mime.To.Add(MailboxAddress.Parse(recipientEmail));
        mime.Subject = subject;
        mime.Body = new TextPart("plain") { Text = body };

        using var client = new SmtpClient();
        var secureOption = _options.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto;
        await client.ConnectAsync(_options.Host, _options.Port, secureOption, cancellationToken);
        if (!string.IsNullOrWhiteSpace(_options.Username))
        {
            await client.AuthenticateAsync(_options.Username, _options.Password, cancellationToken);
        }

        await client.SendAsync(mime, cancellationToken);
        await client.DisconnectAsync(quit: true, cancellationToken);
        LogEmailDispatched(logger, templateKind);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Email delivery skipped for {TemplateKind}: SMTP host is not configured.")]
    private static partial void LogEmailSkippedNoHost(ILogger logger, string templateKind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Dispatched {TemplateKind} email successfully.")]
    private static partial void LogEmailDispatched(ILogger logger, string templateKind);
}
