using Microsoft.EntityFrameworkCore;
using CardLoyalty.Domain.Enums;
using CardLoyalty.Application.Common.Abstractions;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using CardLoyalty.Application.Common.Options;
using CardLoyalty.Domain.Exceptions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;

namespace CardLoyalty.Api.Infrastructure;

public static class Policies
{
    /// <summary>Admin or Support — read access to the admin panel and business approvals.</summary>
    public const string PlatformStaff = "PlatformStaff";
    /// <summary>Admin only — destructive / configuration actions.</summary>
    public const string PlatformAdmin = "PlatformAdmin";
}

public static class RateLimits
{
    public const string Otp = "otp";
    public const string Auth = "auth";
    public const string Scanner = "scanner";
    public const string Public = "public";
}

public static class ServiceExtensions
{
    public static IServiceCollection AddJwtAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var jwt = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
        if (string.IsNullOrWhiteSpace(jwt.Secret) || jwt.Secret.Length < 32)
            throw new InvalidOperationException(
                "Jwt:Secret must be configured (≥ 32 chars) in appsettings.Local.json, user-secrets or environment variables.");

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Secret)),
                    ClockSkew = TimeSpan.FromMinutes(1),
                    NameClaimType = JwtRegisteredClaimNames.Sub,
                    RoleClaimType = "role"
                };
                options.Events = new JwtBearerEvents
                {
                    // Blocking a user or changing their platform role takes effect on the very next
                    // request instead of when the access token expires (up to 30 minutes later).
                    OnTokenValidated = async context =>
                    {
                        var sub = context.Principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
                        if (!int.TryParse(sub, out var userId))
                        {
                            context.Fail("Invalid subject.");
                            return;
                        }
                        var db = context.HttpContext.RequestServices.GetRequiredService<IAppDbContext>();
                        var user = await db.Users.AsNoTracking()
                            .Where(u => u.Id == userId)
                            .Select(u => new { u.IsActive, u.PlatformRole })
                            .FirstOrDefaultAsync(context.HttpContext.RequestAborted);
                        var tokenRole = context.Principal!.FindFirst("role")?.Value ?? nameof(PlatformRole.None);
                        if (user is null || !user.IsActive || user.PlatformRole.ToString() != tokenRole)
                            context.Fail("Account disabled or role changed.");
                    },
                    // Always answer 401/403 with the standard envelope.
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        await WriteErrorAsync(context.HttpContext, Errors.Unauthorized);
                    },
                    OnForbidden = context => WriteErrorAsync(context.HttpContext, Errors.Forbidden)
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.PlatformStaff, p => p.RequireAuthenticatedUser().RequireRole("Admin", "Support"))
            .AddPolicy(Policies.PlatformAdmin, p => p.RequireAuthenticatedUser().RequireRole("Admin"));

        return services;
    }

    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.OnRejected = async (context, _) =>
                await WriteErrorAsync(context.HttpContext,
                    new AppError(1429, 429, "Too many requests. Slow down.", "طلبات كثيرة، حاول بعد قليل."));

            // Per address. Customers at one counter usually share the shop's Wi-Fi address, so this is
            // set for a busy shop; each phone number has its own limits in RequestOtp (60 s apart, 5 an hour).
            options.AddPolicy(RateLimits.Otp, ctx => Fixed(ByIp(ctx), 30, TimeSpan.FromMinutes(1)));
            options.AddPolicy(RateLimits.Auth, ctx => Fixed(ByIp(ctx), 60, TimeSpan.FromMinutes(1)));
            options.AddPolicy(RateLimits.Scanner, ctx => Fixed(ByUserOrIp(ctx), 60, TimeSpan.FromMinutes(1)));
            // Guests browse without an account, one request per shop, and many phones share one address.
            options.AddPolicy(RateLimits.Public, ctx => Fixed(ByIp(ctx), 600, TimeSpan.FromMinutes(1)));
        });
        return services;
    }

    public static IServiceCollection AddSwaggerWithJwt(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "CardLoyalty API",
                Version = "v1",
                Description = "Digital stamp-card loyalty platform — customer, business and admin APIs."
            });
            options.CustomSchemaIds(t => t.FullName?.Replace('+', '.'));
            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Name = "Authorization",
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                In = ParameterLocation.Header
            });
            options.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                {
                    new OpenApiSecurityScheme
                    {
                        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
                    },
                    Array.Empty<string>()
                }
            });
        });
        return services;
    }

    private static RateLimitPartition<string> Fixed(string key, int permits, TimeSpan window) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = window,
            QueueLimit = 0
        });

    private static string ByIp(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static string ByUserOrIp(HttpContext ctx) =>
        ctx.User.FindFirstValue(JwtRegisteredClaimNames.Sub) is { } sub ? "u:" + sub : "ip:" + ByIp(ctx);

    private static Task WriteErrorAsync(HttpContext http, AppError error)
    {
        if (http.Response.HasStarted)
            return Task.CompletedTask;
        var english = http.Request.Headers.AcceptLanguage.ToString().StartsWith("en", StringComparison.OrdinalIgnoreCase);
        http.Response.StatusCode = error.HttpStatus;
        return http.Response.WriteAsJsonAsync(
            new ApiResultModel<object>(error.Code, english ? error.MessageEn : error.MessageAr));
    }
}
