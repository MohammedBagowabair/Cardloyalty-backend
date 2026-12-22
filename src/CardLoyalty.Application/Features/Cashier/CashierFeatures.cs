using CardLoyalty.Application.Common.Options;
using CardLoyalty.Application.Common.Security;
using CardLoyalty.Application.Features.Cards;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Application.Features.Cashier;

// ════════════════════════════════════════════════════════════════════════════
// 1) SCAN — opens a 10-minute visit and returns the customer's cards here
// ════════════════════════════════════════════════════════════════════════════

public sealed record ScanCustomerCommand(int BusinessId, string QrToken) : IRequest<ScanResultDto>;

public sealed class ScanCustomerValidator : AbstractValidator<ScanCustomerCommand>
{
    public ScanCustomerValidator() => RuleFor(x => x.QrToken).NotEmpty().MaximumLength(512);
}

public sealed class ScanCustomerHandler : IRequestHandler<ScanCustomerCommand, ScanResultDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly IQrTokenService _qr;
    private readonly TimeProvider _time;
    private readonly LoyaltyOptions _options;

    public ScanCustomerHandler(IAppDbContext db, IBusinessAccessService access, IQrTokenService qr,
        TimeProvider time, IOptions<LoyaltyOptions> options)
    {
        _db = db;
        _access = access;
        _qr = qr;
        _time = time;
        _options = options.Value;
    }

    public async Task<ScanResultDto> Handle(ScanCustomerCommand request, CancellationToken ct)
    {
        var member = await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.AnyStaff, ct);
        await _access.RequireOperationalAsync(request.BusinessId, ct);

        var payload = _qr.Validate(request.QrToken);
        if (payload.UserId == member.UserId)
            throw new AppException(Errors.SelfStampNotAllowed);

        var customer = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == payload.UserId, ct)
                       ?? throw new AppException(Errors.QrInvalid);
        if (!customer.IsActive)
            throw new AppException(Errors.CustomerInactive);

        var now = _time.GetUtcNow().UtcDateTime;
        var visit = await _db.VisitSessions
            .FirstOrDefaultAsync(v => v.BusinessId == request.BusinessId && v.QrNonce == payload.Nonce, ct);
        if (visit is null)
        {
            visit = new VisitSession
            {
                BusinessId = request.BusinessId,
                StaffUserId = member.UserId,
                CustomerId = customer.Id,
                QrNonce = payload.Nonce,
                CreatedAt = now,
                ExpiresAt = now.AddMinutes(_options.VisitMinutes)
            };
            _db.VisitSessions.Add(visit);
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                throw new AppException(Errors.QrAlreadyUsed);
            }
        }
        else if (visit.StaffUserId != member.UserId || visit.CustomerId != customer.Id)
        {
            // The same code scanned again by someone else: refuse (screenshot sharing).
            throw new AppException(Errors.QrAlreadyUsed);
        }

        // Cards for every active program, created on the fly for programs not joined yet.
        var programs = await _db.LoyaltyPrograms
            .Where(p => p.BusinessId == request.BusinessId && p.Status == ProgramStatus.Active)
            .OrderBy(p => p.Id)
            .ToListAsync(ct);
        var cardIds = new List<int>();
        foreach (var program in programs)
            cardIds.Add((await CardFactory.GetOrCreateAsync(_db, customer.Id, program, now, ct)).Id);

        var cards = await ContractQueries.Cards(_db).Where(c => cardIds.Contains(c.Id)).OrderBy(c => c.ProgramId).ToListAsync(ct);
        var customerDto = await ContractQueries.UserAsync(_db, customer.Id, ct);
        return new ScanResultDto(customerDto, cards.Select(ContractMapping.ToCardDetailsDto).ToList(), visit.ExpiresAt);
    }
}

