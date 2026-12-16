namespace Sankrav.Garage.Domain.Entities;

public sealed class StaffUser
{
    public const string UnsetPasswordSentinel = "!UNSET!";

    private StaffUser()
    {
    }

    public Guid Id { get; private set; }
    public string DisplayName { get; private set; } = string.Empty;
    public string? Email { get; private set; }
    public string? EmailNormalized { get; private set; }
    public bool EmailVerified { get; private set; }
    public string? Phone { get; private set; }
    public bool PhoneVerified { get; private set; }
    public string PasswordHash { get; private set; } = string.Empty;
    public long SecurityVersion { get; private set; }
    public bool IsActive { get; private set; }
    public int FailedCodeAttempts { get; private set; }
    public DateTimeOffset? CodeCooldownUntil { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool HasVerifiedContact =>
        (Email is not null && EmailVerified) || (Phone is not null && PhoneVerified);

    public bool IsCodeCooldownActive(DateTimeOffset now) =>
        CodeCooldownUntil is not null && CodeCooldownUntil > now;

    public static string NormalizeEmail(string email)
    {
        ArgumentNullException.ThrowIfNull(email);
        return email.Trim().ToLowerInvariant();
    }

    public static StaffUser CreateWithEmail(
        string displayName,
        string email,
        string passwordHash,
        bool emailVerified,
        DateTimeOffset now,
        string? phone = null)
    {
        ArgumentNullException.ThrowIfNull(displayName);
        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(passwordHash);

        var trimmedEmail = email.Trim();
        var trimmedPhone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();

        return new StaffUser
        {
            Id = Guid.NewGuid(),
            DisplayName = displayName.Trim(),
            Email = trimmedEmail,
            EmailNormalized = NormalizeEmail(trimmedEmail),
            EmailVerified = emailVerified,
            Phone = trimmedPhone,
            PhoneVerified = false,
            PasswordHash = passwordHash,
            SecurityVersion = 1,
            IsActive = true,
            FailedCodeAttempts = 0,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    public void MarkEmailVerified(
        DateTimeOffset now,
        string? passwordHash = null,
        string? displayName = null,
        string? phone = null)
    {
        if (EmailVerified)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(passwordHash))
        {
            PasswordHash = passwordHash;
        }

        if (!string.IsNullOrWhiteSpace(displayName))
        {
            DisplayName = displayName.Trim();
        }

        if (phone is not null)
        {
            Phone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        }

        EmailVerified = true;
        FailedCodeAttempts = 0;
        CodeCooldownUntil = null;
        UpdatedAt = now;
    }

    public bool RecordFailedCodeAttempt(DateTimeOffset now)
    {
        FailedCodeAttempts++;
        UpdatedAt = now;

        if (FailedCodeAttempts < AuthVerificationCode.MaxAttempts
            || FailedCodeAttempts % AuthVerificationCode.MaxAttempts != 0)
        {
            return false;
        }

        var cooldown = FailedCodeAttempts switch
        {
            <= AuthVerificationCode.MaxAttempts => TimeSpan.FromHours(1),
            <= AuthVerificationCode.MaxAttempts * 2 => TimeSpan.FromHours(6),
            _ => TimeSpan.FromHours(24),
        };
        CodeCooldownUntil = now.Add(cooldown);
        return true;
    }

    public void ResetCodeFailures(DateTimeOffset now)
    {
        FailedCodeAttempts = 0;
        CodeCooldownUntil = null;
        UpdatedAt = now;
    }

    public void UpdatePassword(string newPasswordHash, DateTimeOffset now)
    {
        PasswordHash = newPasswordHash;
        SecurityVersion++;
        FailedCodeAttempts = 0;
        CodeCooldownUntil = null;
        UpdatedAt = now;
    }

    public void IncrementSecurityVersion(DateTimeOffset now)
    {
        SecurityVersion++;
        UpdatedAt = now;
    }

    public void Deactivate(DateTimeOffset now)
    {
        IsActive = false;
        SecurityVersion++;
        UpdatedAt = now;
    }
}
