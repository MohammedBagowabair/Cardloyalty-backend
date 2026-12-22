using CardLoyalty.Application.Common.Security;
using CardLoyalty.Domain.Common;

namespace CardLoyalty.Application.Features.Businesses;

internal static class StaffLoad
{
    /// <summary>Staff limit (owner not counted) when the business has no paid plan.</summary>
    public const int DefaultMaxStaff = 3;

    public static async Task EnsureStaffSlotAsync(IAppDbContext db, IBusinessAccessService access, int businessId, CancellationToken ct)
    {
        var plan = await access.GetActivePlanAsync(businessId, ct);
        var maxStaff = plan?.MaxStaff ?? DefaultMaxStaff;
        var staffCount = await db.BusinessMembers.CountAsync(m =>
            m.BusinessId == businessId && m.IsActive && m.Role != BusinessRole.Owner, ct);
        if (staffCount >= maxStaff)
            throw new AppException(Errors.PlanLimitReached, new { maxStaff });
    }

    public static async Task<BusinessMember> MemberAsync(IAppDbContext db, int memberId, CancellationToken ct) =>
        await db.BusinessMembers.Include(m => m.User).FirstOrDefaultAsync(m => m.Id == memberId, ct)
        ?? throw new AppException(Errors.MemberNotFound);

    /// <summary>Owners manage everyone but themselves; managers manage cashiers only.</summary>
    public static void EnsureCanManage(BusinessMember me, BusinessMember target)
    {
        if (target.Role == BusinessRole.Owner)
            throw new AppException(Errors.CannotModifyOwner);
        if (me.Role == BusinessRole.Manager && target.Role != BusinessRole.Cashier)
            throw new AppException(Errors.Forbidden);
    }
}

// ── GET /api/businesses/{id}/staff ──────────────────────────────────────────

public sealed record GetStaffQuery(int BusinessId) : IRequest<List<StaffMemberDto>>;

public sealed class GetStaffHandler : IRequestHandler<GetStaffQuery, List<StaffMemberDto>>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public GetStaffHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<List<StaffMemberDto>> Handle(GetStaffQuery request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);
        var members = await _db.BusinessMembers.AsNoTracking().Include(m => m.User)
            .Where(m => m.BusinessId == request.BusinessId)
            .OrderBy(m => m.Role).ThenBy(m => m.Id)
            .ToListAsync(ct);
        return members.Select(ContractMapping.ToStaffDto).ToList();
    }
}

// ── POST /api/businesses/{id}/staff — add a cashier by phone ────────────────

/// <summary>
/// Adds a cashier (or manager) by phone. A phone that never signed in gets a pre-created
/// account; the person activates it simply by signing in with OTP.
/// </summary>
public sealed record AddStaffCommand(int BusinessId, string Name, string Phone, int? BranchId, BusinessRole Role = BusinessRole.Cashier)
    : IRequest<StaffMemberDto>;

public sealed class AddStaffValidator : AbstractValidator<AddStaffCommand>
{
    public AddStaffValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(30);
        RuleFor(x => x.Role).Must(r => r is BusinessRole.Manager or BusinessRole.Cashier).WithMessage("Role must be Manager or Cashier.");
    }
}

public sealed class AddStaffHandler : IRequestHandler<AddStaffCommand, StaffMemberDto>
{

    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly INotificationService _notifications;

    public AddStaffHandler(IAppDbContext db, IBusinessAccessService access, INotificationService notifications)
    {
        _db = db;
        _access = access;
        _notifications = notifications;
    }

    public async Task<StaffMemberDto> Handle(AddStaffCommand request, CancellationToken ct)
    {
        var me = await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);
        if (me.Role == BusinessRole.Manager && request.Role != BusinessRole.Cashier)
            throw new AppException(Errors.Forbidden);
        if (!PhoneNumber.TryNormalize(request.Phone, out var phone))
            throw new AppException(Errors.InvalidPhone);
        if (request.BranchId is not null &&
            !await _db.Branches.AnyAsync(b => b.Id == request.BranchId && b.BusinessId == request.BusinessId && b.IsActive, ct))
            throw new AppException(Errors.BranchNotFound);

