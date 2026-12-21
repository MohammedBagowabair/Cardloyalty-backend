using CardLoyalty.Application.Common.Security;
using CardLoyalty.Domain.Common;

namespace CardLoyalty.Application.Features.Businesses;

public sealed record StaffMemberDto(
    int MemberId,
    int UserId,
    string FullName,
    string PhoneNumber,
    BusinessRole Role,
    bool IsActive,
    DateTime AddedAt,
    DateTime? LastLoginAt);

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

        return await _db.BusinessMembers.AsNoTracking()
            .Where(m => m.BusinessId == request.BusinessId)
            .OrderBy(m => m.Role).ThenBy(m => m.User.FullName)
            .Select(m => new StaffMemberDto(
                m.Id, m.UserId, m.User.FullName, m.User.PhoneNumber, m.Role, m.IsActive, m.CreatedAt, m.User.LastLoginAt))
            .ToListAsync(ct);
    }
}

// ── POST /api/businesses/{id}/staff ─────────────────────────────────────────

/// <summary>
/// Adds a cashier/manager by phone number. If the phone has never signed in, a user is
/// pre-created; they activate it simply by signing in with OTP.
/// </summary>
public sealed record AddStaffCommand(int BusinessId, string PhoneNumber, string FullName, BusinessRole Role)
    : IRequest<StaffMemberDto>;

public sealed class AddStaffValidator : AbstractValidator<AddStaffCommand>
{
    public AddStaffValidator()
    {
        RuleFor(x => x.PhoneNumber).NotEmpty().MaximumLength(30);
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Role).Must(r => r is BusinessRole.Manager or BusinessRole.Cashier)
            .WithMessage("Role must be Manager or Cashier.");
    }
}

public sealed class AddStaffHandler : IRequestHandler<AddStaffCommand, StaffMemberDto>
{
    private const int DefaultMaxStaff = 3;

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

        // Managers may add cashiers only; owners may add both.
        if (me.Role == BusinessRole.Manager && request.Role != BusinessRole.Cashier)
            throw new AppException(Errors.Forbidden);

        if (!PhoneNumber.TryNormalize(request.PhoneNumber, out var phone))
            throw new AppException(Errors.InvalidPhone);

        var plan = await _access.GetActivePlanAsync(request.BusinessId, ct);
        var maxStaff = plan?.MaxStaff ?? DefaultMaxStaff;
        var staffCount = await _db.BusinessMembers.CountAsync(m =>
            m.BusinessId == request.BusinessId && m.IsActive && m.Role != BusinessRole.Owner, ct);
        if (staffCount >= maxStaff)
            throw new AppException(Errors.PlanLimitReached, new { maxStaff });

        var user = await _db.Users.FirstOrDefaultAsync(u => u.PhoneNumber == phone, ct);
        if (user is null)
        {
            user = new User { PhoneNumber = phone, FullName = request.FullName.Trim() };
            _db.Users.Add(user);
        }
        else if (!user.IsActive)
        {
            throw new AppException(Errors.UserInactive);
        }

        BusinessMember? member = null;
        if (user.Id != 0)
        {
            member = await _db.BusinessMembers.FirstOrDefaultAsync(
                m => m.BusinessId == request.BusinessId && m.UserId == user.Id, ct);
        }

        if (member is { IsActive: true })
            throw new AppException(Errors.StaffAlreadyMember);

        if (member is null)
        {
            member = new BusinessMember { BusinessId = request.BusinessId, User = user, Role = request.Role, IsActive = true };
            _db.BusinessMembers.Add(member);
        }
        else
        {
            if (member.Role == BusinessRole.Owner)
                throw new AppException(Errors.CannotModifyOwner);
            member.Role = request.Role;
            member.IsActive = true;
        }

        await _db.SaveChangesAsync(ct);

        var businessName = await _db.Businesses.Where(b => b.Id == request.BusinessId).Select(b => b.Name).FirstAsync(ct);
        _notifications.Add(user.Id, NotificationType.AddedAsStaff,
            "تمت إضافتك كموظف",
            $"تمت إضافتك إلى {businessName}. افتح وضع النشاط التجاري لبدء العمل.",
            new { businessId = request.BusinessId });
        await _db.SaveChangesAsync(ct);
        await _notifications.PushPendingAsync(ct);

        return new StaffMemberDto(member.Id, user.Id, user.FullName, user.PhoneNumber, member.Role, member.IsActive,
            member.CreatedAt, user.LastLoginAt);
    }
}

// ── PUT /api/businesses/{id}/staff/{memberId} ───────────────────────────────

public sealed record UpdateStaffCommand(int BusinessId, int MemberId, BusinessRole Role, bool IsActive)
    : IRequest<StaffMemberDto>;

public sealed class UpdateStaffValidator : AbstractValidator<UpdateStaffCommand>
{
    public UpdateStaffValidator()
    {
        RuleFor(x => x.Role).Must(r => r is BusinessRole.Manager or BusinessRole.Cashier)
            .WithMessage("Role must be Manager or Cashier.");
    }
}

public sealed class UpdateStaffHandler : IRequestHandler<UpdateStaffCommand, StaffMemberDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public UpdateStaffHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<StaffMemberDto> Handle(UpdateStaffCommand request, CancellationToken ct)
    {
        var me = await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);

        var member = await _db.BusinessMembers.Include(m => m.User)
            .FirstOrDefaultAsync(m => m.Id == request.MemberId && m.BusinessId == request.BusinessId, ct)
            ?? throw new AppException(Errors.MemberNotFound);

        if (member.Role == BusinessRole.Owner)
            throw new AppException(Errors.CannotModifyOwner);

        // Managers can only manage cashiers and cannot promote anyone.
        if (me.Role == BusinessRole.Manager &&
            (member.Role != BusinessRole.Cashier || request.Role != BusinessRole.Cashier))
            throw new AppException(Errors.Forbidden);

        member.Role = request.Role;
        member.IsActive = request.IsActive;
        await _db.SaveChangesAsync(ct);

        return new StaffMemberDto(member.Id, member.UserId, member.User.FullName, member.User.PhoneNumber,
            member.Role, member.IsActive, member.CreatedAt, member.User.LastLoginAt);
    }
}
