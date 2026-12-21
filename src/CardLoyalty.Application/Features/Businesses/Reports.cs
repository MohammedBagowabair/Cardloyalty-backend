using CardLoyalty.Application.Common.Options;
using CardLoyalty.Application.Common.Security;
using CardLoyalty.Application.Features.Stamping;
using CardLoyalty.Domain.Common;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Application.Features.Businesses;

// ── GET /api/businesses/{id}/transactions ───────────────────────────────────

public sealed record BusinessTransactionDto(
    int Id,
    StampTransactionType Type,
    int Quantity,
    int CustomerId,
    string CustomerName,
    string CustomerMaskedPhone,
    int ProgramId,
    string ProgramName,
    int PerformedByUserId,
    string PerformedByName,
    int StampsAfter,
    string? Note,
    bool IsRevoked,
    string? RevokeReason,
    DateTime CreatedAt);

public sealed record GetBusinessTransactionsQuery(
    int BusinessId,
    DateTime? FromUtc,
    DateTime? ToUtc,
    int? PerformedByUserId,
    int? CustomerId,
    StampTransactionType? Type,
    int Page = 1,
    int PageSize = 20) : IRequest<PagedList<BusinessTransactionDto>>;

public sealed class GetBusinessTransactionsHandler
    : IRequestHandler<GetBusinessTransactionsQuery, PagedList<BusinessTransactionDto>>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public GetBusinessTransactionsHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<PagedList<BusinessTransactionDto>> Handle(GetBusinessTransactionsQuery request, CancellationToken ct)
    {
        var member = await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.AnyStaff, ct);

        var query = _db.StampTransactions.AsNoTracking().Where(t => t.BusinessId == request.BusinessId);

        // Cashiers only see their own work.
        if (member.Role == BusinessRole.Cashier)
            query = query.Where(t => t.PerformedByUserId == member.UserId);
        else if (request.PerformedByUserId is not null)
            query = query.Where(t => t.PerformedByUserId == request.PerformedByUserId);

        if (request.CustomerId is not null)
            query = query.Where(t => t.CustomerId == request.CustomerId);
        if (request.Type is not null)
            query = query.Where(t => t.Type == request.Type);
        if (request.FromUtc is not null)
            query = query.Where(t => t.CreatedAt >= request.FromUtc);
        if (request.ToUtc is not null)
            query = query.Where(t => t.CreatedAt < request.ToUtc);

        var page = await query
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .Select(t => new
            {
                t.Id, t.Type, t.Quantity, t.CustomerId,
                CustomerName = t.Customer.FullName,
                CustomerPhone = t.Customer.PhoneNumber,
                t.ProgramId,
                ProgramName = t.Card.Program.Name,
                t.PerformedByUserId,
                PerformedByName = t.PerformedBy.FullName,
                t.StampsAfter, t.Note, t.IsRevoked, t.RevokeReason, t.CreatedAt
            })
            .ToPagedListAsync(request.Page, request.PageSize, ct);

        var items = page.Items.Select(t => new BusinessTransactionDto(
            t.Id, t.Type, t.Quantity, t.CustomerId, t.CustomerName, PhoneNumber.Mask(t.CustomerPhone),
            t.ProgramId, t.ProgramName, t.PerformedByUserId, t.PerformedByName, t.StampsAfter, t.Note,
            t.IsRevoked, t.RevokeReason, t.CreatedAt)).ToList();

        return new PagedList<BusinessTransactionDto>(items, page.TotalCount, page.Page, page.PageSize);
    }
}

// ── GET /api/businesses/{id}/customers ──────────────────────────────────────

public sealed record BusinessCustomerDto(
    int CustomerId,
    string FullName,
    string MaskedPhoneNumber,
    int CardId,
    int ProgramId,
    string ProgramName,
    int CurrentStamps,
    int StampsRequired,
    int CompletedCycles,
    int TotalStampsEarned,
    DateTime? LastStampAt,
    DateTime JoinedAt);