/// <summary>Shared checks for actions on a card during a visit.</summary>
internal static class VisitGuard
{
    public static async Task<(LoyaltyCard Card, BusinessMember Member)> LoadAsync(IAppDbContext db,
        IBusinessAccessService access, int cardId, DateTime nowUtc, CancellationToken ct)
    {
        var card = await db.LoyaltyCards
            .Include(c => c.Program).ThenInclude(p => p.Rewards)
            .Include(c => c.Business)
            .FirstOrDefaultAsync(c => c.Id == cardId, ct)
            ?? throw new AppException(Errors.NotFound);

        var member = await access.RequireRoleAsync(card.BusinessId, BusinessRoles.AnyStaff, ct);
        if (card.CustomerId == member.UserId)
            throw new AppException(Errors.SelfStampNotAllowed);

        var visitOpen = await db.VisitSessions.AnyAsync(v =>
            v.BusinessId == card.BusinessId && v.StaffUserId == member.UserId &&
            v.CustomerId == card.CustomerId && v.ExpiresAt > nowUtc, ct);
        if (!visitOpen)
            throw new AppException(Errors.NoActiveVisit);

        var customerActive = await db.Users.AnyAsync(u => u.Id == card.CustomerId && u.IsActive, ct);
        if (!customerActive)
            throw new AppException(Errors.CustomerInactive);

        return (card, member);
    }

    public static async Task<int?> BranchAsync(IAppDbContext db, int businessId, int? requested, BusinessMember member, CancellationToken ct)
    {
        var branchId = requested ?? member.BranchId;
        if (branchId is null)
            return null;
        var ok = await db.Branches.AnyAsync(b => b.Id == branchId && b.BusinessId == businessId && b.IsActive, ct);
        if (!ok)
            throw new AppException(Errors.BranchNotFound);
        return branchId;
    }

    public static async Task SaveAsync(IAppDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new AppException(Errors.ConcurrencyConflict);
        }
    }
}

// ════════════════════════════════════════════════════════════════════════════
// 2) ADD STAMPS — POST /api/cards/{cardId}/stamps
// ════════════════════════════════════════════════════════════════════════════

public sealed record AddStampsCommand(int CardId, int Count, int? BranchId) : IRequest<CardUpdateDto>;

public sealed class AddStampsValidator : AbstractValidator<AddStampsCommand>
{
    public AddStampsValidator()
    {
        RuleFor(x => x.CardId).GreaterThan(0);
        RuleFor(x => x.Count).InclusiveBetween(1, LoyaltyProgram.MaxStampsPerVisitLimit);
    }
}

