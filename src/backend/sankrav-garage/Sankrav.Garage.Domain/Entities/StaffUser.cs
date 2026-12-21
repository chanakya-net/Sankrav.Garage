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
    public bool CentrallyBlocked { get; private set; }
    public long MinimumRevision { get; private set; }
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

    public static StaffUser FromAccount(string name, string email, DateTimeOffset now)
    {
        var user = new StaffUser { Id = Guid.NewGuid(), SecurityVersion = 1, IsActive = true, CreatedAt = now };
        user.Project(name, email, now);
        return user;
    }

    public static StaffUser ProjectAccount(
        Guid id, long version, string name, string email, string? phone, DateTimeOffset now)
    {
        var user = new StaffUser { Id = id, SecurityVersion = version, Phone = phone, IsActive = true };
        user.Project(name, email, now);
        return user;
    }

    public void Project(string name, string email, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        DisplayName = name.Trim();
        Email = email.Trim();
        EmailNormalized = NormalizeEmail(email);
        EmailVerified = true;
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
