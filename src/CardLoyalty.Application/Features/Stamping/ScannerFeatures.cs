using CardLoyalty.Application.Common.Options;
using CardLoyalty.Application.Common.Security;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Application.Features.Stamping;

// ════════════════════════════════════════════════════════════════════════════
// 1) SCAN — cashier scans the customer's QR and sees what can be done (read-only)
// ════════════════════════════════════════════════════════════════════════════

public sealed record ScanCardDto(
    int? CardId,
    int ProgramId,
    string ProgramName,
    int StampsRequired,
    int CurrentStamps,
    int CompletedCycles,
    int MaxStampsPerVisit,
    DateTime? LastStampAt,
    bool CanStampNow,
    int? BlockedReasonCode,
    DateTime? NextStampAllowedAt,
    int StampsToday,
    int MaxStampsPerDay);

public sealed record ScanRewardDto(int RewardId, int ProgramId, string Title, int StampThreshold, DateTime UnlockedAt, DateTime? ExpiresAt);

public sealed record ScanResultDto(
    CustomerInfoDto Customer,
    DateTime QrExpiresAt,
    IReadOnlyList<ScanCardDto> Programs,
    IReadOnlyList<ScanRewardDto> AvailableRewards);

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
        var dayStart = LocalClock.StartOfLocalDayUtc(now, _options.UtcOffsetHours);

        var programs = await _db.LoyaltyPrograms.AsNoTracking()
            .Where(p => p.BusinessId == request.BusinessId && p.IsActive)
            .OrderBy(p => p.Id)
            .ToListAsync(ct);

        var cards = await _db.LoyaltyCards.AsNoTracking()
            .Where(c => c.BusinessId == request.BusinessId && c.CustomerId == customer.Id)
            .ToListAsync(ct);

        var todayByCard = await _db.StampTransactions.AsNoTracking()
            .Where(t => t.BusinessId == request.BusinessId && t.CustomerId == customer.Id &&
                        t.Type == StampTransactionType.Earn && !t.IsRevoked && t.CreatedAt >= dayStart)
            .GroupBy(t => t.CardId)
            .Select(g => new { CardId = g.Key, Sum = g.Sum(t => t.Quantity) })
            .ToDictionaryAsync(x => x.CardId, x => x.Sum, ct);

        var items = programs.Select(p =>
        {
            var card = cards.FirstOrDefault(c => c.ProgramId == p.Id);
            var today = card is null ? 0 : todayByCard.GetValueOrDefault(card.Id);
            var verdict = StampRules.Evaluate(p, card, today, 1, now, _options.UtcOffsetHours);
            return new ScanCardDto(
                card?.Id, p.Id, p.Name, p.StampsRequired,
                card?.CurrentStamps ?? 0, card?.CompletedCycles ?? 0,
                p.MaxStampsPerVisit, card?.LastStampAt,
                verdict.Allowed, verdict.Error?.Code, verdict.NextAllowedAt,
                today, p.MaxStampsPerDay);
        }).ToList();

        var rewards = await _db.CustomerRewards.AsNoTracking()
            .Where(r => r.BusinessId == request.BusinessId && r.CustomerId == customer.Id &&
                        r.Status == RewardStatus.Available && (r.ExpiresAt == null || r.ExpiresAt > now))
            .OrderBy(r => r.UnlockedAt)
            .Select(r => new ScanRewardDto(r.Id, r.Card.ProgramId, r.Title, r.StampThreshold, r.UnlockedAt, r.ExpiresAt))
            .ToListAsync(ct);

        return new ScanResultDto(StampQueries.ToCustomerInfo(customer), payload.ExpiresAt, items, rewards);
    }
}

// ════════════════════════════════════════════════════════════════════════════
// 2) ADD STAMPS — consumes the QR nonce (one stamp action per QR per business)
// ════════════════════════════════════════════════════════════════════════════

public sealed record AddStampsCommand(int BusinessId, string QrToken, int ProgramId, int Quantity, string? Note)
    : IRequest<StampResultDto>;

public sealed class AddStampsValidator : AbstractValidator<AddStampsCommand>
{
    public AddStampsValidator()
    {
        RuleFor(x => x.QrToken).NotEmpty().MaximumLength(512);
        RuleFor(x => x.ProgramId).GreaterThan(0);
        RuleFor(x => x.Quantity).InclusiveBetween(1, 10);
        RuleFor(x => x.Note).MaximumLength(200);
    }
}

