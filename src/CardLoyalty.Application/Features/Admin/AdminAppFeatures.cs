using CardLoyalty.Application.Common.Behaviors;
using CardLoyalty.Application.Common.Options;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Application.Features.Admin;

// Admin endpoints shaped like the Flutter admin app's models (packages/domain/lib/src/models/admin.dart),
// next to the panel-oriented ones in the other Admin files.

public sealed record PlatformStatsDto(
    int BusinessesTotal,
    int BusinessesPending,
    int CustomersTotal,
    int StampsToday,
    int RedemptionsToday,
    IReadOnlyDictionary<string, int> BusinessesByCategory,
    IReadOnlyList<DailyCountDto> DailyStamps);

public sealed record AdminProgramDto(ProgramDto Program, BusinessDto Business, int Members);

public sealed record AdminTransactionDto(
    TransactionDto Transaction,
    string CustomerName,
    string CustomerPhone,
    string BusinessName,
    string ProgramName,
    IReadOnlyList<string> Flags);

// ── GET /api/admin/stats ───────────────────────────────────────────────────

public sealed record AdminGetPlatformStatsQuery : IRequest<PlatformStatsDto>;

public sealed class AdminGetPlatformStatsHandler : IRequestHandler<AdminGetPlatformStatsQuery, PlatformStatsDto>
{
    private readonly IAppDbContext _db;
    private readonly TimeProvider _time;
    private readonly LoyaltyOptions _options;

    public AdminGetPlatformStatsHandler(IAppDbContext db, TimeProvider time, IOptions<LoyaltyOptions> options)
    {
        _db = db;
        _time = time;
        _options = options.Value;
    }

    public async Task<PlatformStatsDto> Handle(AdminGetPlatformStatsQuery request, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var days = ContractQueries.DayStarts(now, _options.UtcOffsetHours, 14);
        var today = days[^1];

        var byCategory = await _db.Businesses.AsNoTracking()
            .Where(b => b.Status == BusinessStatus.Active)
            .GroupBy(b => b.Category.Code)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        var stamps = await _db.StampTransactions.AsNoTracking()
            .Where(t => t.Type == StampTransactionType.Stamp && !t.IsReversed && t.CreatedAt >= days[0])
            .Select(t => new { t.CreatedAt, t.Count })
            .ToListAsync(ct);

        return new PlatformStatsDto(
            BusinessesTotal: await _db.Businesses.CountAsync(ct),
            BusinessesPending: await _db.Businesses.CountAsync(b => b.Status == BusinessStatus.PendingApproval, ct),
            // Customers: people holding a card, plus sign-ups who do not work at a business.
            CustomersTotal: await _db.Users.CountAsync(u => u.PlatformRole == PlatformRole.None &&
                (_db.LoyaltyCards.Any(c => c.CustomerId == u.Id) ||
                 !_db.BusinessMembers.Any(m => m.UserId == u.Id && m.IsActive)), ct),
            StampsToday: stamps.Where(s => s.CreatedAt >= today).Sum(s => s.Count),
            RedemptionsToday: await _db.StampTransactions.CountAsync(
                t => t.Type == StampTransactionType.Redemption && t.CreatedAt >= today, ct),
            BusinessesByCategory: byCategory,
            DailyStamps: ContractQueries.Daily(stamps.Select(s => (s.CreatedAt, s.Count)), days));
    }
}

// ── GET /api/admin/app/businesses ──────────────────────────────────────────

public sealed record AdminSearchBusinessesQuery(string? Search, BusinessStatus? Status, string? Category, int Offset = 0, int Limit = 50)
    : IRequest<PagedResultDto<BusinessDto>>;

public sealed class AdminSearchBusinessesHandler : IRequestHandler<AdminSearchBusinessesQuery, PagedResultDto<BusinessDto>>
{
    private readonly IAppDbContext _db;

    public AdminSearchBusinessesHandler(IAppDbContext db) => _db = db;