public sealed class AddStampsHandler : IRequestHandler<AddStampsCommand, CardUpdateDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly INotificationService _notifications;
    private readonly TimeProvider _time;
    private readonly LoyaltyOptions _options;

    public AddStampsHandler(IAppDbContext db, IBusinessAccessService access, INotificationService notifications,
        TimeProvider time, IOptions<LoyaltyOptions> options)
    {
        _db = db;
        _access = access;
        _notifications = notifications;
        _time = time;
        _options = options.Value;
    }

    public async Task<CardUpdateDto> Handle(AddStampsCommand request, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var (card, member) = await VisitGuard.LoadAsync(_db, _access, request.CardId, now, ct);
        await _access.RequireOperationalAsync(card.BusinessId, ct);
        var branchId = await VisitGuard.BranchAsync(_db, card.BusinessId, request.BranchId, member, ct);

        var program = card.Program;
        if (program.MaxStampsPerDay > 0)
        {
            var dayStart = LocalDay.StartUtc(now, _options.UtcOffsetHours);
            var today = await _db.StampTransactions
                .Where(t => t.CardId == card.Id && t.Type == StampTransactionType.Stamp && !t.IsReversed && t.CreatedAt >= dayStart)
                .SumAsync(t => (int?)t.Count, ct) ?? 0;
            if (today + request.Count > program.MaxStampsPerDay)
                throw new AppException(Errors.DailyStampLimit, new { remainingToday = Math.Max(0, program.MaxStampsPerDay - today) });
        }

        var (added, reached) = card.AddStamps(request.Count, program, now);

        var tx = new StampTransaction
        {
            Card = card,
            BusinessId = card.BusinessId,
            ProgramId = program.Id,
            CustomerId = card.CustomerId,
            PerformedByUserId = member.UserId,
            BranchId = branchId,
            Type = StampTransactionType.Stamp,
            Count = added,
            StampsAfter = card.CurrentStamps,
            CyclesAfter = card.CompletedCycles,
            CreatedAt = now
        };
        _db.StampTransactions.Add(tx);

        _notifications.Add(card.CustomerId, NotificationType.StampEarned,
            "✅ تم إضافة ختم",
            $"حصلت على {added} ختم في {card.Business.Name}. رصيدك الآن {card.CurrentStamps}/{program.StampsRequired}.",
            new { businessId = card.BusinessId, cardId = card.Id });
        foreach (var stage in reached)
        {
            _notifications.Add(card.CustomerId, NotificationType.RewardUnlocked,
                "🎁 مكافأة جاهزة!",
                $"\"{stage.Title}\" جاهزة لك في {card.Business.Name}. اعرض رمزك للكاشير لاستلامها.",
                new { businessId = card.BusinessId, cardId = card.Id });
        }

        await VisitGuard.SaveAsync(_db, ct);
        await _notifications.PushPendingAsync(ct);

        var details = await ContractQueries.CardDetailsAsync(_db, card.Id, ct);
        return new CardUpdateDto(details, ContractMapping.ToTransactionDto(tx));
    }
}

// ════════════════════════════════════════════════════════════════════════════
// 3) REDEEM — POST /api/cards/{cardId}/redemptions
// ════════════════════════════════════════════════════════════════════════════

public sealed record RedeemRewardCommand(int CardId, int StageStampCount, int? BranchId) : IRequest<CardUpdateDto>;

public sealed class RedeemRewardValidator : AbstractValidator<RedeemRewardCommand>
{
    public RedeemRewardValidator()
    {
        RuleFor(x => x.CardId).GreaterThan(0);
        RuleFor(x => x.StageStampCount).GreaterThan(0);
    }
}

public sealed class RedeemRewardHandler : IRequestHandler<RedeemRewardCommand, CardUpdateDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly INotificationService _notifications;
    private readonly TimeProvider _time;

    public RedeemRewardHandler(IAppDbContext db, IBusinessAccessService access, INotificationService notifications, TimeProvider time)
    {
        _db = db;
        _access = access;
        _notifications = notifications;
        _time = time;
    }

    public async Task<CardUpdateDto> Handle(RedeemRewardCommand request, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var (card, member) = await VisitGuard.LoadAsync(_db, _access, request.CardId, now, ct);
        // Earned rewards stay redeemable when the subscription lapses — only the status matters.
        if (card.Business.Status != BusinessStatus.Active)
            throw new AppException(Errors.BusinessNotOperational);
        var branchId = await VisitGuard.BranchAsync(_db, card.BusinessId, request.BranchId, member, ct);

        var stage = card.Redeem(request.StageStampCount, card.Program);

        var tx = new StampTransaction
        {
            Card = card,
            BusinessId = card.BusinessId,
            ProgramId = card.ProgramId,
            CustomerId = card.CustomerId,
            PerformedByUserId = member.UserId,
            BranchId = branchId,
            Type = StampTransactionType.Redemption,
            StageStampCount = stage.StampThreshold,
            RewardTitle = stage.Title,
            StampsAfter = card.CurrentStamps,
            CyclesAfter = card.CompletedCycles,
            CreatedAt = now
        };
        _db.StampTransactions.Add(tx);

        _notifications.Add(card.CustomerId, NotificationType.RewardRedeemed,
            "🎉 تم استلام المكافأة",
            $"استلمت \"{stage.Title}\" من {card.Business.Name}. شكراً لولائك!",
            new { businessId = card.BusinessId, cardId = card.Id });

        await VisitGuard.SaveAsync(_db, ct);
        await _notifications.PushPendingAsync(ct);

        var details = await ContractQueries.CardDetailsAsync(_db, card.Id, ct);
        return new CardUpdateDto(details, ContractMapping.ToTransactionDto(tx));
    }
}