public sealed class AddStampsHandler : IRequestHandler<AddStampsCommand, StampResultDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly IQrTokenService _qr;
    private readonly INotificationService _notifications;
    private readonly TimeProvider _time;
    private readonly LoyaltyOptions _options;

    public AddStampsHandler(IAppDbContext db, IBusinessAccessService access, IQrTokenService qr,
        INotificationService notifications, TimeProvider time, IOptions<LoyaltyOptions> options)
    {
        _db = db;
        _access = access;
        _qr = qr;
        _notifications = notifications;
        _time = time;
        _options = options.Value;
    }

    public async Task<StampResultDto> Handle(AddStampsCommand request, CancellationToken ct)
    {
        var member = await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.AnyStaff, ct);
        var business = await _access.RequireOperationalAsync(request.BusinessId, ct);

        var payload = _qr.Validate(request.QrToken);
        if (payload.UserId == member.UserId)
            throw new AppException(Errors.SelfStampNotAllowed);

        // Idempotency: the same QR can stamp only once at this business. A retried request
        // (same program, cashier, quantity) returns the original result instead of failing.
        var previous = await _db.StampTransactions.AsNoTracking()
            .FirstOrDefaultAsync(t => t.BusinessId == request.BusinessId && t.QrNonce == payload.Nonce, ct);
        if (previous is not null)
        {
            if (previous.ProgramId == request.ProgramId && previous.PerformedByUserId == member.UserId &&
                previous.Quantity == request.Quantity && !previous.IsRevoked)
                return await BuildReplayAsync(previous, ct);
            throw new AppException(Errors.QrAlreadyUsed);
        }

        var customer = await _db.Users.FirstOrDefaultAsync(u => u.Id == payload.UserId, ct)
                       ?? throw new AppException(Errors.QrInvalid);
        if (!customer.IsActive)
            throw new AppException(Errors.CustomerInactive);

        var program = await _db.LoyaltyPrograms.Include(p => p.Rewards)
            .FirstOrDefaultAsync(p => p.Id == request.ProgramId && p.BusinessId == request.BusinessId, ct)
            ?? throw new AppException(Errors.ProgramNotFound);
        if (!program.IsActive)
            throw new AppException(Errors.ProgramInactive);
        if (request.Quantity > program.MaxStampsPerVisit)
            throw new AppException(Errors.InvalidStampQuantity, new { max = program.MaxStampsPerVisit });

        var now = _time.GetUtcNow().UtcDateTime;

        var card = await _db.LoyaltyCards
            .FirstOrDefaultAsync(c => c.ProgramId == program.Id && c.CustomerId == customer.Id, ct);
        var stampsToday = 0;
        if (card is null)
        {
            card = new LoyaltyCard
            {
                ProgramId = program.Id,
                BusinessId = business.Id,
                CustomerId = customer.Id,
                CreatedAt = now
            };
            _db.LoyaltyCards.Add(card);
        }
        else
        {
            stampsToday = await StampQueries.StampsTodayAsync(_db, card.Id, now, _options, ct);
        }

        var verdict = StampRules.Evaluate(program, card, stampsToday, request.Quantity, now, _options.UtcOffsetHours);
        if (!verdict.Allowed)
            throw new AppException(verdict.Error!, new { nextAllowedAt = verdict.NextAllowedAt, remainingToday = verdict.RemainingToday });

        var stampsBefore = card.CurrentStamps;
        var cyclesBefore = card.CompletedCycles;
        var lastStampBefore = card.LastStampAt;
        var unlocked = card.AddStamps(request.Quantity, program, now);

        var tx = new StampTransaction
        {
            Card = card,
            BusinessId = business.Id,
            ProgramId = program.Id,
            CustomerId = customer.Id,
            PerformedByUserId = member.UserId,
            Type = StampTransactionType.Earn,
            Quantity = request.Quantity,
            StampsBefore = stampsBefore,
            StampsAfter = card.CurrentStamps,
            CyclesBefore = cyclesBefore,
            CyclesAfter = card.CompletedCycles,
            LastStampAtBefore = lastStampBefore,
            QrNonce = payload.Nonce,
            Note = request.Note?.Trim(),
            CreatedAt = now
        };
        _db.StampTransactions.Add(tx);

        _notifications.Add(customer.Id, NotificationType.StampEarned,
            "✅ تم إضافة ختم",
            $"حصلت على {request.Quantity} ختم في {business.Name}. رصيدك الآن {card.CurrentStamps}/{program.StampsRequired}.",
            new { businessId = business.Id, programId = program.Id });

        var rewards = StampQueries.CreateRewards(_db, _notifications, card, program, tx, unlocked, business.Name, now);

        await SaveAsync(payload.Nonce, ct);
        await _notifications.PushPendingAsync(ct);

        return new StampResultDto(
            tx.Id, false, StampQueries.ToCustomerInfo(customer), card.Id, program.Id, program.Name,
            request.Quantity, card.CurrentStamps, program.StampsRequired, card.CompletedCycles,
            rewards.Select(r => new UnlockedRewardDto(r.Id, r.Title, r.StampThreshold, r.CycleNumber, r.ExpiresAt)).ToList());
    }

    private async Task SaveAsync(string nonce, CancellationToken ct)
    {
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new AppException(Errors.ConcurrencyConflict);
        }
        catch (DbUpdateException)
        {
            // Unique index hit: the same QR was used concurrently, or the card was created
            // by a parallel request. Either way the client should rescan.
            throw new AppException(Errors.QrAlreadyUsed);
        }
    }

    private async Task<StampResultDto> BuildReplayAsync(StampTransaction previous, CancellationToken ct)
    {
        var card = await _db.LoyaltyCards.AsNoTracking()
            .Include(c => c.Program).Include(c => c.Customer)
            .FirstAsync(c => c.Id == previous.CardId, ct);

        var unlocked = await _db.CustomerRewards.AsNoTracking()
            .Where(r => r.SourceTransactionId == previous.Id)
            .Select(r => new UnlockedRewardDto(r.Id, r.Title, r.StampThreshold, r.CycleNumber, r.ExpiresAt))
            .ToListAsync(ct);

        return new StampResultDto(
            previous.Id, true, StampQueries.ToCustomerInfo(card.Customer), card.Id, card.ProgramId, card.Program.Name,
            previous.Quantity, card.CurrentStamps, card.Program.StampsRequired, card.CompletedCycles, unlocked);
    }
}

