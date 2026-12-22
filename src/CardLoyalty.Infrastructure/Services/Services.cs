using System.Text.Json;
using CardLoyalty.Application.Common.Abstractions;
using CardLoyalty.Application.Common.Options;
using CardLoyalty.Domain.Common;
using CardLoyalty.Domain.Entities;
using CardLoyalty.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Infrastructure.Services;

/// <summary>
/// Development OTP "sender": writes the code to the log. Replace with an SMS / WhatsApp
/// provider (see docs/ROADMAP.md) by implementing <see cref="IOtpSender"/>.
/// </summary>
public sealed class LoggingOtpSender : IOtpSender
{
    private readonly ILogger<LoggingOtpSender> _logger;
    private readonly IHostEnvironment _env;

    public LoggingOtpSender(ILogger<LoggingOtpSender> logger, IHostEnvironment env)
    {
        _logger = logger;
        _env = env;
    }

    public Task SendAsync(string phoneNumber, string code, CancellationToken ct)
    {
        if (_env.IsDevelopment())
            _logger.LogWarning("DEV OTP for {Phone}: {Code}", phoneNumber, code);
        else
            _logger.LogWarning("OTP requested for {Phone} but no SMS/WhatsApp provider is configured.",
                PhoneNumber.Mask(phoneNumber));
        return Task.CompletedTask;
    }
}

public sealed class NullPushSender : IPushSender
{
    public Task<IReadOnlyCollection<string>> SendAsync(IReadOnlyCollection<string> deviceTokens, string title, string body,
        IReadOnlyDictionary<string, string>? data, CancellationToken ct) =>
        Task.FromResult<IReadOnlyCollection<string>>([]);
}

public sealed class NotificationService : INotificationService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IAppDbContext _db;
    private readonly IPushSender _push;
    private readonly TimeProvider _time;
    private readonly ILogger<NotificationService> _logger;
    private readonly List<Notification> _pending = new();

    public NotificationService(IAppDbContext db, IPushSender push, TimeProvider time, ILogger<NotificationService> logger)
    {
        _db = db;
        _push = push;
        _time = time;
        _logger = logger;
    }

    public void Add(int userId, NotificationType type, string title, string body, object? data = null)
    {
        var notification = new Notification
        {
            UserId = userId,
            Type = type,
            Title = title,
            Body = body.Length > 1000 ? body[..1000] : body,
            DataJson = data is null ? null : JsonSerializer.Serialize(data, Json),
            CreatedAt = _time.GetUtcNow().UtcDateTime
        };
        _db.Notifications.Add(notification);
        _pending.Add(notification);
    }

    public async Task PushPendingAsync(CancellationToken ct)
    {
        if (_pending.Count == 0)
            return;

        var batch = _pending.ToList();
        _pending.Clear();

        try
        {
            var userIds = batch.Select(n => n.UserId).Distinct().ToList();
            var tokens = await _db.DeviceTokens.AsNoTracking()
                .Where(d => userIds.Contains(d.UserId))
                .Select(d => new { d.UserId, d.Token })
                .ToListAsync(ct);

            var invalid = new HashSet<string>();
            foreach (var n in batch)
            {
                var userTokens = tokens.Where(t => t.UserId == n.UserId).Select(t => t.Token).ToList();
                if (userTokens.Count == 0)
                    continue;

                var data = new Dictionary<string, string>
                {
                    ["notificationId"] = n.Id.ToString(),
                    ["type"] = n.Type.ToString()
                };
                if (n.DataJson is not null)
                    data["payload"] = n.DataJson;

                foreach (var bad in await _push.SendAsync(userTokens, n.Title, n.Body, data, ct))
                    invalid.Add(bad);
            }

            // Firebase says these apps were uninstalled or the tokens rotated.
            if (invalid.Count > 0)
            {
                var stale = await _db.DeviceTokens.Where(d => invalid.Contains(d.Token)).ToListAsync(ct);
                _db.DeviceTokens.RemoveRange(stale);
                await _db.SaveChangesAsync(ct);
                _logger.LogInformation("Removed {Count} invalid device tokens", stale.Count);
            }
        }
        catch (Exception ex)
        {
            // Push is best-effort; the in-app notification is already saved.
            _logger.LogWarning(ex, "Push delivery failed for {Count} notifications", batch.Count);
        }
    }
}

public sealed class LocalFileStorage : IFileStorage
{
    private readonly string _root;

    public LocalFileStorage(IOptions<FileStorageOptions> options, IHostEnvironment env)
    {
        var configured = options.Value.RootPath;
        _root = Path.GetFullPath(Path.IsPathRooted(configured) ? configured : Path.Combine(env.ContentRootPath, configured));
        Directory.CreateDirectory(_root);
    }

    public async Task<string> SaveAsync(Stream content, string folder, string extension, CancellationToken ct)
    {
        var safeFolder = string.Concat(folder.Where(char.IsLetterOrDigit));
        var safeExt = "." + string.Concat(extension.TrimStart('.').Where(char.IsLetterOrDigit)).ToLowerInvariant();
        var now = DateTime.UtcNow;
        var relative = Path.Combine(safeFolder, now.ToString("yyyy"), now.ToString("MM"), Guid.NewGuid().ToString("N") + safeExt);
        var full = Resolve(relative);

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await using var file = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await content.CopyToAsync(file, ct);

        return relative.Replace('\\', '/');
    }

    public Task<Stream?> OpenReadAsync(string storagePath, CancellationToken ct)
    {
        var full = Resolve(storagePath);
        Stream? stream = File.Exists(full)
            ? new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true)
            : null;
        return Task.FromResult(stream);
    }

    public Task DeleteAsync(string storagePath, CancellationToken ct)
    {
        var full = Resolve(storagePath);
        if (File.Exists(full))
            File.Delete(full);
        return Task.CompletedTask;
    }

    private string Resolve(string relative)
    {
        var full = Path.GetFullPath(Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(_root, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Path escapes storage root.");
        return full;
    }
}
