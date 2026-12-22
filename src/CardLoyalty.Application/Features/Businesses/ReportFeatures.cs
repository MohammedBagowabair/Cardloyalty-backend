using CardLoyalty.Application.Common.Options;
using CardLoyalty.Application.Common.Security;
using CardLoyalty.Application.Features.Me;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Application.Features.Businesses;

internal sealed record TxRow(int CustomerId, StampTransactionType Type, int Count, DateTime CreatedAt);

internal static class ReportData
{
    /// <summary>Stamps and redemptions that were not undone.</summary>
    public static Task<List<TxRow>> EffectiveAsync(IAppDbContext db, int businessId, DateTime? since, CancellationToken ct)
    {
        var q = db.StampTransactions.AsNoTracking()
            .Where(t => t.BusinessId == businessId && !t.IsReversed &&
                        (t.Type == StampTransactionType.Stamp || t.Type == StampTransactionType.Redemption));
        if (since is not null)
            q = q.Where(t => t.CreatedAt >= since);
        return q.Select(t => new TxRow(t.CustomerId, t.Type, t.Count, t.CreatedAt)).ToListAsync(ct);
    }

    public static async Task<List<BusinessCustomerDto>> CustomersAsync(IAppDbContext db, int businessId, CancellationToken ct)
    {
        var joined = await db.LoyaltyCards.AsNoTracking()
            .Where(c => c.BusinessId == businessId)
            .GroupBy(c => c.CustomerId)
            .Select(g => new { CustomerId = g.Key, Joined = g.Min(c => c.CreatedAt) })
            .ToListAsync(ct);
        var ids = joined.Select(j => j.CustomerId).ToList();
        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.PhoneNumber })
            .ToDictionaryAsync(u => u.Id, ct);
        var txs = await EffectiveAsync(db, businessId, null, ct);
        var byCustomer = txs.ToLookup(t => t.CustomerId);

        return joined.Where(j => users.ContainsKey(j.CustomerId)).Select(j =>
        {
            var mine = byCustomer[j.CustomerId].ToList();
            var visits = mine.Where(t => t.Type == StampTransactionType.Stamp).ToList();
            var u = users[j.CustomerId];
            return new BusinessCustomerDto(j.CustomerId, u.FullName, u.PhoneNumber,
                visits.Sum(t => t.Count), visits.Count,
                mine.Count(t => t.Type == StampTransactionType.Redemption),
                j.Joined, visits.Count == 0 ? null : visits.Max(t => t.CreatedAt));
        }).ToList();
    }
}

// ── GET /api/businesses/{id}/stats — dashboard (14-day series) ──────────────

public sealed record GetBusinessStatsQuery(int BusinessId) : IRequest<BusinessStatsDto>;

public sealed class GetBusinessStatsHandler : IRequestHandler<GetBusinessStatsQuery, BusinessStatsDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly TimeProvider _time;
    private readonly LoyaltyOptions _options;

    public GetBusinessStatsHandler(IAppDbContext db, IBusinessAccessService access, TimeProvider time, IOptions<LoyaltyOptions> options)
    {
        _db = db;
        _access = access;
        _time = time;
        _options = options.Value;
    }

    public async Task<BusinessStatsDto> Handle(GetBusinessStatsQuery request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);
        var now = _time.GetUtcNow().UtcDateTime;
        var days = ContractQueries.DayStarts(now, _options.UtcOffsetHours, 14);
        var today = days[^1];
        var monthAgo = now.AddDays(-30);
        var since = days[0] < monthAgo ? days[0] : monthAgo;

        var txs = await ReportData.EffectiveAsync(_db, request.BusinessId, since, ct);
        var stamps = txs.Where(t => t.Type == StampTransactionType.Stamp).ToList();
        var redemptions = txs.Where(t => t.Type == StampTransactionType.Redemption).ToList();
        var totalCustomers = await _db.LoyaltyCards.Where(c => c.BusinessId == request.BusinessId)
            .Select(c => c.CustomerId).Distinct().CountAsync(ct);

        return new BusinessStatsDto(
            stamps.Where(t => t.CreatedAt >= today).Sum(t => t.Count),
            redemptions.Count(t => t.CreatedAt >= today),
            stamps.Where(t => t.CreatedAt > monthAgo).Select(t => t.CustomerId).Distinct().Count(),
            totalCustomers,
            ContractQueries.Daily(stamps.Select(t => (t.CreatedAt, t.Count)), days),
            ContractQueries.Daily(redemptions.Select(t => (t.CreatedAt, 1)), days));
    }
}

