using CardLoyalty.Application.Features.Auth;

namespace CardLoyalty.Api.Controllers;

/// <summary>Phone + OTP sign-in for the mobile app, email + password for the admin panel.</summary>
[Route("api/auth")]
[AllowAnonymous]
public sealed class AuthController : ApiControllerBase
{
    public AuthController(IMediator mediator) : base(mediator) { }

    /// <summary>Step 1: send a 6-digit code by SMS/WhatsApp.</summary>
    [HttpPost("otp/request")]
    [EnableRateLimiting(RateLimits.Otp)]
    public Task<ApiResultModel<RequestOtpResult>> RequestOtp(RequestOtpCommand command) => Send(command);

    /// <summary>Step 2: verify the code. Creates the account on first login (send fullName).</summary>
    [HttpPost("otp/verify")]
    [EnableRateLimiting(RateLimits.Auth)]
    public Task<ApiResultModel<AuthResult>> VerifyOtp(VerifyOtpCommand command) => Send(command);

    [HttpPost("admin/login")]
    [EnableRateLimiting(RateLimits.Auth)]
    public Task<ApiResultModel<AuthResult>> AdminLogin(AdminLoginCommand command) => Send(command);

    /// <summary>Rotates the refresh token. Store the new one; the old one stops working.</summary>
    [HttpPost("refresh")]
    [EnableRateLimiting(RateLimits.Auth)]
    public Task<ApiResultModel<AuthResult>> Refresh(RefreshSessionCommand command) => Send(command);

    [HttpPost("logout")]
    public Task<ApiResultModel<bool>> Logout(LogoutCommand command) => Send(command);
}
