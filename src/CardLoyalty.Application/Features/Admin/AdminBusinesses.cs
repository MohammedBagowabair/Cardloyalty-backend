using CardLoyalty.Application.Common.Behaviors;
using CardLoyalty.Application.Common.Options;
using CardLoyalty.Application.Features.Auth;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Application.Features.Admin;

public sealed record AdminBusinessListItemDto(
    int Id,
    string Name,
    string? LogoUrl,
    string CategoryNameAr,
    string CityNameAr,
    BusinessStatus Status,
    string OwnerName,
    string OwnerPhoneNumber,
    DateTime CreatedAt,
    DateTime? SubscriptionEndsAt);

public sealed record AdminSubscriptionDto(
    int Id,
    SubscriptionStatus Status,
    int? PlanId,
    string? PlanNameAr,
    DateTime StartsAt,
    DateTime EndsAt,
    decimal AmountPaidYer,
    string? PaymentReference,
    string? Notes,
    DateTime CreatedAt);

public sealed record AdminBusinessDetailsDto(
    int Id,
    string Name,
    string? Description,
    string? LogoUrl,
    string? CoverUrl,
    int CategoryId,
    string CategoryNameAr,
    int CityId,
    string CityNameAr,
    string? Address,
    double? Latitude,
    double? Longitude,
    string? PhoneNumber,
    BusinessStatus Status,
    string? StatusReason,
    DateTime? StatusChangedAt,
    DateTime? ApprovedAt,
    int OwnerUserId,
    string OwnerName,
    string OwnerPhoneNumber,
    int ProgramsCount,
    int StaffCount,
    int CustomersCount,
    int TotalStamps,
    IReadOnlyList<AdminSubscriptionDto> Subscriptions,
    DateTime CreatedAt);

// ── List ────────────────────────────────────────────────────────────────────

public sealed record AdminGetBusinessesQuery(BusinessStatus? Status, int? CityId, int? CategoryId, string? Search,
    int Page = 1, int PageSize = 20) : IRequest<PagedList<AdminBusinessListItemDto>>;

public sealed class AdminGetBusinessesHandler : IRequestHandler<AdminGetBusinessesQuery, PagedList<AdminBusinessListItemDto>>
{
    private readonly IAppDbContext _db;
    public AdminGetBusinessesHandler(IAppDbContext db) => _db = db;

    public Task<PagedList<AdminBusinessListItemDto>> Handle(AdminGetBusinessesQuery request, CancellationToken ct)
    {
        var q = _db.Businesses.AsNoTracking();
        if (request.Status is not null) q = q.Where(b => b.Status == request.Status);
        if (request.CityId is not null) q = q.Where(b => b.CityId == request.CityId);
        if (request.CategoryId is not null) q = q.Where(b => b.CategoryId == request.CategoryId);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            q = q.Where(b => b.Name.Contains(term) || b.Owner.FullName.Contains(term) || b.Owner.PhoneNumber.Contains(term));
        }

        return q.OrderBy(b => b.Status == BusinessStatus.PendingApproval ? 0 : 1)
            .ThenByDescending(b => b.CreatedAt)
            .Select(b => new AdminBusinessListItemDto(
                b.Id, b.Name,
                b.LogoFileId == null ? null : "/api/files/" + b.LogoFileId,
                b.Category.NameAr, b.City.NameAr, b.Status, b.Owner.FullName, b.Owner.PhoneNumber, b.CreatedAt,
                b.Subscriptions.Where(s => s.Status != SubscriptionStatus.Cancelled)
                    .OrderByDescending(s => s.EndsAt).Select(s => (DateTime?)s.EndsAt).FirstOrDefault()))
            .ToPagedListAsync(request.Page, request.PageSize, ct);
    }
}

// ── Details ─────────────────────────────────────────────────────────────────

public sealed record AdminGetBusinessQuery(int BusinessId) : IRequest<AdminBusinessDetailsDto>;

public sealed class AdminGetBusinessHandler : IRequestHandler<AdminGetBusinessQuery, AdminBusinessDetailsDto>
{
    private readonly IAppDbContext _db;
    public AdminGetBusinessHandler(IAppDbContext db) => _db = db;

