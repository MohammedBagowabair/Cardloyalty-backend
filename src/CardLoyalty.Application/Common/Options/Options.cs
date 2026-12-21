namespace CardLoyalty.Application.Common.Options;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";
    public string Secret { get; set; } = string.Empty;
    public string Issuer { get; set; } = "CardLoyalty";
    public string Audience { get; set; } = "CardLoyalty";
    public int AccessTokenMinutes { get; set; } = 30;
    public int RefreshTokenDays { get; set; } = 60;
}

public sealed class OtpOptions
{
    public const string SectionName = "Otp";
    public int LifetimeMinutes { get; set; } = 5;
    public int ResendCooldownSeconds { get; set; } = 60;
    public int MaxRequestsPerHour { get; set; } = 5;
    public int MaxAttempts { get; set; } = 5;
    /// <summary>Development only: every OTP equals <see cref="FixedCode"/>. Ignored outside Development.</summary>
    public bool UseFixedCode { get; set; }
    public string FixedCode { get; set; } = "123456";
}

public sealed class QrOptions
{
    public const string SectionName = "Qr";
    public string Secret { get; set; } = string.Empty;
    public int LifetimeSeconds { get; set; } = 90;
}

public sealed class LoyaltyOptions
{
    public const string SectionName = "Loyalty";
    /// <summary>Local time offset used for "per day" limits. Yemen = UTC+3, no DST.</summary>
    public int UtcOffsetHours { get; set; } = 3;
    /// <summary>A cashier may revoke their own latest stamp within this window.</summary>
    public int CashierRevokeWindowMinutes { get; set; } = 30;
    /// <summary>Owner/manager may revoke the latest stamp on a card within this window.</summary>
    public int ManagerRevokeWindowHours { get; set; } = 72;
}

public sealed class SubscriptionOptions
{
    public const string SectionName = "Subscriptions";
    /// <summary>When false (pilot), businesses can stamp without an active subscription.</summary>
    public bool Enforce { get; set; } = true;
    public int TrialDays { get; set; } = 30;
}

public sealed class FileStorageOptions
{
    public const string SectionName = "FileStorage";
    public string RootPath { get; set; } = "App_Data/uploads";
    public long MaxImageBytes { get; set; } = 2 * 1024 * 1024;
    public string[] AllowedImageExtensions { get; set; } = [".jpg", ".jpeg", ".png", ".webp"];
}