    public async Task<PagedResultDto<BusinessDto>> Handle(AdminSearchBusinessesQuery request, CancellationToken ct)
    {
        var q = ContractQueries.Businesses(_db);
        if (request.Status is not null) q = q.Where(b => b.Status == request.Status);
        if (!string.IsNullOrWhiteSpace(request.Category)) q = q.Where(b => b.Category.Code == request.Category);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var s = request.Search.Trim();
            q = q.Where(b => b.Name.Contains(s) || (b.PhoneNumber != null && b.PhoneNumber.Contains(s)));
        }
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(b => b.CreatedAt)
            .Skip(Math.Max(0, request.Offset)).Take(Math.Clamp(request.Limit, 1, 200)).ToListAsync(ct);
        return new PagedResultDto<BusinessDto>(items.Select(ContractMapping.ToBusinessDto).ToList(), total);
    }
}

// ── GET /api/admin/customers, /customers/{id}, /customers/{id}/cards, /team ─

public sealed record AdminSearchCustomersQuery(string? Search, int Offset = 0, int Limit = 50) : IRequest<PagedResultDto<UserDto>>;

public sealed class AdminSearchCustomersHandler : IRequestHandler<AdminSearchCustomersQuery, PagedResultDto<UserDto>>
{
    private readonly IAppDbContext _db;

    public AdminSearchCustomersHandler(IAppDbContext db) => _db = db;

    public async Task<PagedResultDto<UserDto>> Handle(AdminSearchCustomersQuery request, CancellationToken ct)
    {
        // Customers: people holding a card, plus sign-ups who do not work at a business (same rule as the stats).
        var q = _db.Users.AsNoTracking().Where(u => u.PlatformRole == PlatformRole.None &&
            (_db.LoyaltyCards.Any(c => c.CustomerId == u.Id) ||
             !_db.BusinessMembers.Any(m => m.UserId == u.Id && m.IsActive)));
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var s = request.Search.Trim();
            q = q.Where(u => u.FullName.Contains(s) || u.PhoneNumber.Contains(s));
        }
        var total = await q.CountAsync(ct);
        var users = await q.OrderByDescending(u => u.CreatedAt)
            .Skip(Math.Max(0, request.Offset)).Take(Math.Clamp(request.Limit, 1, 200)).ToListAsync(ct);
        return new PagedResultDto<UserDto>(await AdminUsers.ToDtosAsync(_db, users, ct), total);
    }
}

public sealed record AdminGetTeamQuery : IRequest<List<UserDto>>;

public sealed class AdminGetTeamHandler : IRequestHandler<AdminGetTeamQuery, List<UserDto>>
{
    private readonly IAppDbContext _db;

    public AdminGetTeamHandler(IAppDbContext db) => _db = db;

    public async Task<List<UserDto>> Handle(AdminGetTeamQuery request, CancellationToken ct)
    {
        var users = await _db.Users.AsNoTracking().Where(u => u.PlatformRole != PlatformRole.None)
            .OrderBy(u => u.FullName).ToListAsync(ct);
        return await AdminUsers.ToDtosAsync(_db, users, ct);
    }
}

public sealed record AdminGetUserQuery(int UserId) : IRequest<UserDto>;

public sealed class AdminGetUserHandler : IRequestHandler<AdminGetUserQuery, UserDto>
{
    private readonly IAppDbContext _db;

    public AdminGetUserHandler(IAppDbContext db) => _db = db;

    public Task<UserDto> Handle(AdminGetUserQuery request, CancellationToken ct) =>
        ContractQueries.UserAsync(_db, request.UserId, ct);
}

public sealed record AdminGetCustomerCardsQuery(int UserId) : IRequest<List<CardDetailsDto>>;

public sealed class AdminGetCustomerCardsHandler : IRequestHandler<AdminGetCustomerCardsQuery, List<CardDetailsDto>>
{
    private readonly IAppDbContext _db;

    public AdminGetCustomerCardsHandler(IAppDbContext db) => _db = db;

    public async Task<List<CardDetailsDto>> Handle(AdminGetCustomerCardsQuery request, CancellationToken ct)
    {
        var cards = await ContractQueries.Cards(_db).Where(c => c.CustomerId == request.UserId)
            .OrderByDescending(c => c.LastStampAt).ToListAsync(ct);
        return cards.Select(ContractMapping.ToCardDetailsDto).ToList();
    }
}

internal static class AdminUsers
{
    public static async Task<List<UserDto>> ToDtosAsync(IAppDbContext db, List<User> users, CancellationToken ct)
    {
        var ids = users.Select(u => u.Id).ToList();
        var roles = await db.BusinessMembers.AsNoTracking()
            .Where(m => ids.Contains(m.UserId) && m.IsActive)
            .Select(m => new { m.UserId, m.Role })
            .ToListAsync(ct);
        return users.Select(u => ContractMapping.ToUserDto(u, roles.Where(r => r.UserId == u.Id).Select(r => r.Role)))
            .ToList();
    }
}

