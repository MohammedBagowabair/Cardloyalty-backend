using CardLoyalty.Domain.Enums;
using CardLoyalty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CardLoyalty.Infrastructure.BackgroundJobs;

/// <summary>
/// Hourly housekeeping: expires overdue rewards, purges old OTP codes and dead refresh tokens.
/// Runs inside the API process (no Docker / external scheduler needed).
/// </summary>
public sealed class MaintenanceService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;
    private readonly ILogger<MaintenanceService> _logger;

    public MaintenanceService(IServiceScopeFactory scopes, TimeProvider time, ILogger<MaintenanceService> logger)
    {
        _scopes = scopes;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the app finish starting (migrations, seeding) first.
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);

        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Maintenance run failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = _time.GetUtcNow().UtcDateTime;

        var expired = 0;
        while (true)
        {
            var batch = await db.CustomerRewards
                .Where(r => r.Status == RewardStatus.Available && r.ExpiresAt != null && r.ExpiresAt <= now)
                .OrderBy(r => r.Id)
                .Take(500)
                .ToListAsync(ct);
            if (batch.Count == 0)
                break;

            foreach (var r in batch)
                if (r.TryExpire(now))
                    expired++;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        var otpCutoff = now.AddDays(-2);
        var otps = await db.OtpCodes.Where(o => o.CreatedAt < otpCutoff).ExecuteDeleteAsync(ct);

        var tokenCutoff = now.AddDays(-30);
        var tokens = await db.RefreshTokens
            .Where(t => t.ExpiresAt < tokenCutoff || (t.RevokedAt != null && t.RevokedAt < tokenCutoff))
            .ExecuteDeleteAsync(ct);

        if (expired + otps + tokens > 0)
            _logger.LogInformation("Maintenance: expired {Rewards} rewards, purged {Otps} OTPs and {Tokens} refresh tokens",
                expired, otps, tokens);
    }
}