// ── GET /api/businesses/{id}/customers ──────────────────────────────────────

public sealed record GetBusinessCustomersQuery(int BusinessId) : IRequest<List<BusinessCustomerDto>>;

public sealed class GetBusinessCustomersHandler : IRequestHandler<GetBusinessCustomersQuery, List<BusinessCustomerDto>>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public GetBusinessCustomersHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<List<BusinessCustomerDto>> Handle(GetBusinessCustomersQuery request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);
        var customers = await ReportData.CustomersAsync(_db, request.BusinessId, ct);
        return customers.OrderByDescending(c => c.LastVisitAt ?? c.JoinedAt).ToList();
    }
}

// ── GET /api/businesses/{id}/report?days=7 ──────────────────────────────────

public sealed record GetBusinessReportQuery(int BusinessId, int Days = 7) : IRequest<BusinessReportDto>;

public sealed class GetBusinessReportHandler : IRequestHandler<GetBusinessReportQuery, BusinessReportDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly TimeProvider _time;
    private readonly LoyaltyOptions _options;

    public GetBusinessReportHandler(IAppDbContext db, IBusinessAccessService access, TimeProvider time, IOptions<LoyaltyOptions> options)
    {
        _db = db;
        _access = access;
        _time = time;
        _options = options.Value;
    }

    public async Task<BusinessReportDto> Handle(GetBusinessReportQuery request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);
        var daysCount = Math.Clamp(request.Days, 1, 90);
        var days = ContractQueries.DayStarts(_time.GetUtcNow().UtcDateTime, _options.UtcOffsetHours, daysCount);
        var since = days[0];

        var txs = await ReportData.EffectiveAsync(_db, request.BusinessId, since, ct);
        var stamps = txs.Where(t => t.Type == StampTransactionType.Stamp).ToList();
        var redemptions = txs.Where(t => t.Type == StampTransactionType.Redemption).ToList();
        var all = (await ReportData.CustomersAsync(_db, request.BusinessId, ct)).ToDictionary(c => c.CustomerId);

        var byCustomer = stamps.GroupBy(t => t.CustomerId)
            .Select(g => new { CustomerId = g.Key, Visits = g.Count(), Stamps = g.Sum(t => t.Count), Last = g.Max(t => t.CreatedAt) })
            .OrderByDescending(x => x.Visits)
            .ToList();

        var top = byCustomer.Where(x => all.ContainsKey(x.CustomerId)).Take(5).Select(x =>
        {
            var c = all[x.CustomerId];
            return new BusinessCustomerDto(x.CustomerId, c.Name, c.Phone, x.Stamps, x.Visits, c.RewardsRedeemed, c.JoinedAt, x.Last);
        }).ToList();

        return new BusinessReportDto(
            daysCount,
            ContractQueries.Daily(stamps.Select(t => (t.CreatedAt, t.Count)), days),
            ContractQueries.Daily(redemptions.Select(t => (t.CreatedAt, 1)), days),
            stamps.Sum(t => t.Count),
            stamps.Count,
            redemptions.Count,
            byCustomer.Count,
            all.Values.Count(c => c.JoinedAt >= since),
            top);
    }
}

// ── GET /api/businesses/{id}/transactions ───────────────────────────────────

public sealed record GetBusinessTransactionsQuery(int BusinessId, int? CustomerId, StampTransactionType? Type,
    DateTime? From, DateTime? To, int Offset = 0, int Limit = 50) : IRequest<PagedResultDto<TransactionDto>>;

public sealed class GetBusinessTransactionsHandler : IRequestHandler<GetBusinessTransactionsQuery, PagedResultDto<TransactionDto>>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public GetBusinessTransactionsHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<PagedResultDto<TransactionDto>> Handle(GetBusinessTransactionsQuery request, CancellationToken ct)
    {
        var member = await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.AnyStaff, ct);
        var q = _db.StampTransactions.AsNoTracking().Where(t => t.BusinessId == request.BusinessId);
        if (member.Role == BusinessRole.Cashier)
            q = q.Where(t => t.PerformedByUserId == member.UserId);
        if (request.CustomerId is not null)
            q = q.Where(t => t.CustomerId == request.CustomerId);
        return await TransactionPaging.PageAsync(q, request.Type, request.From, request.To, request.Offset, request.Limit, ct);
    }
}
