using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using CardLoyalty.Application.Common.Abstractions;
using CardLoyalty.Application.Common.Options;
using CardLoyalty.Domain.Entities;
using CardLoyalty.Domain.Enums;
using CardLoyalty.Domain.Exceptions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CardLoyalty.Infrastructure.Security;

public sealed class JwtTokenService : IJwtTokenService
{
    public const string RoleClaim = "role";

    private readonly JwtOptions _options;
    private readonly TimeProvider _time;
    private readonly SigningCredentials _credentials;

    public JwtTokenService(IOptions<JwtOptions> options, TimeProvider time)
    {
        _options = options.Value;
        _time = time;
        _credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.Secret)),
            SecurityAlgorithms.HmacSha256);
    }

    public int RefreshTokenLifetimeDays => _options.RefreshTokenDays;

    public AccessToken CreateAccessToken(User user)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(_options.AccessTokenMinutes);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new("name", user.FullName),
            new("phone", user.PhoneNumber)
        };
        if (user.PlatformRole != PlatformRole.None)
            claims.Add(new Claim(RoleClaim, user.PlatformRole.ToString()));

        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            SigningCredentials = _credentials
        };

        var token = new JsonWebTokenHandler().CreateToken(descriptor);
        return new AccessToken(token, expires);
    }

    public string GenerateRefreshToken() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(48));

    public string HashToken(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
}

public sealed class BCryptPasswordHasher : IPasswordHasher
{
    public string Hash(string value) => BCrypt.Net.BCrypt.HashPassword(value, workFactor: 11);

    public bool Verify(string value, string hash)
    {
        try
        {
            return BCrypt.Net.BCrypt.Verify(value, hash);
        }
        catch (Exception)
        {
            // Malformed hash — treat as mismatch, never as a server error.
            return false;
        }
    }
}

public sealed class RandomOtpCodeGenerator : IOtpCodeGenerator
{
    public string Generate() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
}

/// <summary>Test servers only — wired when Otp:UseFixedCode is true and the environment is not Production.</summary>
public sealed class FixedOtpCodeGenerator : IOtpCodeGenerator
{
    private readonly string _code;
    public FixedOtpCodeGenerator(string code) => _code = code;
    public string Generate() => _code;
}

/// <summary>
/// Customer QR token: "CL1.{userId}.{expiryUnix}.{nonce}.{signature}".
/// HMAC-SHA256 signed, valid for ~90 seconds, so screenshots and shared images are useless.
/// </summary>
public sealed class QrTokenService : IQrTokenService
{
    private const string Prefix = "CL1";
    private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(5);

    private readonly QrOptions _options;
    private readonly TimeProvider _time;
    private readonly byte[] _key;

    public QrTokenService(IOptions<QrOptions> options, TimeProvider time)
    {
        _options = options.Value;
        _time = time;
        _key = Encoding.UTF8.GetBytes(_options.Secret);
    }

    public QrTokenIssue Issue(int userId)
    {
        var now = _time.GetUtcNow();
        var expires = now.AddSeconds(_options.LifetimeSeconds);
        var nonce = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(12));
        var payload = $"{Prefix}.{userId}.{expires.ToUnixTimeSeconds()}.{nonce}";
        var token = $"{payload}.{Sign(payload)}";
        return new QrTokenIssue(token, expires.UtcDateTime, _options.LifetimeSeconds);
    }

    public QrTokenPayload Validate(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new AppException(Errors.QrInvalid);

        var parts = token.Trim().Split('.');
        if (parts.Length != 5 || parts[0] != Prefix ||
            !int.TryParse(parts[1], out var userId) || userId <= 0 ||
            !long.TryParse(parts[2], out var expUnix) ||
            parts[3].Length is < 8 or > 32)
            throw new AppException(Errors.QrInvalid);

        var payload = string.Join('.', parts, 0, 4);
        var expected = Encoding.ASCII.GetBytes(Sign(payload));
        var actual = Encoding.ASCII.GetBytes(parts[4]);
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
            throw new AppException(Errors.QrInvalid);

        var expires = DateTimeOffset.FromUnixTimeSeconds(expUnix);
        if (expires + ClockSkew < _time.GetUtcNow())
            throw new AppException(Errors.QrExpired);

        return new QrTokenPayload(userId, expires.UtcDateTime, parts[3]);
    }

    private string Sign(string payload)
    {
        var mac = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(payload));
        // 128-bit truncated MAC keeps the QR small while staying unforgeable.
        return WebEncoders.Base64UrlEncode(mac, 0, 16);
    }
}