// ════════════════════════════════════════════════════════════════════════════
// 3) REDEEM — customer presents QR, cashier hands over the reward
// ════════════════════════════════════════════════════════════════════════════

public sealed record RedeemResultDto(int RewardId, string Title, CustomerInfoDto Customer, DateTime RedeemedAt);

public sealed record RedeemRewardCommand(int BusinessId, int RewardId, string QrToken) : IRequest<RedeemResultDto>;

public sealed class RedeemRewardValidator : AbstractValidator<RedeemRewardCommand>
{
    public RedeemRewardValidator()
    {
        RuleFor(x => x.RewardId).GreaterThan(0);
        RuleFor(x => x.QrToken).NotEmpty().MaximumLength(512);
    }
}

public sealed class RedeemRewardHandler : IRequestHandler<RedeemRewardCommand, RedeemResultDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly IQrTokenService _qr;
    private readonly INotificationService _notifications;
    private readonly TimeProvider _time;

    public RedeemRewardHandler(IAppDbContext db, IBusinessAccessService access, IQrTokenService qr,
        INotificationService notifications, TimeProvider time)
    {
        _db = db;
        _access = access;
        _qr = qr;
        _notifications = notifications;
        _time = time;
    }

    public async Task<RedeemResultDto> Handle(RedeemRewardCommand request, CancellationToken ct)
    {
        var member = await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.AnyStaff, ct);

        // Earned rewards stay redeemable even if the subscription lapsed — only status matters.
        var business = await _db.Businesses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == request.BusinessId, ct)
                       ?? throw new AppException(Errors.BusinessNotFound);
        if (business.Status != BusinessStatus.Active)
            throw new AppException(Errors.BusinessNotOperational);

        var payload = _qr.Validate(request.QrToken);
        if (payload.UserId == member.UserId)
            throw new AppException(Errors.SelfStampNotAllowed);

        var reward = await _db.CustomerRewards
            .FirstOrDefaultAsync(r => r.Id == request.RewardId && r.BusinessId == request.BusinessId, ct)
            ?? throw new AppException(Errors.RewardNotFound);

        if (reward.CustomerId != payload.UserId)
            throw new AppException(Errors.RewardWrongCustomer);

        var now = _time.GetUtcNow().UtcDateTime;
        reward.Redeem(member.UserId, now);

        _notifications.Add(reward.CustomerId, NotificationType.RewardRedeemed,
            "🎉 تم استلام المكافأة",
            $"استلمت \"{reward.Title}\" من {business.Name}. شكراً لولائك!",
            new { businessId = business.Id, rewardId = reward.Id });

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new AppException(Errors.RewardNotAvailable);
        }
        await _notifications.PushPendingAsync(ct);

        var customer = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == reward.CustomerId, ct);
        return new RedeemResultDto(reward.Id, reward.Title, StampQueries.ToCustomerInfo(customer), now);
    }
}