        // "Already a member" is the more useful answer, so it is checked before the plan limit.
        var user = await _db.Users.FirstOrDefaultAsync(u => u.PhoneNumber == phone, ct);
        if (user is not null)
        {
            if (!user.IsActive)
                throw new AppException(Errors.UserInactive);
            if (await _db.BusinessMembers.AnyAsync(m => m.BusinessId == request.BusinessId && m.UserId == user.Id, ct))
                throw new AppException(Errors.StaffAlreadyMember);
        }

        await StaffLoad.EnsureStaffSlotAsync(_db, _access, request.BusinessId, ct);

        if (user is null)
        {
            user = new User { PhoneNumber = phone, FullName = request.Name.Trim() };
            _db.Users.Add(user);
        }

        var member = new BusinessMember
        {
            BusinessId = request.BusinessId,
            User = user,
            Role = request.Role,
            IsActive = true,
            BranchId = request.BranchId
        };
        _db.BusinessMembers.Add(member);
        await _db.SaveChangesAsync(ct);

        var businessName = await _db.Businesses.Where(b => b.Id == request.BusinessId).Select(b => b.Name).FirstAsync(ct);
        _notifications.Add(user.Id, NotificationType.AddedAsStaff,
            "تمت إضافتك كموظف",
            $"تمت إضافتك إلى {businessName}. افتح وضع الكاشير لبدء العمل.",
            new { businessId = request.BusinessId });
        await _db.SaveChangesAsync(ct);
        await _notifications.PushPendingAsync(ct);

        return ContractMapping.ToStaffDto(member);
    }
}

// ── POST /api/staff/{id}/active ─────────────────────────────────────────────

public sealed record SetStaffActiveCommand(int MemberId, bool IsActive) : IRequest<StaffMemberDto>;

public sealed class SetStaffActiveHandler : IRequestHandler<SetStaffActiveCommand, StaffMemberDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public SetStaffActiveHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<StaffMemberDto> Handle(SetStaffActiveCommand request, CancellationToken ct)
    {
        var target = await StaffLoad.MemberAsync(_db, request.MemberId, ct);
        var me = await _access.RequireRoleAsync(target.BusinessId, BusinessRoles.Management, ct);
        StaffLoad.EnsureCanManage(me, target);
        // Switching someone back on takes a staff slot, exactly like adding a new person.
        if (request.IsActive && !target.IsActive)
            await StaffLoad.EnsureStaffSlotAsync(_db, _access, target.BusinessId, ct);
        target.IsActive = request.IsActive;
        await _db.SaveChangesAsync(ct);
        return ContractMapping.ToStaffDto(target);
    }
}

// ── POST /api/staff/{id}/branch — null = every branch ───────────────────────

public sealed record AssignStaffBranchCommand(int MemberId, int? BranchId) : IRequest<StaffMemberDto>;

public sealed class AssignStaffBranchHandler : IRequestHandler<AssignStaffBranchCommand, StaffMemberDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public AssignStaffBranchHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<StaffMemberDto> Handle(AssignStaffBranchCommand request, CancellationToken ct)
    {
        var target = await StaffLoad.MemberAsync(_db, request.MemberId, ct);
        var me = await _access.RequireRoleAsync(target.BusinessId, BusinessRoles.Management, ct);
        StaffLoad.EnsureCanManage(me, target);
        if (request.BranchId is not null &&
            !await _db.Branches.AnyAsync(b => b.Id == request.BranchId && b.BusinessId == target.BusinessId && b.IsActive, ct))
            throw new AppException(Errors.BranchNotFound);
        target.BranchId = request.BranchId;
        await _db.SaveChangesAsync(ct);
        return ContractMapping.ToStaffDto(target);
    }
}

// ── DELETE /api/staff/{id} — past activity is kept ──────────────────────────

public sealed record RemoveStaffCommand(int MemberId) : IRequest<bool>;

public sealed class RemoveStaffHandler : IRequestHandler<RemoveStaffCommand, bool>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public RemoveStaffHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<bool> Handle(RemoveStaffCommand request, CancellationToken ct)
    {
        var target = await StaffLoad.MemberAsync(_db, request.MemberId, ct);
        var me = await _access.RequireRoleAsync(target.BusinessId, BusinessRoles.Management, ct);
        StaffLoad.EnsureCanManage(me, target);
        _db.BusinessMembers.Remove(target);
        await _db.SaveChangesAsync(ct);
        return true;
    }
}
