using CardLoyalty.Domain.Common;
using CardLoyalty.Domain.Enums;
using CardLoyalty.Domain.Exceptions;

namespace CardLoyalty.Domain.Entities;

public class Business : AuditableEntity
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int CategoryId { get; set; }
    public int CityId { get; set; }
    public string? Address { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? PhoneNumber { get; set; }
    public int? LogoFileId { get; set; }
    public int? CoverFileId { get; set; }
    public int OwnerUserId { get; set; }

    public BusinessStatus Status { get; private set; } = BusinessStatus.PendingApproval;
    public string? StatusReason { get; private set; }
    public DateTime? StatusChangedAt { get; private set; }
    public int? StatusChangedByUserId { get; private set; }
    public DateTime? ApprovedAt { get; private set; }

    public Category Category { get; set; } = null!;
    public City City { get; set; } = null!;
    public User Owner { get; set; } = null!;
    public MediaFile? LogoFile { get; set; }
    public MediaFile? CoverFile { get; set; }
    public ICollection<BusinessMember> Members { get; set; } = new List<BusinessMember>();
    public ICollection<Branch> Branches { get; set; } = new List<Branch>();
    public ICollection<LoyaltyProgram> Programs { get; set; } = new List<LoyaltyProgram>();
    public ICollection<BusinessSubscription> Subscriptions { get; set; } = new List<BusinessSubscription>();

    public void Approve(int adminUserId, DateTime nowUtc)
    {
        if (Status is not (BusinessStatus.PendingApproval or BusinessStatus.Rejected))
            throw new AppException(Errors.BusinessInvalidStatusChange);
        Status = BusinessStatus.Active;
        StatusReason = null;
        ApprovedAt ??= nowUtc;
        Stamp(adminUserId, nowUtc);
    }

    public void Reject(int adminUserId, string reason, DateTime nowUtc)
    {
        if (Status != BusinessStatus.PendingApproval)
            throw new AppException(Errors.BusinessInvalidStatusChange);
        Status = BusinessStatus.Rejected;
        StatusReason = reason;
        Stamp(adminUserId, nowUtc);
    }

    public void Suspend(int adminUserId, string reason, DateTime nowUtc)
    {
        if (Status != BusinessStatus.Active)
            throw new AppException(Errors.BusinessInvalidStatusChange);
        Status = BusinessStatus.Suspended;
        StatusReason = reason;
        Stamp(adminUserId, nowUtc);
    }

    public void Reactivate(int adminUserId, DateTime nowUtc)
    {
        if (Status != BusinessStatus.Suspended)
            throw new AppException(Errors.BusinessInvalidStatusChange);
        Status = BusinessStatus.Active;
        StatusReason = null;
        Stamp(adminUserId, nowUtc);
    }

    /// <summary>After a rejection the owner can fix details and resubmit for review.</summary>
    public void Resubmit(DateTime nowUtc)
    {
        if (Status != BusinessStatus.Rejected)
            throw new AppException(Errors.BusinessInvalidStatusChange);
        Status = BusinessStatus.PendingApproval;
        StatusChangedAt = nowUtc;
    }

    private void Stamp(int userId, DateTime nowUtc)
    {
        StatusChangedAt = nowUtc;
        StatusChangedByUserId = userId;
    }
}

public class BusinessMember : AuditableEntity
{
    public int BusinessId { get; set; }
    public int UserId { get; set; }
    public BusinessRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Limits a cashier to one branch; null = every branch.</summary>
    public int? BranchId { get; set; }

    public Business Business { get; set; } = null!;
    public User User { get; set; } = null!;
    public Branch? Branch { get; set; }
}

/// <summary>A location of a business. Every business gets a main branch when registered.</summary>
public class Branch : AuditableEntity
{
    public int BusinessId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    /// <summary>Removed branches stay for history (transactions point at them).</summary>
    public bool IsActive { get; set; } = true;

    public Business Business { get; set; } = null!;
}

public class SubscriptionPlan : AuditableEntity
{
    public string NameAr { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    /// <summary>Price in Yemeni Rial for one period.</summary>
    public decimal PriceYer { get; set; }
    public int DurationDays { get; set; }
    public int MaxPrograms { get; set; }
    public int MaxStaff { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
}

/// <summary>
/// A paid (or trial) period for a business. Payments are collected offline (cash / transfer)
/// and recorded by the platform team — no payment gateway in v1.
/// </summary>
public class BusinessSubscription : AuditableEntity
{
    public int BusinessId { get; set; }
    public int? PlanId { get; set; }
    public SubscriptionStatus Status { get; set; }
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public decimal AmountPaidYer { get; set; }
    public string? PaymentReference { get; set; }
    public string? Notes { get; set; }

    public Business Business { get; set; } = null!;
    public SubscriptionPlan? Plan { get; set; }

    public bool CoversDate(DateTime nowUtc) =>
        Status != SubscriptionStatus.Cancelled && StartsAt <= nowUtc && EndsAt > nowUtc;
}