// ════════════════════════════════════════════════════════════════════════════
// 4) REVOKE — undo a mistaken stamp (latest transaction on the card only)
// ════════════════════════════════════════════════════════════════════════════

public sealed record RevokeResultDto(int TransactionId, int CardId, int CurrentStamps, int CompletedCycles, int CancelledRewards);

public sealed record RevokeStampCommand(int BusinessId, int TransactionId, string Reason) : IRequest<RevokeResultDto>;

public sealed class RevokeStampValidator : AbstractValidator<RevokeStampCommand>
{
    public RevokeStampValidator()
    {
        RuleFor(x => x.TransactionId).GreaterThan(0);
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(200);
    }
}

public sealed class RevokeStampHandler : IRequestHandler<RevokeStampCommand, RevokeResultDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly INotificationService _notifications;
    private readonly TimeProvider _time;
    private readonly LoyaltyOptions _options;

    public RevokeStampHandler(IAppDbContext db, IBusinessAccessService access, INotificationService notifications,
        TimeProvider time, IOptions<LoyaltyOptions> options)
    {
        _db = db;
        _access = access;
        _notifications = notifications;
        _time = time;
        _options = options.Value;
    }

    public async Task<RevokeResultDto> Handle(RevokeStampCommand request, CancellationToken ct)
    {
        var member = await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.AnyStaff, ct);
        var now = _time.GetUtcNow().UtcDateTime;

        var tx = await _db.StampTransactions.Include(t => t.Card)
            .FirstOrDefaultAsync(t => t.Id == request.TransactionId && t.BusinessId == request.BusinessId, ct)
            ?? throw new AppException(Errors.TransactionNotFound);

        if (tx.IsRevoked || tx.Type != StampTransactionType.Earn)
            throw new AppException(Errors.RevokeNotAllowed, new { reason = "already-revoked-or-not-earn" });

        var age = now - tx.CreatedAt;
        if (member.Role == BusinessRole.Cashier)
        {
            if (tx.PerformedByUserId != member.UserId || age > TimeSpan.FromMinutes(_options.CashierRevokeWindowMinutes))
                throw new AppException(Errors.RevokeNotAllowed, new { reason = "cashier-window" });
        }
        else if (age > TimeSpan.FromHours(_options.ManagerRevokeWindowHours))
        {
            throw new AppException(Errors.RevokeNotAllowed, new { reason = "manager-window" });
        }

        var latestId = await _db.StampTransactions
            .Where(t => t.CardId == tx.CardId && !t.IsRevoked)
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .Select(t => t.Id)
            .FirstAsync(ct);
        if (latestId != tx.Id)
            throw new AppException(Errors.RevokeNotAllowed, new { reason = "not-latest" });

        var rewards = await _db.CustomerRewards.Where(r => r.SourceTransactionId == tx.Id).ToListAsync(ct);
        if (rewards.Any(r => r.Status != RewardStatus.Available))
            throw new AppException(Errors.RevokeNotAllowed, new { reason = "reward-already-used" });

        foreach (var r in rewards)
            r.Cancel(now);

        tx.Card.RestoreSnapshot(tx.StampsBefore, tx.CyclesBefore, tx.Quantity, tx.LastStampAtBefore);
        tx.IsRevoked = true;
        tx.RevokedAt = now;
        tx.RevokedByUserId = member.UserId;
        tx.RevokeReason = request.Reason.Trim();

        _notifications.Add(tx.CustomerId, NotificationType.StampsRevoked,
            "تم إلغاء ختم",
            $"تم إلغاء {tx.Quantity} ختم من بطاقتك. السبب: {tx.RevokeReason}",
            new { businessId = tx.BusinessId, programId = tx.ProgramId });

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new AppException(Errors.ConcurrencyConflict);
        }
        await _notifications.PushPendingAsync(ct);

        return new RevokeResultDto(tx.Id, tx.CardId, tx.Card.CurrentStamps, tx.Card.CompletedCycles, rewards.Count);
    }
}

// ════════════════════════════════════════════════════════════════════════════
// 5) ADJUST — owner/manager manual correction without the customer present
// ════════════════════════════════════════════════════════════════════════════

