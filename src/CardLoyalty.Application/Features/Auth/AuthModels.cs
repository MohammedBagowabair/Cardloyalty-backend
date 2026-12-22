namespace CardLoyalty.Application.Features.Auth;

public sealed record AuthResult(
    string AccessToken,
    DateTime AccessTokenExpiresAt,
    string RefreshToken,
    DateTime RefreshTokenExpiresAt,
    bool IsNewUser,
    UserDto User);

public static class FileUrls
{
    public static string? For(int? fileId) => ContractMapping.FileUrl(fileId);
}

/// <summary>Creates access + refresh tokens and stages the refresh token in the unit of work.</summary>
internal static class AuthTokenIssuer
{
    public static (AccessToken Access, string RefreshRaw, DateTime RefreshExpiresAt) Issue(
        IAppDbContext db, IJwtTokenService jwt, User user, DateTime nowUtc, string? ip, string? deviceName)
    {
        var access = jwt.CreateAccessToken(user);
        var raw = jwt.GenerateRefreshToken();
        var expires = nowUtc.AddDays(jwt.RefreshTokenLifetimeDays);

        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id,
            TokenHash = jwt.HashToken(raw),
            CreatedAt = nowUtc,
            ExpiresAt = expires,
            CreatedByIp = ip,
            DeviceName = Truncate(deviceName, 100)
        });

        return (access, raw, expires);
    }

    private static string? Truncate(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];
}