// ── GET /api/admin/programs, POST /api/admin/programs/{id}/status ───────────

public sealed record AdminSearchProgramsQuery(string? Search, ProgramStatus? Status, int Offset = 0, int Limit = 50)
    : IRequest<PagedResultDto<AdminProgramDto>>;

public sealed class AdminSearchProgramsHandler : IRequestHandler<AdminSearchProgramsQuery, PagedResultDto<AdminProgramDto>>
{
    private readonly IAppDbContext _db;

    public AdminSearchProgramsHandler(IAppDbContext db) => _db = db;

    public async Task<PagedResultDto<AdminProgramDto>> Handle(AdminSearchProgramsQuery request, CancellationToken ct)
    {
        var q = _db.LoyaltyPrograms.AsNoTracking()
            .Include(p => p.Rewards)
            .Include(p => p.Business).ThenInclude(b => b.Category)
            .Include(p => p.Business).ThenInclude(b => b.Branches.Where(x => x.IsActive))
            .AsQueryable();
        if (request.Status is not null) q = q.Where(p => p.Status == request.Status);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var s = request.Search.Trim();
            q = q.Where(p => p.Name.Contains(s) || p.Business.Name.Contains(s));
        }
        var total = await q.CountAsync(ct);
        var programs = await q.OrderByDescending(p => p.CreatedAt)
            .Skip(Math.Max(0, request.Offset)).Take(Math.Clamp(request.Limit, 1, 200)).ToListAsync(ct);
        var ids = programs.Select(p => p.Id).ToList();
        var members = await _db.LoyaltyCards.AsNoTracking().Where(c => ids.Contains(c.ProgramId))
            .GroupBy(c => c.ProgramId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return new PagedResultDto<AdminProgramDto>(programs.Select(p => new AdminProgramDto(
            ContractMapping.ToProgramDto(p, members.ContainsKey(p.Id)),
            ContractMapping.ToBusinessDto(p.Business),
            members.GetValueOrDefault(p.Id))).ToList(), total);
    }
}

/// <summary>Platform moderation: pause or re-activate any business's program.</summary>
public sealed record AdminSetProgramStatusCommand(int ProgramId, ProgramStatus Status) : IRequest<ProgramDto>, IAuditedCommand;

public sealed class AdminSetProgramStatusHandler : IRequestHandler<AdminSetProgramStatusCommand, ProgramDto>
{
    private readonly IAppDbContext _db;

    public AdminSetProgramStatusHandler(IAppDbContext db) => _db = db;

    public async Task<ProgramDto> Handle(AdminSetProgramStatusCommand request, CancellationToken ct)
    {
        var program = await _db.LoyaltyPrograms.Include(p => p.Rewards).FirstOrDefaultAsync(p => p.Id == request.ProgramId, ct)
                      ?? throw new AppException(Errors.ProgramNotFound);
        program.Status = request.Status;
        await _db.SaveChangesAsync(ct);
        var locked = await _db.LoyaltyCards.AnyAsync(c => c.ProgramId == program.Id, ct);
        return ContractMapping.ToProgramDto(program, locked);
    }
}

// ── GET /api/admin/transactions — with fraud flags ─────────────────────────

public sealed record AdminSearchTransactionsQuery(int? BusinessId, int? CustomerId, StampTransactionType? Type, bool FlaggedOnly,
    DateTime? From, int Offset = 0, int Limit = 50) : IRequest<PagedResultDto<AdminTransactionDto>>;

public sealed class AdminSearchTransactionsHandler : IRequestHandler<AdminSearchTransactionsQuery, PagedResultDto<AdminTransactionDto>>
{
    /// <summary>Same thresholds as the app's FraudRules.</summary>
    public const int LargeVisitStamps = 4;
    public const int FrequentVisitsPerDay = 3;
    private const int FlaggedScanWindow = 2000;

    private readonly IAppDbContext _db;
    private readonly LoyaltyOptions _options;

    public AdminSearchTransactionsHandler(IAppDbContext db, IOptions<LoyaltyOptions> options)
    {
        _db = db;
        _options = options.Value;
    }

