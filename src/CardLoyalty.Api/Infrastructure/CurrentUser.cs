using System.Security.Claims;
using CardLoyalty.Domain.Exceptions;
using Microsoft.IdentityModel.JsonWebTokens;

namespace CardLoyalty.Api.Infrastructure;

public sealed class CurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _accessor;

    public CurrentUser(IHttpContextAccessor accessor) => _accessor = accessor;

    private ClaimsPrincipal? Principal => _accessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public int? UserId =>
        int.TryParse(Principal?.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id) ? id : null;

    public PlatformRole PlatformRole =>
        Enum.TryParse<PlatformRole>(Principal?.FindFirstValue("role"), out var role) ? role : PlatformRole.None;

    public string? IpAddress => _accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    public string Language
    {
        get
        {
            var header = _accessor.HttpContext?.Request.Headers.AcceptLanguage.ToString();
            return header is not null && header.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "ar";
        }
    }

    public int RequireUserId() => UserId ?? throw new AppException(Errors.Unauthorized);
}
