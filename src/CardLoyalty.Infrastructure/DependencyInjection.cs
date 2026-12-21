using CardLoyalty.Application.Common.Abstractions;
using CardLoyalty.Application.Common.Options;
using CardLoyalty.Infrastructure.BackgroundJobs;
using CardLoyalty.Infrastructure.Persistence;
using CardLoyalty.Infrastructure.Security;
using CardLoyalty.Infrastructure.Seeding;
using CardLoyalty.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CardLoyalty.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddOptions<JwtOptions>().Bind(configuration.GetSection(JwtOptions.SectionName))
            .Validate(o => o.Secret.Length >= 32, "Jwt:Secret must be at least 32 characters.")
            .ValidateOnStart();
        services.AddOptions<QrOptions>().Bind(configuration.GetSection(QrOptions.SectionName))
            .Validate(o => o.Secret.Length >= 32, "Qr:Secret must be at least 32 characters.")
            .Validate(o => o.LifetimeSeconds is >= 30 and <= 600, "Qr:LifetimeSeconds must be 30-600.")
            .ValidateOnStart();
        services.Configure<OtpOptions>(configuration.GetSection(OtpOptions.SectionName));
        services.Configure<LoyaltyOptions>(configuration.GetSection(LoyaltyOptions.SectionName));
        services.Configure<SubscriptionOptions>(configuration.GetSection(SubscriptionOptions.SectionName));
        services.Configure<FileStorageOptions>(configuration.GetSection(FileStorageOptions.SectionName));
        services.Configure<SeedOptions>(configuration.GetSection(SeedOptions.SectionName));

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<AuditingInterceptor>();

        services.AddDbContext<AppDbContext>((sp, options) =>
        {
            options.UseSqlServer(
                configuration.GetConnectionString("Database"),
                sql => sql.EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(5), errorNumbersToAdd: null));
            options.AddInterceptors(sp.GetRequiredService<AuditingInterceptor>());
            if (environment.IsDevelopment())
                options.EnableSensitiveDataLogging();
        });
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        services.AddSingleton<IPasswordHasher, BCryptPasswordHasher>();
        services.AddSingleton<IQrTokenService, QrTokenService>();

        var otp = configuration.GetSection(OtpOptions.SectionName).Get<OtpOptions>() ?? new OtpOptions();
        if (environment.IsDevelopment() && otp.UseFixedCode)
            services.AddSingleton<IOtpCodeGenerator>(new FixedOtpCodeGenerator(otp.FixedCode));
        else
            services.AddSingleton<IOtpCodeGenerator, RandomOtpCodeGenerator>();

        services.AddSingleton<IOtpSender, LoggingOtpSender>();
        services.AddSingleton<IPushSender, NullPushSender>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddSingleton<IFileStorage, LocalFileStorage>();

        services.AddScoped<IDatabaseSeeder, DatabaseSeeder>();
        services.AddHostedService<MaintenanceService>();

        return services;
    }
}