// ════════════════════════════════════════════════════════════════════════════
// 4) UNDO — POST /api/transactions/{id}/undo (stamps only, within 5 minutes)
// ════════════════════════════════════════════════════════════════════════════

public sealed record UndoTransactionCommand(int TransactionId) : IRequest<CardDetailsDto>;

public sealed class UndoTransactionHandler : IRequestHandler<UndoTransactionCommand, CardDetailsDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly INotificationService _notifications;
    private readonly TimeProvider _time;
    private readonly LoyaltyOptions _options;

    public UndoTransactionHandler(IAppDbContext db, IBusinessAccessService access, INotificationService notifications,
        TimeProvider time, IOptions<LoyaltyOptions> options)
    {
        _db = db;
        _access = access;
        _notifications = notifications;
        _time = time;
        _options = options.Value;
    }

    public async Task<CardDetailsDto> Handle(UndoTransactionCommand request, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var tx = await _db.StampTransactions.Include(t => t.Card)
            .FirstOrDefaultAsync(t => t.Id == request.TransactionId, ct)
            ?? throw new AppException(Errors.TransactionNotFound);

        var member = await _access.RequireRoleAsync(tx.BusinessId, BusinessRoles.AnyStaff, ct);
        if (member.Role == BusinessRole.Cashier && tx.PerformedByUserId != member.UserId)
            throw new AppException(Errors.Forbidden);

        if (tx.Type != StampTransactionType.Stamp || tx.IsReversed ||
            now - tx.CreatedAt > TimeSpan.FromMinutes(_options.UndoWindowMinutes))
            throw new AppException(Errors.UndoWindowExpired);

        var card = tx.Card;
        if (card.CompletedCycles != tx.CyclesAfter)
            throw new AppException(Errors.RevokeNotAllowed, new { reason = "card-restarted" });

        card.UndoStamps(tx.Count);
        tx.IsReversed = true;
        // An undone stamp must not keep the cooldown running, or the cashier cannot stamp the
        // correct amount until it expires.
        var lastStanding = await _db.StampTransactions
            .Where(t => t.CardId == card.Id && t.Id != tx.Id && !t.IsReversed &&
                        (t.Type == StampTransactionType.Stamp || (t.Type == StampTransactionType.Adjust && t.Count > 0)))
            .MaxAsync(t => (DateTime?)t.CreatedAt, ct);
        card.RestoreLastStampAt(lastStanding);
        _db.StampTransactions.Add(new StampTransaction
        {
            Card = card,
            BusinessId = tx.BusinessId,
            ProgramId = tx.ProgramId,
            CustomerId = tx.CustomerId,
            PerformedByUserId = member.UserId,
            BranchId = tx.BranchId,
            Type = StampTransactionType.Reversal,
            Count = tx.Count,
            StampsAfter = card.CurrentStamps,
            CyclesAfter = card.CompletedCycles,
            ReversedTransactionId = tx.Id,
            CreatedAt = now
        });

        _notifications.Add(tx.CustomerId, NotificationType.StampsRevoked,
            "تم إلغاء ختم",
            $"تم إلغاء {tx.Count} ختم من بطاقتك بسبب خطأ في الإدخال.",
            new { businessId = tx.BusinessId, cardId = card.Id });

        await VisitGuard.SaveAsync(_db, ct);
        await _notifications.PushPendingAsync(ct);
        return await ContractQueries.CardDetailsAsync(_db, card.Id, ct);
    }
}