    public async Task<AdminBusinessDetailsDto> Handle(AdminGetBusinessQuery request, CancellationToken ct)
    {
        var b = await _db.Businesses.AsNoTracking()
            .Include(x => x.Category).Include(x => x.City).Include(x => x.Owner)
            .FirstOrDefaultAsync(x => x.Id == request.BusinessId, ct)
            ?? throw new AppException(Errors.BusinessNotFound);

        var programs = await _db.LoyaltyPrograms.CountAsync(p => p.BusinessId == b.Id, ct);
        var staff = await _db.BusinessMembers.CountAsync(m => m.BusinessId == b.Id && m.IsActive, ct);
        var customers = await _db.LoyaltyCards.Where(c => c.BusinessId == b.Id).Select(c => c.CustomerId).Distinct().CountAsync(ct);
        var stamps = await _db.LoyaltyCards.Where(c => c.BusinessId == b.Id).SumAsync(c => (int?)c.TotalStampsEarned, ct) ?? 0;

        var subs = await _db.BusinessSubscriptions.AsNoTracking()
            .Where(s => s.BusinessId == b.Id)
            .OrderByDescending(s => s.EndsAt)
            .Select(s => new AdminSubscriptionDto(s.Id, s.Status, s.PlanId, s.Plan != null ? s.Plan.NameAr : null,
                s.StartsAt, s.EndsAt, s.AmountPaidYer, s.PaymentReference, s.Notes, s.CreatedAt))
            .ToListAsync(ct);

        return new AdminBusinessDetailsDto(
            b.Id, b.Name, b.Description, FileUrls.For(b.LogoFileId), FileUrls.For(b.CoverFileId),
            b.CategoryId, b.Category.NameAr, b.CityId, b.City.NameAr, b.Address, b.Latitude, b.Longitude,
            b.PhoneNumber, b.Status, b.StatusReason, b.StatusChangedAt, b.ApprovedAt,
            b.OwnerUserId, b.Owner.FullName, b.Owner.PhoneNumber,
            programs, staff, customers, stamps, subs, b.CreatedAt);
    }
}

// ── Status changes (approve / reject / suspend / reactivate) ────────────────

public enum BusinessStatusAction
{
    Approve = 1,
    Reject = 2,
    Suspend = 3,
    Reactivate = 4
}

public sealed record AdminChangeBusinessStatusCommand(int BusinessId, BusinessStatusAction Action, string? Reason)
    : IRequest<AdminBusinessDetailsDto>, IAuditedCommand;

public sealed class AdminChangeBusinessStatusValidator : AbstractValidator<AdminChangeBusinessStatusCommand>
{
    public AdminChangeBusinessStatusValidator()
    {
        RuleFor(x => x.Action).IsInEnum();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500)
            .When(x => x.Action is BusinessStatusAction.Reject or BusinessStatusAction.Suspend);
    }
}

public sealed class AdminChangeBusinessStatusHandler : IRequestHandler<AdminChangeBusinessStatusCommand, AdminBusinessDetailsDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly INotificationService _notifications;
    private readonly IMediator _mediator;
    private readonly TimeProvider _time;
    private readonly SubscriptionOptions _subscriptions;

    public AdminChangeBusinessStatusHandler(IAppDbContext db, ICurrentUser currentUser, INotificationService notifications,
        IMediator mediator, TimeProvider time, IOptions<SubscriptionOptions> subscriptions)
    {
        _db = db;
        _currentUser = currentUser;
        _notifications = notifications;
        _mediator = mediator;
        _time = time;
        _subscriptions = subscriptions.Value;
    }

    public async Task<AdminBusinessDetailsDto> Handle(AdminChangeBusinessStatusCommand request, CancellationToken ct)
    {
        var adminId = _currentUser.RequireUserId();
        var now = _time.GetUtcNow().UtcDateTime;

        var b = await _db.Businesses.FirstOrDefaultAsync(x => x.Id == request.BusinessId, ct)
                ?? throw new AppException(Errors.BusinessNotFound);
        var reason = request.Reason?.Trim() ?? string.Empty;

        // Suspending and reactivating are admin-only, whichever route the request came through.
        if (request.Action is BusinessStatusAction.Suspend or BusinessStatusAction.Reactivate &&
            _currentUser.PlatformRole != PlatformRole.Admin)
            throw new AppException(Errors.Forbidden);

        switch (request.Action)
        {
            case BusinessStatusAction.Approve:
                var firstApproval = b.ApprovedAt is null;
                b.Approve(adminId, now);
                if (firstApproval && !await _db.BusinessSubscriptions.AnyAsync(s => s.BusinessId == b.Id, ct))
                {
                    _db.BusinessSubscriptions.Add(new BusinessSubscription
                    {
                        BusinessId = b.Id,
                        Status = SubscriptionStatus.Trial,
                        StartsAt = now,
                        EndsAt = now.AddDays(_subscriptions.TrialDays),
                        Notes = "Free trial on approval"
                    });
                }
                _notifications.Add(b.OwnerUserId, NotificationType.BusinessApproved,
                    "🎉 تم قبول نشاطك التجاري",
                    $"تم تفعيل {b.Name}. أنشئ برنامج الولاء الأول وابدأ بختم بطاقات عملائك.",
                    new { businessId = b.Id });
                break;

            case BusinessStatusAction.Reject:
                b.Reject(adminId, reason, now);
                _notifications.Add(b.OwnerUserId, NotificationType.BusinessRejected,
                    "لم يتم قبول طلبك",
                    $"لم يتم قبول {b.Name}. السبب: {reason}. يمكنك تعديل البيانات وإعادة الإرسال.",
                    new { businessId = b.Id });
                break;

            case BusinessStatusAction.Suspend:
                b.Suspend(adminId, reason, now);
                _notifications.Add(b.OwnerUserId, NotificationType.BusinessSuspended,
                    "تم إيقاف نشاطك التجاري مؤقتاً",
                    $"تم إيقاف {b.Name}. السبب: {reason}. تواصل مع الدعم.",
                    new { businessId = b.Id });
                break;

            case BusinessStatusAction.Reactivate:
                b.Reactivate(adminId, now);
                _notifications.Add(b.OwnerUserId, NotificationType.BusinessApproved,
                    "تمت إعادة تفعيل نشاطك",
                    $"عاد {b.Name} للعمل.",
                    new { businessId = b.Id });
                break;

            default:
                throw new AppException(Errors.BusinessInvalidStatusChange);
        }

        await _db.SaveChangesAsync(ct);
        await _notifications.PushPendingAsync(ct);
        return await _mediator.Send(new AdminGetBusinessQuery(b.Id), ct);
    }
}

