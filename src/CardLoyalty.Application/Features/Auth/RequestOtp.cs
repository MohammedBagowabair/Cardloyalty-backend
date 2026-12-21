using CardLoyalty.Application.Common.Options;
using CardLoyalty.Domain.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Application.Features.Auth;

public sealed record RequestOtpCommand(string PhoneNumber) : IRequest<RequestOtpResult>;

public sealed record RequestOtpResult(
    string PhoneNumber,
    string MaskedPhoneNumber,
    int ExpiresInSeconds,
    int ResendAfterSeconds,
    bool IsRegistered);

public sealed class RequestOtpValidator : AbstractValidator<RequestOtpCommand>
{
    public RequestOtpValidator()
    {
        RuleFor(x => x.PhoneNumber).NotEmpty().MaximumLength(30);
    }
}

public sealed class RequestOtpHandler : IRequestHandler<RequestOtpCommand, RequestOtpResult>
{
    private readonly IAppDbContext _db;
    private readonly IOtpCodeGenerator _generator;
    private readonly IOtpSender _sender;
    private readonly IPasswordHasher _hasher;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;
    private readonly OtpOptions _options;
    private readonly ILogger<RequestOtpHandler> _logger;

    public RequestOtpHandler(IAppDbContext db, IOtpCodeGenerator generator, IOtpSender sender,
        IPasswordHasher hasher, ICurrentUser currentUser, TimeProvider time,
        IOptions<OtpOptions> options, ILogger<RequestOtpHandler> logger)
    {
        _db = db;
        _generator = generator;
        _sender = sender;
        _hasher = hasher;
        _currentUser = currentUser;
        _time = time;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<RequestOtpResult> Handle(RequestOtpCommand request, CancellationToken ct)
    {
        if (!PhoneNumber.TryNormalize(request.PhoneNumber, out var phone))
            throw new AppException(Errors.InvalidPhone);

        var now = _time.GetUtcNow().UtcDateTime;
        var hourAgo = now.AddHours(-1);

        var recent = await _db.OtpCodes
            .Where(o => o.PhoneNumber == phone && o.Purpose == OtpPurpose.Login && o.CreatedAt > hourAgo)
            .OrderByDescending(o => o.CreatedAt)
            .Select(o => o.CreatedAt)
            .ToListAsync(ct);

        if (recent.Count >= _options.MaxRequestsPerHour)
            throw new AppException(Errors.OtpTooManyRequests);

        if (recent.Count > 0)
        {
            var wait = _options.ResendCooldownSeconds - (int)(now - recent[0]).TotalSeconds;
            if (wait > 0)
                throw new AppException(Errors.OtpCooldown, new { retryAfterSeconds = wait });
        }

        // Supersede any still-valid code so only the newest one works.
        var active = await _db.OtpCodes
            .Where(o => o.PhoneNumber == phone && o.Purpose == OtpPurpose.Login && o.ConsumedAt == null && o.ExpiresAt > now)
            .ToListAsync(ct);
        foreach (var old in active)
            old.ConsumedAt = now;

        var code = _generator.Generate();
        _db.OtpCodes.Add(new OtpCode
        {
            PhoneNumber = phone,
            Purpose = OtpPurpose.Login,
            CodeHash = _hasher.Hash(code),
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(_options.LifetimeMinutes),
            RequestIp = _currentUser.IpAddress
        });
        await _db.SaveChangesAsync(ct);

        try
        {
            await _sender.SendAsync(phone, code, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send OTP to {Phone}", PhoneNumber.Mask(phone));
            throw new AppException(Errors.OtpSendFailed);
        }

        var isRegistered = await _db.Users.AnyAsync(u => u.PhoneNumber == phone && u.FullName != "", ct);

        return new RequestOtpResult(
            phone,
            PhoneNumber.Mask(phone),
            _options.LifetimeMinutes * 60,
            _options.ResendCooldownSeconds,
            isRegistered);
    }
}