// ════════════════════════════════════════════════════════════════════════════
// 5) ADJUST — owner/manager correction without the customer present
// ════════════════════════════════════════════════════════════════════════════

public sealed record AdjustStampsCommand(int BusinessId, int CustomerId, int ProgramId, int Quantity, string Note)
    : IRequest<CardUpdateDto>;

public sealed class AdjustStampsValidator : AbstractValidator<AdjustStampsCommand>
{
    public AdjustStampsValidator()
    {
        RuleFor(x => x.CustomerId).GreaterThan(0);
        RuleFor(x => x.ProgramId).GreaterThan(0);
        RuleFor(x => x.Quantity).NotEqual(0).InclusiveBetween(-30, 30);
        RuleFor(x => x.Note).NotEmpty().MaximumLength(200);
    }
}

public sealed class AdjustStampsHandler : IRequestHandler<AdjustStampsCommand, CardUpdateDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly INotificationService _notifications;
    private readonly TimeProvider _time;

    public AdjustStampsHandler(IAppDbContext db, IBusinessAccessService access, INotificationService notifications, TimeProvider time)
    {
        _db = db;
        _access = access;
        _notifications = notifications;
        _time = time;
    }

    public async Task<CardUpdateDto> Handle(AdjustStampsCommand request, CancellationToken ct)
    {
        var member = await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);
        var business = await _access.RequireOperationalAsync(request.BusinessId, ct);
        if (request.CustomerId == member.UserId)
            throw new AppException(Errors.SelfStampNotAllowed);

        var program = await _db.LoyaltyPrograms.Include(p => p.Rewards)
            .FirstOrDefaultAsync(p => p.Id == request.ProgramId && p.BusinessId == request.BusinessId, ct)
            ?? throw new AppException(Errors.ProgramNotFound);
        // Only this shop's own customers (they hold a card here) and never its own staff: an owner
        // must not be able to hand stamps to any user id, or to their cashiers.
        var isCustomer = await _db.LoyaltyCards.AnyAsync(c => c.BusinessId == request.BusinessId && c.CustomerId == request.CustomerId, ct);
        var isStaff = await _db.BusinessMembers.AnyAsync(m => m.BusinessId == request.BusinessId && m.UserId == request.CustomerId && m.IsActive, ct);
        if (!isCustomer || isStaff)
            throw new AppException(Errors.NotFound);

        var now = _time.GetUtcNow().UtcDateTime;
        var card = await CardFactory.GetOrCreateAsync(_db, request.CustomerId, program, now, ct);
        var applied = request.Quantity > 0
            ? card.GrantStamps(request.Quantity, program, now)
            : -card.RemoveStamps(-request.Quantity);

        var tx = new StampTransaction
        {
            Card = card,
            BusinessId = business.Id,
            ProgramId = program.Id,
            CustomerId = request.CustomerId,
            PerformedByUserId = member.UserId,
            Type = StampTransactionType.Adjust,
            Count = applied,
            StampsAfter = card.CurrentStamps,
            CyclesAfter = card.CompletedCycles,
            Note = request.Note.Trim(),
            CreatedAt = now
        };
        _db.StampTransactions.Add(tx);

        _notifications.Add(request.CustomerId, applied >= 0 ? NotificationType.StampEarned : NotificationType.StampsRevoked,
            "تعديل على بطاقتك",
            $"قام {business.Name} بتعديل رصيد أختامك ({(applied >= 0 ? "+" : "")}{applied}). الرصيد الآن {card.CurrentStamps}/{program.StampsRequired}.",
            new { businessId = business.Id, cardId = card.Id });

        await VisitGuard.SaveAsync(_db, ct);
        await _notifications.PushPendingAsync(ct);

        var details = await ContractQueries.CardDetailsAsync(_db, card.Id, ct);
        return new CardUpdateDto(details, ContractMapping.ToTransactionDto(tx));
    }
}