    public async Task<PagedResultDto<AdminTransactionDto>> Handle(AdminSearchTransactionsQuery request, CancellationToken ct)
    {
        var q = _db.StampTransactions.AsNoTracking().AsQueryable();
        if (request.BusinessId is not null) q = q.Where(t => t.BusinessId == request.BusinessId);
        if (request.CustomerId is not null) q = q.Where(t => t.CustomerId == request.CustomerId);
        if (request.Type is not null) q = q.Where(t => t.Type == request.Type);
        if (request.From is not null) q = q.Where(t => t.CreatedAt >= request.From);

        var offset = Math.Max(0, request.Offset);
        var limit = Math.Clamp(request.Limit, 1, 200);
        List<StampTransaction> page;
        int total;
        Dictionary<int, List<string>> flags;
        if (request.FlaggedOnly)
        {
            // Flags depend on other rows, so look at a recent window and filter in memory.
            var window = await q.OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).Take(FlaggedScanWindow).ToListAsync(ct);
            flags = await FlagsAsync(window, ct);
            var flagged = window.Where(t => flags[t.Id].Count > 0).ToList();
            total = flagged.Count;
            page = flagged.Skip(offset).Take(limit).ToList();
        }
        else
        {
            total = await q.CountAsync(ct);
            page = await q.OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).Skip(offset).Take(limit).ToListAsync(ct);
            flags = await FlagsAsync(page, ct);
        }

        var userIds = page.Select(t => t.CustomerId).Distinct().ToList();
        var users = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.PhoneNumber }).ToDictionaryAsync(u => u.Id, ct);
        var businessIds = page.Select(t => t.BusinessId).Distinct().ToList();
        var businesses = await _db.Businesses.AsNoTracking().Where(b => businessIds.Contains(b.Id))
            .Select(b => new { b.Id, b.Name }).ToDictionaryAsync(b => b.Id, b => b.Name, ct);
        var programIds = page.Select(t => t.ProgramId).Distinct().ToList();
        var programs = await _db.LoyaltyPrograms.AsNoTracking().Where(p => programIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Name }).ToDictionaryAsync(p => p.Id, p => p.Name, ct);

        return new PagedResultDto<AdminTransactionDto>(page.Select(t => new AdminTransactionDto(
            ContractMapping.ToTransactionDto(t),
            users.TryGetValue(t.CustomerId, out var u) ? u.FullName : "",
            users.TryGetValue(t.CustomerId, out var u2) ? u2.PhoneNumber : "",
            businesses.GetValueOrDefault(t.BusinessId, ""),
            programs.GetValueOrDefault(t.ProgramId, ""),
            flags[t.Id])).ToList(), total);
    }

    private async Task<Dictionary<int, List<string>>> FlagsAsync(List<StampTransaction> rows, CancellationToken ct)
    {
        var result = rows.ToDictionary(t => t.Id, _ => new List<string>());
        var stamps = rows.Where(t => t.Type == StampTransactionType.Stamp).ToList();
        if (stamps.Count > 0)
        {
            var from = stamps.Min(t => t.CreatedAt).AddDays(-1);
            var to = stamps.Max(t => t.CreatedAt).AddDays(1);
            var customerIds = stamps.Select(t => t.CustomerId).Distinct().ToList();
            var visits = await _db.StampTransactions.AsNoTracking()
                .Where(t => t.Type == StampTransactionType.Stamp && customerIds.Contains(t.CustomerId) &&
                            t.CreatedAt >= from && t.CreatedAt <= to)
                .Select(t => new { t.CustomerId, t.BusinessId, t.CreatedAt })
                .ToListAsync(ct);
            var perDay = visits
                .GroupBy(v => (v.CustomerId, v.BusinessId, Day: v.CreatedAt.AddHours(_options.UtcOffsetHours).Date))
                .ToDictionary(g => g.Key, g => g.Count());
            foreach (var t in stamps)
            {
                if (t.Count >= LargeVisitStamps) result[t.Id].Add("largeVisit");
                var key = (t.CustomerId, t.BusinessId, t.CreatedAt.AddHours(_options.UtcOffsetHours).Date);
                if (perDay.GetValueOrDefault(key) >= FrequentVisitsPerDay) result[t.Id].Add("frequentVisits");
            }
        }
        foreach (var t in rows.Where(t => t.IsReversed))
            result[t.Id].Insert(0, "reversed");
        return result;
    }
}