public sealed record GetBusinessCustomersQuery(int BusinessId, string? Search, int? ProgramId, int Page = 1, int PageSize = 20)
    : IRequest<PagedList<BusinessCustomerDto>>;

public sealed class GetBusinessCustomersHandler : IRequestHandler<GetBusinessCustomersQuery, PagedList<BusinessCustomerDto>>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public GetBusinessCustomersHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<PagedList<BusinessCustomerDto>> Handle(GetBusinessCustomersQuery request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);

        var query = _db.LoyaltyCards.AsNoTracking().Where(c => c.BusinessId == request.BusinessId);
        if (request.ProgramId is not null)
            query = query.Where(c => c.ProgramId == request.ProgramId);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            var phoneTerm = PhoneNumber.TryNormalize(term, out var normalized) ? normalized : term;
            query = query.Where(c => c.Customer.FullName.Contains(term) || c.Customer.PhoneNumber.Contains(phoneTerm));
        }

        var page = await query
            .OrderByDescending(c => c.LastStampAt)
            .Select(c => new
            {
                c.CustomerId,
                c.Customer.FullName,
                c.Customer.PhoneNumber,
                CardId = c.Id,
                c.ProgramId,
                ProgramName = c.Program.Name,
                c.CurrentStamps,
                c.Program.StampsRequired,
                c.CompletedCycles,
                c.TotalStampsEarned,
                c.LastStampAt,
                c.CreatedAt
            })
            .ToPagedListAsync(request.Page, request.PageSize, ct);

        var items = page.Items.Select(c => new BusinessCustomerDto(
            c.CustomerId, c.FullName, PhoneNumber.Mask(c.PhoneNumber), c.CardId, c.ProgramId, c.ProgramName,
            c.CurrentStamps, c.StampsRequired, c.CompletedCycles, c.TotalStampsEarned, c.LastStampAt, c.CreatedAt)).ToList();

        return new PagedList<BusinessCustomerDto>(items, page.TotalCount, page.Page, page.PageSize);
    }
}

// ── GET /api/businesses/{id}/dashboard ──────────────────────────────────────

public sealed record DailyPointDto(DateOnly Date, int Stamps, int RewardsRedeemed, int NewCustomers);
public sealed record StaffActivityDto(int UserId, string FullName, int Stamps, int Redemptions);

public sealed record BusinessDashboardDto(
    int StampsToday,
    int RedemptionsToday,
    int CustomersToday,
    int Stamps7Days,
    int NewCustomers7Days,
    int RewardsUnlocked7Days,
    int RewardsRedeemed7Days,
    int TotalCustomers,
    int TotalStamps,
    int RewardsWaitingRedemption,
    IReadOnlyList<DailyPointDto> Last14Days,
    IReadOnlyList<StaffActivityDto> StaffLast7Days);

public sealed record GetBusinessDashboardQuery(int BusinessId) : IRequest<BusinessDashboardDto>;