public sealed record AdjustStampsCommand(int BusinessId, int CustomerId, int ProgramId, int Quantity, string Note)
    : IRequest<StampResultDto>;

public sealed class AdjustStampsValidator : AbstractValidator<AdjustStampsCommand>
{
    public AdjustStampsValidator()
    {
        RuleFor(x => x.CustomerId).GreaterThan(0);
        RuleFor(x => x.ProgramId).GreaterThan(0);
        RuleFor(x => x.Quantity).NotEqual(0).InclusiveBetween(-50, 50);
        RuleFor(x => x.Note).NotEmpty().MaximumLength(200);
    }
}

public sealed class AdjustStampsHandler : IRequestHandler<AdjustStampsCommand, StampResultDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly INotificationService _notifications;
    private readonly TimeProvider _time;

    public AdjustStampsHandler(IAppDbContext db, IBusinessAccessService access, INotificationService notifications,
        TimeProvider time)
    {
        _db = db;
        _access = access;
        _notifications = notifications;
        _time = time;
    }

    public async Task<StampResultDto> Handle(AdjustStampsCommand request, CancellationToken ct)
    {
        var member = await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);
        var business = await _access.RequireOperationalAsync(request.BusinessId, ct);

        if (request.CustomerId == member.UserId)
            throw new AppException(Errors.SelfStampNotAllowed);

        var customer = await _db.Users.FirstOrDefaultAsync(u => u.Id == request.CustomerId, ct)
                       ?? throw new AppException(Errors.NotFound);

        var program = await _db.LoyaltyPrograms.Include(p => p.Rewards)
            .FirstOrDefaultAsync(p => p.Id == request.ProgramId && p.BusinessId == request.BusinessId, ct)
            ?? throw new AppException(Errors.ProgramNotFound);

        var now = _time.GetUtcNow().UtcDateTime;
        var card = await _db.LoyaltyCards
            .FirstOrDefaultAsync(c => c.ProgramId == program.Id && c.CustomerId == customer.Id, ct);

        if (card is null)
        {
            if (request.Quantity < 0)
                throw new AppException(Errors.NotFound);
            card = new LoyaltyCard { ProgramId = program.Id, BusinessId = business.Id, CustomerId = customer.Id, CreatedAt = now };
            _db.LoyaltyCards.Add(card);
        }

        var stampsBefore = card.CurrentStamps;
        var cyclesBefore = card.CompletedCycles;
        var lastStampBefore = card.LastStampAt;

        IReadOnlyList<UnlockedStage> unlocked = [];
        int applied;
        if (request.Quantity > 0)
        {
            unlocked = card.AddStamps(request.Quantity, program, now);
            applied = request.Quantity;
        }
        else
        {
            applied = -card.RemoveStamps(-request.Quantity);
        }

        var tx = new StampTransaction
        {
            Card = card,
            BusinessId = business.Id,
            ProgramId = program.Id,
            CustomerId = customer.Id,
            PerformedByUserId = member.UserId,
            Type = StampTransactionType.Adjust,
            Quantity = applied,
            StampsBefore = stampsBefore,
            StampsAfter = card.CurrentStamps,
            CyclesBefore = cyclesBefore,
            CyclesAfter = card.CompletedCycles,
            LastStampAtBefore = lastStampBefore,
            Note = request.Note.Trim(),
            CreatedAt = now
        };
        _db.StampTransactions.Add(tx);

        _notifications.Add(customer.Id, applied >= 0 ? NotificationType.StampEarned : NotificationType.StampsRevoked,
            "تعديل على بطاقتك",
            $"قام {business.Name} بتعديل رصيد أختامك ({(applied >= 0 ? "+" : "")}{applied}). الرصيد الآن {card.CurrentStamps}/{program.StampsRequired}.",
            new { businessId = business.Id, programId = program.Id });

        var rewards = StampQueries.CreateRewards(_db, _notifications, card, program, tx, unlocked, business.Name, now);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new AppException(Errors.ConcurrencyConflict);
        }
        await _notifications.PushPendingAsync(ct);

        return new StampResultDto(
            tx.Id, false, StampQueries.ToCustomerInfo(customer), card.Id, program.Id, program.Name,
            applied, card.CurrentStamps, program.StampsRequired, card.CompletedCycles,
            rewards.Select(r => new UnlockedRewardDto(r.Id, r.Title, r.StampThreshold, r.CycleNumber, r.ExpiresAt)).ToList());
    }
}
