namespace Sankrav.Garage.Domain.Entities;

public sealed class StaffUser
{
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
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool HasVerifiedContact =>
        (Email is not null && EmailVerified) || (Phone is not null && PhoneVerified);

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
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    public void MarkEmailVerified(DateTimeOffset now)
    {
        if (EmailVerified)
        {
            return;
        }

        EmailVerified = true;
        UpdatedAt = now;
    }

    public void UpdateUnverifiedRegistration(
        string displayName,
        string passwordHash,
        string? phone,
        DateTimeOffset now)
    {
        if (EmailVerified)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(displayName);
        ArgumentNullException.ThrowIfNull(passwordHash);

        DisplayName = displayName.Trim();
        PasswordHash = passwordHash;
        Phone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        UpdatedAt = now;
    }

    public void UpdatePassword(string newPasswordHash, DateTimeOffset now)
    {
        PasswordHash = newPasswordHash;
        SecurityVersion++;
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
