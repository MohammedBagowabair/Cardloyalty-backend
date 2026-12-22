using CardLoyalty.Application.Common.Behaviors;
using CardLoyalty.Application.Common.Options;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Application.Features.Admin;

// ════════════════════════════ Users ════════════════════════════════════════

public sealed record AdminUserDto(
    int Id,
    string FullName,
    string PhoneNumber,
    string? Email,
    PlatformRole PlatformRole,
    bool IsActive,
    int CardsCount,
    int BusinessesCount,
    DateTime CreatedAt,
    DateTime? LastLoginAt);

public sealed record AdminGetUsersQuery(string? Search, PlatformRole? PlatformRole, bool? IsActive, int Page = 1, int PageSize = 20)
    : IRequest<PagedList<AdminUserDto>>;

public sealed class AdminGetUsersHandler : IRequestHandler<AdminGetUsersQuery, PagedList<AdminUserDto>>
{
    private readonly IAppDbContext _db;
    public AdminGetUsersHandler(IAppDbContext db) => _db = db;

    public Task<PagedList<AdminUserDto>> Handle(AdminGetUsersQuery request, CancellationToken ct)
    {
        var q = _db.Users.AsNoTracking();
        if (request.PlatformRole is not null) q = q.Where(u => u.PlatformRole == request.PlatformRole);
        if (request.IsActive is not null) q = q.Where(u => u.IsActive == request.IsActive);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            q = q.Where(u => u.FullName.Contains(term) || u.PhoneNumber.Contains(term) ||
                             (u.Email != null && u.Email.Contains(term)));
        }

        return q.OrderByDescending(u => u.CreatedAt)
            .Select(u => new AdminUserDto(u.Id, u.FullName, u.PhoneNumber, u.Email, u.PlatformRole, u.IsActive,
                u.Cards.Count, u.Memberships.Count(m => m.IsActive), u.CreatedAt, u.LastLoginAt))
            .ToPagedListAsync(request.Page, request.PageSize, ct);
    }
}

/// <summary>Disable/enable an account. Disabling also ends all its sessions.</summary>
public sealed record AdminSetUserActiveCommand(int UserId, bool IsActive) : IRequest<bool>, IAuditedCommand;

public sealed class AdminSetUserActiveHandler : IRequestHandler<AdminSetUserActiveCommand, bool>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;

    public AdminSetUserActiveHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider time)
    {
        _db = db;
        _currentUser = currentUser;
        _time = time;
    }

    public async Task<bool> Handle(AdminSetUserActiveCommand request, CancellationToken ct)
    {
        if (request.UserId == _currentUser.RequireUserId())
            throw new AppException(Errors.Forbidden);

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct)
                   ?? throw new AppException(Errors.NotFound);
        // Support may block customers and shop accounts, never admin-panel users.
        if (user.PlatformRole != PlatformRole.None && _currentUser.PlatformRole != PlatformRole.Admin)
            throw new AppException(Errors.Forbidden);
        user.IsActive = request.IsActive;

        if (!request.IsActive)
        {
            var now = _time.GetUtcNow().UtcDateTime;
            var sessions = await _db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAt == null).ToListAsync(ct);
            foreach (var s in sessions)
                s.RevokedAt = now;
        }

        await _db.SaveChangesAsync(ct);
        return true;
    }
}

/// <summary>Grant/revoke admin-panel access. Password is required when granting a role the first time.</summary>
public sealed record AdminSetPlatformRoleCommand(int UserId, PlatformRole Role, string? Email, string? Password) : IRequest<bool>, IAuditedCommand;

public sealed class AdminSetPlatformRoleValidator : AbstractValidator<AdminSetPlatformRoleCommand>
{
    public AdminSetPlatformRoleValidator()
    {
        RuleFor(x => x.Role).IsInEnum();
        RuleFor(x => x.Email).EmailAddress().MaximumLength(200).When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Password).MinimumLength(10).MaximumLength(200).When(x => !string.IsNullOrEmpty(x.Password));
    }
}

