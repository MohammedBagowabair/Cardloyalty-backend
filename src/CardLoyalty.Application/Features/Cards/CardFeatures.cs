namespace CardLoyalty.Application.Features.Cards;

// ── GET /api/me/cards — rewards ready first, then most recently used ────────

public sealed record GetMyCardsQuery : IRequest<List<CardDetailsDto>>;

public sealed class GetMyCardsHandler : IRequestHandler<GetMyCardsQuery, List<CardDetailsDto>>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetMyCardsHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<List<CardDetailsDto>> Handle(GetMyCardsQuery request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var cards = await ContractQueries.Cards(_db)
            .Where(c => c.CustomerId == userId && c.Program.Status != ProgramStatus.Archived)
            .ToListAsync(ct);

        static bool HasReward(LoyaltyCard c) =>
            c.Program.Rewards.Any(r => r.StampThreshold <= c.CurrentStamps && !c.RedeemedStages.Contains(r.StampThreshold));

        return cards
            .OrderByDescending(HasReward)
            .ThenByDescending(c => c.LastStampAt ?? DateTime.MinValue)
            .Select(ContractMapping.ToCardDetailsDto)
            .ToList();
    }
}

// ── GET /api/cards/{id} — the card's customer, or staff of its business ─────

public sealed record GetCardQuery(int CardId) : IRequest<CardDetailsDto>;

public sealed class GetCardHandler : IRequestHandler<GetCardQuery, CardDetailsDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetCardHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<CardDetailsDto> Handle(GetCardQuery request, CancellationToken ct)
    {
        var card = await ContractQueries.Cards(_db).FirstOrDefaultAsync(c => c.Id == request.CardId, ct)
                   ?? throw new AppException(Errors.NotFound);
        await CardAccess.EnsureCanReadAsync(_db, _currentUser, card, ct);
        return ContractMapping.ToCardDetailsDto(card);
    }
}

// ── POST /api/me/cards — join a program (idempotent) ────────────────────────

public sealed record JoinProgramCommand(int ProgramId) : IRequest<CardDetailsDto>;

public sealed class JoinProgramHandler : IRequestHandler<JoinProgramCommand, CardDetailsDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;

    public JoinProgramHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider time)
    {
        _db = db;
        _currentUser = currentUser;
        _time = time;
    }

    public async Task<CardDetailsDto> Handle(JoinProgramCommand request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var program = await _db.LoyaltyPrograms.Include(p => p.Business)
            .FirstOrDefaultAsync(p => p.Id == request.ProgramId, ct)
            ?? throw new AppException(Errors.ProgramNotFound);
        if (!program.IsActive || program.Business.Status != BusinessStatus.Active)
            throw new AppException(Errors.ProgramInactive);

        var card = await CardFactory.GetOrCreateAsync(_db, userId, program, _time.GetUtcNow().UtcDateTime, ct);
        return await ContractQueries.CardDetailsAsync(_db, card.Id, ct);
    }
}

// ── GET /api/cards/{id}/history ─────────────────────────────────────────────

public sealed record GetCardHistoryQuery(int CardId) : IRequest<List<TransactionDto>>;

public sealed class GetCardHistoryHandler : IRequestHandler<GetCardHistoryQuery, List<TransactionDto>>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetCardHistoryHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<List<TransactionDto>> Handle(GetCardHistoryQuery request, CancellationToken ct)
    {
        var card = await _db.LoyaltyCards.AsNoTracking().FirstOrDefaultAsync(c => c.Id == request.CardId, ct)
                   ?? throw new AppException(Errors.NotFound);
        await CardAccess.EnsureCanReadAsync(_db, _currentUser, card, ct);

        var items = await _db.StampTransactions.AsNoTracking()
            .Where(t => t.CardId == card.Id && t.Type != StampTransactionType.Reversal)
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .Take(200)
            .ToListAsync(ct);
        return items.Select(ContractMapping.ToTransactionDto).ToList();
    }
}

internal static class CardAccess
{
    public static async Task EnsureCanReadAsync(IAppDbContext db, ICurrentUser user, LoyaltyCard card, CancellationToken ct)
    {
        var userId = user.RequireUserId();
        if (card.CustomerId == userId || user.PlatformRole != PlatformRole.None)
            return;
        var staff = await db.BusinessMembers.AnyAsync(m => m.BusinessId == card.BusinessId && m.UserId == userId && m.IsActive, ct);
        if (!staff)
            throw new AppException(Errors.NotFound);
    }
}

public static class CardFactory
{
    /// <summary>Returns the customer's card in the program, creating it (saved) when missing.</summary>
    public static async Task<LoyaltyCard> GetOrCreateAsync(IAppDbContext db, int customerId, LoyaltyProgram program,
        DateTime nowUtc, CancellationToken ct)
    {
        var card = await db.LoyaltyCards.FirstOrDefaultAsync(c => c.ProgramId == program.Id && c.CustomerId == customerId, ct);
        if (card is not null)
            return card;

        card = new LoyaltyCard { ProgramId = program.Id, BusinessId = program.BusinessId, CustomerId = customerId, CreatedAt = nowUtc };
        db.LoyaltyCards.Add(card);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Created by a parallel request (unique program + customer): use that one.
            db.LoyaltyCards.Entry(card).State = EntityState.Detached;
            card = await db.LoyaltyCards.FirstAsync(c => c.ProgramId == program.Id && c.CustomerId == customerId, ct);
        }
        return card;
    }
}
