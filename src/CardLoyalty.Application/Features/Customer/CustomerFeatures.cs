using CardLoyalty.Application.Features.Auth;
using CardLoyalty.Application.Features.Catalog;

namespace CardLoyalty.Application.Features.Customer;

public sealed record NextRewardDto(int StampThreshold, string Title, int StampsRemaining);

public sealed record CardDto(
    int CardId,
    int BusinessId,
    string BusinessName,
    string? BusinessLogoUrl,
    int ProgramId,
    string ProgramName,
    bool ProgramIsActive,
    int StampsRequired,
    int CurrentStamps,
    int CompletedCycles,
    int TotalStampsEarned,
    DateTime? LastStampAt,
    NextRewardDto? NextReward,
    int AvailableRewardsCount,
    IReadOnlyList<RewardStageDto> RewardStages);

public sealed record StampHistoryDto(
    int Id,
    StampTransactionType Type,
    int Quantity,
    int StampsAfter,
    bool IsRevoked,
    string? Note,
    DateTime CreatedAt);

public sealed record CardDetailsDto(CardDto Card, IReadOnlyList<StampHistoryDto> RecentHistory, IReadOnlyList<CustomerRewardDto> Rewards);

public sealed record CustomerRewardDto(
    int Id,
    int BusinessId,
    string BusinessName,
    int CardId,
    string Title,
    int StampThreshold,
    int CycleNumber,
    RewardStatus Status,
    DateTime UnlockedAt,
    DateTime? ExpiresAt,
    DateTime? RedeemedAt);

internal static class CardMapping
{
    public static CardDto ToDto(LoyaltyCard card, int availableRewards)
    {
        var ladder = card.Program.Rewards.OrderBy(r => r.StampThreshold).ToList();
        var next = ladder.FirstOrDefault(r => r.StampThreshold > card.CurrentStamps);

        return new CardDto(
            card.Id,
            card.BusinessId,
            card.Business.Name,
            FileUrls.For(card.Business.LogoFileId),
            card.ProgramId,
            card.Program.Name,
            card.Program.IsActive,
            card.Program.StampsRequired,
            card.CurrentStamps,
            card.CompletedCycles,
            card.TotalStampsEarned,
            card.LastStampAt,
            next is null ? null : new NextRewardDto(next.StampThreshold, next.Title, next.StampThreshold - card.CurrentStamps),
            availableRewards,
            ladder.Select(r => new RewardStageDto(r.Id, r.StampThreshold, r.Title, r.Description)).ToList());
    }

    public static IQueryable<CustomerRewardDto> ProjectRewards(IQueryable<CustomerReward> query) =>
        query.Select(r => new CustomerRewardDto(
            r.Id, r.BusinessId, r.Business.Name, r.CardId, r.Title, r.StampThreshold, r.CycleNumber,
            r.Status, r.UnlockedAt, r.ExpiresAt, r.RedeemedAt));
}

// ── GET /api/customer/cards ─────────────────────────────────────────────────

public sealed record GetMyCardsQuery : IRequest<List<CardDto>>;

public sealed class GetMyCardsHandler : IRequestHandler<GetMyCardsQuery, List<CardDto>>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetMyCardsHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<List<CardDto>> Handle(GetMyCardsQuery request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();

        var cards = await _db.LoyaltyCards.AsNoTracking()
            .Where(c => c.CustomerId == userId)
            .Include(c => c.Business)
            .Include(c => c.Program).ThenInclude(p => p.Rewards)
            .OrderByDescending(c => c.LastStampAt)
            .ToListAsync(ct);

        var available = await _db.CustomerRewards.AsNoTracking()
            .Where(r => r.CustomerId == userId && r.Status == RewardStatus.Available)
            .GroupBy(r => r.CardId)
            .Select(g => new { CardId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CardId, x => x.Count, ct);

        return cards.Select(c => CardMapping.ToDto(c, available.GetValueOrDefault(c.Id))).ToList();
    }
}

// ── GET /api/customer/cards/{id} ────────────────────────────────────────────

public sealed record GetMyCardQuery(int CardId) : IRequest<CardDetailsDto>;

public sealed class GetMyCardHandler : IRequestHandler<GetMyCardQuery, CardDetailsDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetMyCardHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<CardDetailsDto> Handle(GetMyCardQuery request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();

        var card = await _db.LoyaltyCards.AsNoTracking()
            .Include(c => c.Business)
            .Include(c => c.Program).ThenInclude(p => p.Rewards)
            .FirstOrDefaultAsync(c => c.Id == request.CardId && c.CustomerId == userId, ct)
            ?? throw new AppException(Errors.NotFound);

        var history = await _db.StampTransactions.AsNoTracking()
            .Where(t => t.CardId == card.Id)
            .OrderByDescending(t => t.CreatedAt)
            .Take(50)
            .Select(t => new StampHistoryDto(t.Id, t.Type, t.Quantity, t.StampsAfter, t.IsRevoked, t.Note, t.CreatedAt))
            .ToListAsync(ct);

        var rewards = await CardMapping.ProjectRewards(_db.CustomerRewards.AsNoTracking()
                .Where(r => r.CardId == card.Id)
                .OrderByDescending(r => r.UnlockedAt))
            .Take(50)
            .ToListAsync(ct);

        var availableCount = rewards.Count(r => r.Status == RewardStatus.Available);
        return new CardDetailsDto(CardMapping.ToDto(card, availableCount), history, rewards);
    }
}

// ── GET /api/customer/rewards ───────────────────────────────────────────────

public sealed record GetMyRewardsQuery(RewardStatus? Status, int Page = 1, int PageSize = 20)
    : IRequest<PagedList<CustomerRewardDto>>;

public sealed class GetMyRewardsHandler : IRequestHandler<GetMyRewardsQuery, PagedList<CustomerRewardDto>>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetMyRewardsHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public Task<PagedList<CustomerRewardDto>> Handle(GetMyRewardsQuery request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var query = _db.CustomerRewards.AsNoTracking().Where(r => r.CustomerId == userId);
        if (request.Status is not null)
            query = query.Where(r => r.Status == request.Status);

        return CardMapping.ProjectRewards(query.OrderByDescending(r => r.UnlockedAt))
            .ToPagedListAsync(request.Page, request.PageSize, ct);
    }
}