public sealed class AdminSetPlatformRoleHandler : IRequestHandler<AdminSetPlatformRoleCommand, bool>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IPasswordHasher _hasher;

    public AdminSetPlatformRoleHandler(IAppDbContext db, ICurrentUser currentUser, IPasswordHasher hasher)
    {
        _db = db;
        _currentUser = currentUser;
        _hasher = hasher;
    }

    public async Task<bool> Handle(AdminSetPlatformRoleCommand request, CancellationToken ct)
    {
        if (request.UserId == _currentUser.RequireUserId())
            throw new AppException(Errors.Forbidden);

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct)
                   ?? throw new AppException(Errors.NotFound);

        if (request.Role != PlatformRole.None)
        {
            var email = string.IsNullOrWhiteSpace(request.Email) ? user.Email : request.Email.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(email))
                throw new AppException(Errors.Validation, new { email = "Email is required for admin-panel users." });
            if (await _db.Users.AnyAsync(u => u.Email == email && u.Id != user.Id, ct))
                throw new AppException(Errors.Validation, new { email = "Email already in use." });
            if (user.PasswordHash is null && string.IsNullOrEmpty(request.Password))
                throw new AppException(Errors.Validation, new { password = "Password is required." });

            user.Email = email;
            if (!string.IsNullOrEmpty(request.Password))
                user.PasswordHash = _hasher.Hash(request.Password);
        }
        else
        {
            user.PasswordHash = null;
        }

        user.PlatformRole = request.Role;
        await _db.SaveChangesAsync(ct);
        return true;
    }
}

// ════════════════════════════ Dashboard ════════════════════════════════════

public sealed record AdminDashboardDto(
    int TotalUsers,
    int NewUsers7Days,
    int ActiveBusinesses,
    int PendingBusinesses,
    int SuspendedBusinesses,
    int ActivePrograms,
    int StampsToday,
    int Stamps7Days,
    int RewardsRedeemed7Days,
    int SubscriptionsEndingIn7Days,
    decimal RevenueThisMonthYer);

public sealed record AdminGetDashboardQuery : IRequest<AdminDashboardDto>;

public sealed class AdminGetDashboardHandler : IRequestHandler<AdminGetDashboardQuery, AdminDashboardDto>
{
    private readonly IAppDbContext _db;
    private readonly TimeProvider _time;
    private readonly LoyaltyOptions _options;

    public AdminGetDashboardHandler(IAppDbContext db, TimeProvider time, IOptions<LoyaltyOptions> options)
    {
        _db = db;
        _time = time;
        _options = options.Value;
    }

    public async Task<AdminDashboardDto> Handle(AdminGetDashboardQuery request, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var today = LocalDay.StartUtc(now, _options.UtcOffsetHours);
        var from7 = today.AddDays(-6);
        var in7 = now.AddDays(7);
        var localNow = now.AddHours(_options.UtcOffsetHours);
        var monthStart = new DateTime(localNow.Year, localNow.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-_options.UtcOffsetHours);

        var statusCounts = await _db.Businesses.GroupBy(b => b.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, ct);

        var earn = _db.StampTransactions.Where(t => t.Type == StampTransactionType.Stamp && !t.IsReversed);

        return new AdminDashboardDto(
            TotalUsers: await _db.Users.CountAsync(ct),
            NewUsers7Days: await _db.Users.CountAsync(u => u.CreatedAt >= from7, ct),
            ActiveBusinesses: statusCounts.GetValueOrDefault(BusinessStatus.Active),
            PendingBusinesses: statusCounts.GetValueOrDefault(BusinessStatus.PendingApproval),
            SuspendedBusinesses: statusCounts.GetValueOrDefault(BusinessStatus.Suspended),
            ActivePrograms: await _db.LoyaltyPrograms.CountAsync(p => p.Status == ProgramStatus.Active, ct),
            StampsToday: await earn.Where(t => t.CreatedAt >= today).SumAsync(t => (int?)t.Count, ct) ?? 0,
            Stamps7Days: await earn.Where(t => t.CreatedAt >= from7).SumAsync(t => (int?)t.Count, ct) ?? 0,
            RewardsRedeemed7Days: await _db.StampTransactions.CountAsync(t => t.Type == StampTransactionType.Redemption && t.CreatedAt >= from7, ct),
            SubscriptionsEndingIn7Days: await _db.BusinessSubscriptions.CountAsync(
                s => s.Status != SubscriptionStatus.Cancelled && s.EndsAt > now && s.EndsAt <= in7, ct),
            RevenueThisMonthYer: await _db.BusinessSubscriptions
                .Where(s => s.CreatedAt >= monthStart && s.Status != SubscriptionStatus.Cancelled)
                .SumAsync(s => (decimal?)s.AmountPaidYer, ct) ?? 0m);
    }
}
