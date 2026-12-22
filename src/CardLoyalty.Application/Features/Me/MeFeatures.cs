using CardLoyalty.Application.Common.Options;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Application.Features.Me;

// ── GET /api/me ─────────────────────────────────────────────────────────────

public sealed record GetMeQuery : IRequest<UserDto>;

public sealed class GetMeHandler : IRequestHandler<GetMeQuery, UserDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetMeHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public Task<UserDto> Handle(GetMeQuery request, CancellationToken ct) =>
        ContractQueries.UserAsync(_db, _currentUser.RequireUserId(), ct);
}

// ── PUT /api/me ─────────────────────────────────────────────────────────────

public sealed record UpdateProfileCommand(string FullName, string? Email, int? CityId, string? PreferredLanguage)
    : IRequest<UserDto>;

public sealed class UpdateProfileValidator : AbstractValidator<UpdateProfileCommand>
{
    public UpdateProfileValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(200).When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.PreferredLanguage).Must(l => l is null or "ar" or "en").WithMessage("Language must be 'ar' or 'en'.");
    }
}

public sealed class UpdateProfileHandler : IRequestHandler<UpdateProfileCommand, UserDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public UpdateProfileHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<UserDto> Handle(UpdateProfileCommand request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var user = await _db.Users.FirstAsync(u => u.Id == userId, ct);

        if (request.CityId is not null &&
            !await _db.Cities.AnyAsync(c => c.Id == request.CityId && c.IsActive, ct))
            throw new AppException(Errors.CityNotFound);

        user.FullName = request.FullName.Trim();
        // Admin emails are login identifiers — only customers may change email freely.
        if (user.PlatformRole == PlatformRole.None && request.Email is not null)
        {
            var email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim().ToLowerInvariant();
            if (email is not null && await _db.Users.AnyAsync(u => u.Email == email && u.Id != userId, ct))
                throw new AppException(Errors.Validation, new Dictionary<string, string[]>
                {
                    ["email"] = ["This email is already used by another account."]
                });
            user.Email = email;
        }
        if (request.CityId is not null)
            user.CityId = request.CityId;
        if (request.PreferredLanguage is not null)
            user.PreferredLanguage = request.PreferredLanguage;

        // Keep the name shown on staff lists in step.
        await _db.SaveChangesAsync(ct);
        return await ContractQueries.UserAsync(_db, userId, ct);
    }
}

// ── POST /api/me/devices ────────────────────────────────────────────────────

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
            _db.DeviceTokens.Add(new DeviceToken { UserId = userId, Token = request.Token, Platform = request.Platform, UpdatedAt = now });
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

// ── GET /api/me/memberships — where the user works ──────────────────────────

public sealed record GetMyMembershipsQuery : IRequest<List<StaffMemberDto>>;

public sealed class GetMyMembershipsHandler : IRequestHandler<GetMyMembershipsQuery, List<StaffMemberDto>>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetMyMembershipsHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<List<StaffMemberDto>> Handle(GetMyMembershipsQuery request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var members = await _db.BusinessMembers.AsNoTracking().Include(m => m.User)
            .Where(m => m.UserId == userId && m.IsActive)
            .OrderBy(m => m.Id)
            .ToListAsync(ct);
        return members.Select(ContractMapping.ToStaffDto).ToList();
    }
}

// ── GET /api/me/businesses — businesses the user owns ───────────────────────

public sealed record GetMyBusinessesQuery : IRequest<List<BusinessDto>>;

public sealed class GetMyBusinessesHandler : IRequestHandler<GetMyBusinessesQuery, List<BusinessDto>>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetMyBusinessesHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<List<BusinessDto>> Handle(GetMyBusinessesQuery request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var list = await ContractQueries.Businesses(_db)
            .Where(b => b.Members.Any(m => m.UserId == userId && m.Role == BusinessRole.Owner && m.IsActive))
            .OrderBy(b => b.Id)
            .ToListAsync(ct);
        return list.Select(ContractMapping.ToBusinessDto).ToList();
    }
}

// ── GET /api/me/activity/today — the cashier's own transactions today ───────

public sealed record GetMyTodayActivityQuery : IRequest<List<ActivityEntryDto>>;

public sealed class GetMyTodayActivityHandler : IRequestHandler<GetMyTodayActivityQuery, List<ActivityEntryDto>>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;
    private readonly LoyaltyOptions _options;

    public GetMyTodayActivityHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider time, IOptions<LoyaltyOptions> options)
    {
        _db = db;
        _currentUser = currentUser;
        _time = time;
        _options = options.Value;
    }

    public async Task<List<ActivityEntryDto>> Handle(GetMyTodayActivityQuery request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var today = LocalDay.StartUtc(_time.GetUtcNow().UtcDateTime, _options.UtcOffsetHours);

        var rows = await _db.StampTransactions.AsNoTracking()
            .Where(t => t.PerformedByUserId == userId && t.Type != StampTransactionType.Reversal && t.CreatedAt >= today)
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .Select(t => new { Tx = t, CustomerName = t.Customer.FullName, ProgramName = t.Card.Program.Name })
            .Take(500)
            .ToListAsync(ct);

        return rows.Select(r => new ActivityEntryDto(ContractMapping.ToTransactionDto(r.Tx), r.CustomerName, r.ProgramName)).ToList();
    }
}

// ── GET /api/me/transactions — the customer's own history ───────────────────

public sealed record GetMyTransactionsQuery(StampTransactionType? Type, DateTime? From, DateTime? To, int Offset = 0, int Limit = 50)
    : IRequest<PagedResultDto<TransactionDto>>;

public sealed class GetMyTransactionsHandler : IRequestHandler<GetMyTransactionsQuery, PagedResultDto<TransactionDto>>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetMyTransactionsHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<PagedResultDto<TransactionDto>> Handle(GetMyTransactionsQuery request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var q = _db.StampTransactions.AsNoTracking().Where(t => t.CustomerId == userId);
        return await TransactionPaging.PageAsync(q, request.Type, request.From, request.To, request.Offset, request.Limit, ct);
    }
}

public static class TransactionPaging
{
    public static async Task<PagedResultDto<TransactionDto>> PageAsync(IQueryable<StampTransaction> q,
        StampTransactionType? type, DateTime? from, DateTime? to, int offset, int limit, CancellationToken ct)
    {
        if (type is not null) q = q.Where(t => t.Type == type);
        if (from is not null) q = q.Where(t => t.CreatedAt >= from);
        if (to is not null) q = q.Where(t => t.CreatedAt < to);
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, 200);

        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .Skip(offset).Take(limit).ToListAsync(ct);
        return new PagedResultDto<TransactionDto>(items.Select(ContractMapping.ToTransactionDto).ToList(), total);
    }
}
