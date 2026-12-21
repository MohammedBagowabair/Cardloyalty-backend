using CardLoyalty.Application.Common.Options;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Application.Common.Security;

public static class BusinessRoles
{
    public static readonly BusinessRole[] OwnerOnly = [BusinessRole.Owner];
    public static readonly BusinessRole[] Management = [BusinessRole.Owner, BusinessRole.Manager];
    public static readonly BusinessRole[] AnyStaff = [BusinessRole.Owner, BusinessRole.Manager, BusinessRole.Cashier];
}

/// <summary>
/// Business-level authorization. Membership is read from the database on every call (not from
/// the JWT), so removing a cashier takes effect immediately.
/// </summary>
public interface IBusinessAccessService
{
    /// <summary>Ensures the caller is an active member with one of the roles. Returns the membership.</summary>
    Task<BusinessMember> RequireRoleAsync(int businessId, BusinessRole[] roles, CancellationToken ct);

    /// <summary>Ensures the business is approved/active and (if enforced) has a running subscription.</summary>
    Task<Business> RequireOperationalAsync(int businessId, CancellationToken ct);

    Task<bool> HasActiveSubscriptionAsync(int businessId, CancellationToken ct);

    /// <summary>Active plan for limits, or null (trial / no plan = default limits).</summary>
    Task<SubscriptionPlan?> GetActivePlanAsync(int businessId, CancellationToken ct);
}

internal sealed class BusinessAccessService : IBusinessAccessService
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;
    private readonly SubscriptionOptions _subscriptions;

    public BusinessAccessService(IAppDbContext db, ICurrentUser currentUser, TimeProvider time,
        IOptions<SubscriptionOptions> subscriptions)
    {
        _db = db;
        _currentUser = currentUser;
        _time = time;
        _subscriptions = subscriptions.Value;
    }

    public async Task<BusinessMember> RequireRoleAsync(int businessId, BusinessRole[] roles, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();

        var member = await _db.BusinessMembers
            .FirstOrDefaultAsync(m => m.BusinessId == businessId && m.UserId == userId && m.IsActive, ct);

        if (member is null)
        {
            var exists = await _db.Businesses.AnyAsync(b => b.Id == businessId, ct);
            throw new AppException(exists ? Errors.NotBusinessMember : Errors.BusinessNotFound);
        }

        if (!roles.Contains(member.Role))
            throw new AppException(Errors.Forbidden);

        return member;
    }

    public async Task<Business> RequireOperationalAsync(int businessId, CancellationToken ct)
    {
        var business = await _db.Businesses.FirstOrDefaultAsync(b => b.Id == businessId, ct)
            ?? throw new AppException(Errors.BusinessNotFound);

        if (business.Status != BusinessStatus.Active)
            throw new AppException(Errors.BusinessNotOperational, new { status = business.Status });

        if (_subscriptions.Enforce && !await HasActiveSubscriptionAsync(businessId, ct))
            throw new AppException(Errors.SubscriptionExpired);

        return business;
    }

    public Task<bool> HasActiveSubscriptionAsync(int businessId, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        return _db.BusinessSubscriptions.AnyAsync(s =>
            s.BusinessId == businessId &&
            s.Status != SubscriptionStatus.Cancelled &&
            s.StartsAt <= now && s.EndsAt > now, ct);
    }

    public async Task<SubscriptionPlan?> GetActivePlanAsync(int businessId, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        return await _db.BusinessSubscriptions
            .Where(s => s.BusinessId == businessId &&
                        s.Status != SubscriptionStatus.Cancelled &&
                        s.StartsAt <= now && s.EndsAt > now &&
                        s.PlanId != null)
            .OrderByDescending(s => s.EndsAt)
            .Select(s => s.Plan)
            .FirstOrDefaultAsync(ct);
    }
}