// ── Record a subscription payment ───────────────────────────────────────────

/// <summary>Extends a business subscription after an offline payment (cash / bank / wallet transfer).</summary>
public sealed record AdminAddSubscriptionCommand(int BusinessId, int PlanId, int Periods, decimal AmountPaidYer,
    string? PaymentReference, string? Notes) : IRequest<AdminSubscriptionDto>, IAuditedCommand;

public sealed class AdminAddSubscriptionValidator : AbstractValidator<AdminAddSubscriptionCommand>
{
    public AdminAddSubscriptionValidator()
    {
        RuleFor(x => x.PlanId).GreaterThan(0);
        RuleFor(x => x.Periods).InclusiveBetween(1, 24);
        RuleFor(x => x.AmountPaidYer).GreaterThanOrEqualTo(0);
        RuleFor(x => x.PaymentReference).MaximumLength(100);
        RuleFor(x => x.Notes).MaximumLength(500);
    }
}

public sealed class AdminAddSubscriptionHandler : IRequestHandler<AdminAddSubscriptionCommand, AdminSubscriptionDto>
{
    private readonly IAppDbContext _db;
    private readonly TimeProvider _time;

    public AdminAddSubscriptionHandler(IAppDbContext db, TimeProvider time)
    {
        _db = db;
        _time = time;
    }

    public async Task<AdminSubscriptionDto> Handle(AdminAddSubscriptionCommand request, CancellationToken ct)
    {
        if (!await _db.Businesses.AnyAsync(b => b.Id == request.BusinessId, ct))
            throw new AppException(Errors.BusinessNotFound);

        var plan = await _db.SubscriptionPlans.FirstOrDefaultAsync(p => p.Id == request.PlanId && p.IsActive, ct)
                   ?? throw new AppException(Errors.NotFound);

        // A double-submitted payment must not buy two periods: the same reference is recorded once.
        var reference = request.PaymentReference?.Trim();
        if (!string.IsNullOrEmpty(reference) &&
            await _db.BusinessSubscriptions.AnyAsync(s => s.BusinessId == request.BusinessId &&
                                                          s.PaymentReference == reference &&
                                                          s.Status != SubscriptionStatus.Cancelled, ct))
            throw new AppException(Errors.Validation, new Dictionary<string, string[]>
            {
                ["paymentReference"] = ["This payment is already recorded for this business."]
            });

        var now = _time.GetUtcNow().UtcDateTime;

        // New period starts when the current coverage ends (no lost days when renewing early).
        var currentEnd = await _db.BusinessSubscriptions
            .Where(s => s.BusinessId == request.BusinessId && s.Status != SubscriptionStatus.Cancelled && s.EndsAt > now)
            .OrderByDescending(s => s.EndsAt)
            .Select(s => (DateTime?)s.EndsAt)
            .FirstOrDefaultAsync(ct);

        var start = currentEnd ?? now;
        var sub = new BusinessSubscription
        {
            BusinessId = request.BusinessId,
            PlanId = plan.Id,
            Status = SubscriptionStatus.Active,
            StartsAt = start,
            EndsAt = start.AddDays(plan.DurationDays * request.Periods),
            AmountPaidYer = request.AmountPaidYer,
            PaymentReference = request.PaymentReference?.Trim(),
            Notes = request.Notes?.Trim()
        };
        _db.BusinessSubscriptions.Add(sub);
        await _db.SaveChangesAsync(ct);

        return new AdminSubscriptionDto(sub.Id, sub.Status, sub.PlanId, plan.NameAr, sub.StartsAt, sub.EndsAt,
            sub.AmountPaidYer, sub.PaymentReference, sub.Notes, sub.CreatedAt);
    }
}

public sealed record AdminCancelSubscriptionCommand(int BusinessId, int SubscriptionId) : IRequest<bool>, IAuditedCommand;

public sealed class AdminCancelSubscriptionHandler : IRequestHandler<AdminCancelSubscriptionCommand, bool>
{
    private readonly IAppDbContext _db;
    public AdminCancelSubscriptionHandler(IAppDbContext db) => _db = db;

    public async Task<bool> Handle(AdminCancelSubscriptionCommand request, CancellationToken ct)
    {
        var sub = await _db.BusinessSubscriptions
            .FirstOrDefaultAsync(s => s.Id == request.SubscriptionId && s.BusinessId == request.BusinessId, ct)
            ?? throw new AppException(Errors.NotFound);
        sub.Status = SubscriptionStatus.Cancelled;
        await _db.SaveChangesAsync(ct);
        return true;
    }
}
