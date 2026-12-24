namespace CardLoyalty.Application.Common.Abstractions;

/// <summary>EF Core context as seen by the use-cases. Implemented in Infrastructure.</summary>
public interface IAppDbContext
{
    DbSet<User> Users { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<OtpCode> OtpCodes { get; }
    DbSet<DeviceToken> DeviceTokens { get; }
    DbSet<City> Cities { get; }
    DbSet<Category> Categories { get; }
    DbSet<MediaFile> MediaFiles { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<Business> Businesses { get; }
    DbSet<BusinessMember> BusinessMembers { get; }
    DbSet<SubscriptionPlan> SubscriptionPlans { get; }
    DbSet<BusinessSubscription> BusinessSubscriptions { get; }
    DbSet<LoyaltyProgram> LoyaltyPrograms { get; }
    DbSet<ProgramReward> ProgramRewards { get; }
    DbSet<LoyaltyCard> LoyaltyCards { get; }
    DbSet<StampTransaction> StampTransactions { get; }
    DbSet<Branch> Branches { get; }
    DbSet<VisitSession> VisitSessions { get; }
    DbSet<AdminAuditEntry> AdminAuditEntries { get; }
    DbSet<SupportTicket> SupportTickets { get; }
    DbSet<SupportTicketMessage> SupportTicketMessages { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>The authenticated caller of the current request.</summary>
public interface ICurrentUser
{
    int? UserId { get; }
    bool IsAuthenticated { get; }
    PlatformRole PlatformRole { get; }
    string? IpAddress { get; }
    /// <summary>"ar" (default) or "en", from Accept-Language.</summary>
    string Language { get; }

    /// <summary>Returns the user id or throws 401.</summary>
    int RequireUserId();
}

public sealed record AccessToken(string Token, DateTime ExpiresAt);

public interface IJwtTokenService
{
    AccessToken CreateAccessToken(User user);
    /// <summary>Cryptographically random, URL-safe refresh token.</summary>
    string GenerateRefreshToken();
    /// <summary>SHA-256 hex of a token, used for storage and lookup.</summary>
    string HashToken(string rawToken);
    int RefreshTokenLifetimeDays { get; }
}

public interface IPasswordHasher
{
    string Hash(string value);
    bool Verify(string value, string hash);
}

public interface IOtpCodeGenerator
{
    string Generate();
}

/// <summary>Delivers OTP codes (SMS / WhatsApp). Dev implementation only logs the code.</summary>
public interface IOtpSender
{
    Task SendAsync(string phoneNumber, string code, CancellationToken ct);
}

public sealed record QrTokenIssue(string Token, DateTime ExpiresAt, int LifetimeSeconds);
public sealed record QrTokenPayload(int UserId, DateTime ExpiresAt, string Nonce);

/// <summary>Short-lived, HMAC-signed token the customer shows as a QR code to the cashier.</summary>
public interface IQrTokenService
{
    QrTokenIssue Issue(int userId);
    /// <summary>Validates signature and expiry; throws <see cref="AppException"/> (QrInvalid / QrExpired).</summary>
    QrTokenPayload Validate(string token);
}

public interface IFileStorage
{
    /// <summary>Saves content and returns the relative storage path.</summary>
    Task<string> SaveAsync(Stream content, string folder, string extension, CancellationToken ct);
    Task<Stream?> OpenReadAsync(string storagePath, CancellationToken ct);
    Task DeleteAsync(string storagePath, CancellationToken ct);
}

/// <summary>Mobile push (Firebase Cloud Messaging later). Default implementation is a no-op.</summary>
public interface IPushSender
{
    /// <summary>Sends one push per device; returns the tokens the provider reported as no longer valid.</summary>
    Task<IReadOnlyCollection<string>> SendAsync(IReadOnlyCollection<string> deviceTokens, string title, string body,
        IReadOnlyDictionary<string, string>? data, CancellationToken ct);
}

/// <summary>
/// Adds in-app notifications to the current unit of work; push is sent only after the
/// caller has committed (<see cref="PushPendingAsync"/>), so a failed save never pushes.
/// </summary>
public interface INotificationService
{
    void Add(int userId, NotificationType type, string title, string body, object? data = null);
    Task PushPendingAsync(CancellationToken ct);
}
