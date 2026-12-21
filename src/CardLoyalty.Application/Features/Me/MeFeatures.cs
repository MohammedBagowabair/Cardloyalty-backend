using CardLoyalty.Application.Features.Auth;

namespace CardLoyalty.Application.Features.Me;

// ── GET /api/me ─────────────────────────────────────────────────────────────

public sealed record GetMeQuery : IRequest<MeDto>;

public sealed class GetMeHandler : IRequestHandler<GetMeQuery, MeDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetMeHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public Task<MeDto> Handle(GetMeQuery request, CancellationToken ct) =>
        MeBuilder.BuildAsync(_db, _currentUser.RequireUserId(), ct);
}

// ── PUT /api/me ─────────────────────────────────────────────────────────────

public sealed record UpdateProfileCommand(string FullName, string? Email, int? CityId, string? PreferredLanguage)
    : IRequest<MeDto>;

public sealed class UpdateProfileValidator : AbstractValidator<UpdateProfileCommand>
{
    public UpdateProfileValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(200).When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.PreferredLanguage).Must(l => l is null or "ar" or "en").WithMessage("Language must be 'ar' or 'en'.");
    }
}

public sealed class UpdateProfileHandler : IRequestHandler<UpdateProfileCommand, MeDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public UpdateProfileHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<MeDto> Handle(UpdateProfileCommand request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var user = await _db.Users.FirstAsync(u => u.Id == userId, ct);

        if (request.CityId is not null &&
            !await _db.Cities.AnyAsync(c => c.Id == request.CityId && c.IsActive, ct))
            throw new AppException(Errors.CityNotFound);

        user.FullName = request.FullName.Trim();
        // Admin emails are login identifiers — only customers may change email freely.
        if (user.PlatformRole == PlatformRole.None)
            user.Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim().ToLowerInvariant();
        user.CityId = request.CityId;
        if (request.PreferredLanguage is not null)
            user.PreferredLanguage = request.PreferredLanguage;

        await _db.SaveChangesAsync(ct);
        return await MeBuilder.BuildAsync(_db, userId, ct);
    }
}

// ── POST /api/me/devices (push token) ───────────────────────────────────────

public sealed record RegisterDeviceCommand(string Token, DevicePlatform Platform) : IRequest<bool>;

public sealed class RegisterDeviceValidator : AbstractValidator<RegisterDeviceCommand>
{
    public RegisterDeviceValidator()
    {
        RuleFor(x => x.Token).NotEmpty().MaximumLength(500);
        RuleFor(x => x.Platform).IsInEnum();
    }
}

public sealed class RegisterDeviceHandler : IRequestHandler<RegisterDeviceCommand, bool>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;

    public RegisterDeviceHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider time)
    {
        _db = db;
        _currentUser = currentUser;
        _time = time;
    }

    public async Task<bool> Handle(RegisterDeviceCommand request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var now = _time.GetUtcNow().UtcDateTime;

        // A device token belongs to whoever signed in last on that phone.
        var existing = await _db.DeviceTokens.FirstOrDefaultAsync(d => d.Token == request.Token, ct);
        if (existing is null)
        {
            _db.DeviceTokens.Add(new DeviceToken
            {
                UserId = userId,
                Token = request.Token,
                Platform = request.Platform,
                UpdatedAt = now
            });
        }
        else
        {
            existing.UserId = userId;
            existing.Platform = request.Platform;
            existing.UpdatedAt = now;
        }

        await _db.SaveChangesAsync(ct);
        return true;
    }
}

// ── GET /api/me/qr-token ────────────────────────────────────────────────────

/// <summary>Customer's rotating QR. The app refreshes it shortly before <c>ExpiresAt</c>.</summary>
public sealed record GetQrTokenQuery : IRequest<QrTokenIssue>;

public sealed class GetQrTokenHandler : IRequestHandler<GetQrTokenQuery, QrTokenIssue>
{
    private readonly IQrTokenService _qr;
    private readonly ICurrentUser _currentUser;

    public GetQrTokenHandler(IQrTokenService qr, ICurrentUser currentUser)
    {
        _qr = qr;
        _currentUser = currentUser;
    }

    public Task<QrTokenIssue> Handle(GetQrTokenQuery request, CancellationToken ct) =>
        Task.FromResult(_qr.Issue(_currentUser.RequireUserId()));
}
