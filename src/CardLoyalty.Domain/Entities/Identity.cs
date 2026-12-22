using CardLoyalty.Domain.Common;
using CardLoyalty.Domain.Enums;

namespace CardLoyalty.Domain.Entities;

/// <summary>
/// A person using the platform. Every user can act as a customer; business roles come from
/// <see cref="BusinessMember"/> and admin-panel access from <see cref="PlatformRole"/>.
/// </summary>
public class User : AuditableEntity
{
    public string FullName { get; set; } = string.Empty;
    /// <summary>E.164, unique. Primary login identifier for the mobile app.</summary>
    public string PhoneNumber { get; set; } = string.Empty;
    public string? Email { get; set; }
    /// <summary>Only platform staff log in with a password (admin panel).</summary>
    public string? PasswordHash { get; set; }
    public PlatformRole PlatformRole { get; set; } = PlatformRole.None;
    public bool IsActive { get; set; } = true;
    public DateTime? PhoneVerifiedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public string PreferredLanguage { get; set; } = "ar";
    public int? CityId { get; set; }

    public City? City { get; set; }
    public ICollection<BusinessMember> Memberships { get; set; } = new List<BusinessMember>();
    public ICollection<LoyaltyCard> Cards { get; set; } = new List<LoyaltyCard>();
}

public class RefreshToken : Entity
{
    public int UserId { get; set; }
    /// <summary>SHA-256 hex of the raw token. The raw token is never stored.</summary>
    public string TokenHash { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? ReplacedByTokenHash { get; set; }
    public string? CreatedByIp { get; set; }
    public string? DeviceName { get; set; }

    public User User { get; set; } = null!;

    public bool IsActive(DateTime nowUtc) => RevokedAt is null && ExpiresAt > nowUtc;
}

public class OtpCode : Entity
{
    public string PhoneNumber { get; set; } = string.Empty;
    public OtpPurpose Purpose { get; set; }
    /// <summary>BCrypt hash of the 6-digit code.</summary>
    public string CodeHash { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public int FailedAttempts { get; set; }
    public DateTime? ConsumedAt { get; set; }
    public string? RequestIp { get; set; }
}

public class DeviceToken : Entity
{
    public int UserId { get; set; }
    public string Token { get; set; } = string.Empty;
    public DevicePlatform Platform { get; set; }
    public DateTime UpdatedAt { get; set; }

    public User User { get; set; } = null!;
}

/// <summary>One change made from the admin panel: who, what, on which record, when.</summary>
public class AdminAuditEntry : Entity
{
    public int? ActorUserId { get; set; }
    /// <summary>Short action name, e.g. "ChangeBusinessStatus".</summary>
    public string Action { get; set; } = string.Empty;
    /// <summary>The request as JSON (passwords removed).</summary>
    public string Details { get; set; } = string.Empty;
    public string? IpAddress { get; set; }
    public DateTime CreatedAt { get; set; }

    public User? Actor { get; set; }
}
