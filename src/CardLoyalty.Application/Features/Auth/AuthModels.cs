namespace CardLoyalty.Application.Features.Auth;

public sealed record MembershipDto(
    int BusinessId,
    string BusinessName,
    BusinessRole Role,
    BusinessStatus BusinessStatus,
    string? LogoUrl);

public sealed record MeDto(
    int Id,
    string FullName,
    string PhoneNumber,
    string? Email,
    PlatformRole PlatformRole,
    string PreferredLanguage,
    int? CityId,
    bool IsProfileComplete,
    IReadOnlyList<MembershipDto> Memberships);

public sealed record AuthResult(
    string AccessToken,
    DateTime AccessTokenExpiresAt,
    string RefreshToken,
    DateTime RefreshTokenExpiresAt,
    bool IsNewUser,
    MeDto User);

public static class FileUrls
{
    public static string? For(int? fileId) => fileId is null ? null : $"/api/files/{fileId}";
}

/// <summary>Loads the "me" profile with business memberships (used after login and by GET /api/me).</summary>
internal static class MeBuilder
{
    public static async Task<MeDto> BuildAsync(IAppDbContext db, int userId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct)
                   ?? throw new AppException(Errors.Unauthorized);

        var memberships = await db.BusinessMembers.AsNoTracking()
            .Where(m => m.UserId == userId && m.IsActive)
            .OrderBy(m => m.Role).ThenBy(m => m.Business.Name)
            .Select(m => new MembershipDto(
                m.BusinessId,
                m.Business.Name,
                m.Role,
                m.Business.Status,
                m.Business.LogoFileId == null ? null : "/api/files/" + m.Business.LogoFileId))
            .ToListAsync(ct);

        return new MeDto(
            user.Id,
            user.FullName,
            user.PhoneNumber,
            user.Email,
            user.PlatformRole,
            user.PreferredLanguage,
            user.CityId,
            !string.IsNullOrWhiteSpace(user.FullName),
            memberships);
    }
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