public sealed class GetBusinessDashboardHandler : IRequestHandler<GetBusinessDashboardQuery, BusinessDashboardDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly TimeProvider _time;
    private readonly LoyaltyOptions _options;

    public GetBusinessDashboardHandler(IAppDbContext db, IBusinessAccessService access, TimeProvider time,
        IOptions<LoyaltyOptions> options)
    {
        _db = db;
        _access = access;
        _time = time;
        _options = options.Value;
    }

    public async Task<BusinessDashboardDto> Handle(GetBusinessDashboardQuery request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);

        var bid = request.BusinessId;
        var now = _time.GetUtcNow().UtcDateTime;
        var offset = _options.UtcOffsetHours;
        var todayStart = LocalClock.StartOfLocalDayUtc(now, offset);
        var from14 = todayStart.AddDays(-13);
        var from7 = todayStart.AddDays(-6);

        // Small working set (14 days) aggregated in memory — keeps SQL simple and portable.
        var stamps = await _db.StampTransactions.AsNoTracking()
            .Where(t => t.BusinessId == bid && t.Type == StampTransactionType.Earn && !t.IsRevoked && t.CreatedAt >= from14)
            .Select(t => new { t.CreatedAt, t.Quantity, t.CustomerId, t.PerformedByUserId })
            .ToListAsync(ct);

        var redeemed = await _db.CustomerRewards.AsNoTracking()
            .Where(r => r.BusinessId == bid && r.Status == RewardStatus.Redeemed && r.RedeemedAt >= from14)
            .Select(r => new { RedeemedAt = r.RedeemedAt!.Value, r.RedeemedByUserId })
            .ToListAsync(ct);

        var newCards = await _db.LoyaltyCards.AsNoTracking()
            .Where(c => c.BusinessId == bid && c.CreatedAt >= from14)
            .Select(c => new { c.CreatedAt, c.CustomerId })
            .ToListAsync(ct);

        var unlocked7 = await _db.CustomerRewards.CountAsync(r => r.BusinessId == bid && r.UnlockedAt >= from7, ct);
        var waiting = await _db.CustomerRewards.CountAsync(r => r.BusinessId == bid && r.Status == RewardStatus.Available, ct);
        var totalCustomers = await _db.LoyaltyCards.Where(c => c.BusinessId == bid).Select(c => c.CustomerId).Distinct().CountAsync(ct);
        var totalStamps = await _db.LoyaltyCards.Where(c => c.BusinessId == bid).SumAsync(c => (int?)c.TotalStampsEarned, ct) ?? 0;

        var series = Enumerable.Range(0, 14).Select(i =>
        {
            var dayStart = from14.AddDays(i);
            var dayEnd = dayStart.AddDays(1);
            return new DailyPointDto(
                LocalClock.LocalDate(dayStart, offset),
                stamps.Where(t => t.CreatedAt >= dayStart && t.CreatedAt < dayEnd).Sum(t => t.Quantity),
                redeemed.Count(r => r.RedeemedAt >= dayStart && r.RedeemedAt < dayEnd),
                newCards.Where(c => c.CreatedAt >= dayStart && c.CreatedAt < dayEnd).Select(c => c.CustomerId).Distinct().Count());
        }).ToList();

        var staffIds = stamps.Where(t => t.CreatedAt >= from7).Select(t => t.PerformedByUserId)
            .Concat(redeemed.Where(r => r.RedeemedAt >= from7 && r.RedeemedByUserId != null).Select(r => r.RedeemedByUserId!.Value))
            .Distinct().ToList();
        var staffNames = await _db.Users.AsNoTracking().Where(u => staffIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var staff = staffIds.Select(id => new StaffActivityDto(
                id,
                staffNames.GetValueOrDefault(id) ?? string.Empty,
                stamps.Where(t => t.CreatedAt >= from7 && t.PerformedByUserId == id).Sum(t => t.Quantity),
                redeemed.Count(r => r.RedeemedAt >= from7 && r.RedeemedByUserId == id)))
            .OrderByDescending(s => s.Stamps)
            .ToList();

        return new BusinessDashboardDto(
            StampsToday: stamps.Where(t => t.CreatedAt >= todayStart).Sum(t => t.Quantity),
            RedemptionsToday: redeemed.Count(r => r.RedeemedAt >= todayStart),
            CustomersToday: stamps.Where(t => t.CreatedAt >= todayStart).Select(t => t.CustomerId).Distinct().Count(),
            Stamps7Days: stamps.Where(t => t.CreatedAt >= from7).Sum(t => t.Quantity),
            NewCustomers7Days: newCards.Where(c => c.CreatedAt >= from7).Select(c => c.CustomerId).Distinct().Count(),
            RewardsUnlocked7Days: unlocked7,
            RewardsRedeemed7Days: redeemed.Count(r => r.RedeemedAt >= from7),
            TotalCustomers: totalCustomers,
            TotalStamps: totalStamps,
            RewardsWaitingRedemption: waiting,
            Last14Days: series,
            StaffLast7Days: staff);
    }
}
