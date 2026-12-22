using CardLoyalty.Domain.Common;

namespace CardLoyalty.Application.Contracts;

// DTOs shaped like the mobile app's domain models (packages/domain in the Flutter repo),
// so the app's API client maps them one to one. Ids are numbers here; the app keeps them
// as strings. Enums are serialized as camelCase strings.

public sealed record UserDto(
    int Id,
    string Phone,
    string Name,
    IReadOnlyList<string> Roles,
    DateTime CreatedAt,
    bool IsBlocked,
    string? AdminRole,
    string? Email,
    string PreferredLanguage,
    int? CityId);

public sealed record BranchDto(int Id, int BusinessId, string Name, string Address, double? Latitude, double? Longitude);

public sealed record BusinessDto(
    int Id,
    int OwnerId,
    string Name,
    string Category,
    int CityId,
    string Phone,
    BusinessStatus Status,
    DateTime CreatedAt,
    string Description,
    string? LogoUrl,
    string? StatusReason,
    IReadOnlyList<BranchDto> Branches);

public sealed record StageDto(int StampCount, string Title, string Description);

public sealed record ProgramDto(
    int Id,
    int BusinessId,
    string Name,
    int StampsRequired,
    IReadOnlyList<StageDto> Stages,
    ProgramStatus Status,
    DateTime CreatedAt,
    string Description,
    int MaxStampsPerVisit,
    int CooldownMinutes,
    int MaxStampsPerDay,
    bool StructureLocked);

public sealed record CardDto(
    int Id,
    int CustomerId,
    int ProgramId,
    int BusinessId,
    DateTime CreatedAt,
    int Stamps,
    IReadOnlyList<int> RedeemedStages,
    int CompletedCycles,
    DateTime? LastStampAt);

public sealed record CardDetailsDto(CardDto Card, ProgramDto Program, BusinessDto Business);

public sealed record TransactionDto(
    int Id,
    StampTransactionType Type,
    int CardId,
    int CustomerId,
    int BusinessId,
    int ProgramId,
    int StaffId,
    DateTime CreatedAt,
    int Count,
    int? StageStampCount,
    string? RewardTitle,
    int? BranchId,
    int? ReversedTransactionId,
    bool IsReversed,
    string? Note);

public sealed record CardUpdateDto(CardDetailsDto Details, TransactionDto Transaction);

public sealed record ScanResultDto(UserDto Customer, IReadOnlyList<CardDetailsDto> Cards, DateTime VisitExpiresAt);

public sealed record ActivityEntryDto(TransactionDto Transaction, string CustomerName, string ProgramName);

public sealed record StaffMemberDto(
    int Id,
    int BusinessId,
    int UserId,
    string Name,
    string Phone,
    DateTime CreatedAt,
    int? BranchId,
    bool IsActive,
    BusinessRole Role);

public sealed record DailyCountDto(DateTime Day, int Count);

public sealed record BusinessStatsDto(
    int StampsToday,
    int RedemptionsToday,
    int ActiveCustomers30d,
    int TotalCustomers,
    IReadOnlyList<DailyCountDto> DailyStamps,
    IReadOnlyList<DailyCountDto> DailyRedemptions);

public sealed record BusinessCustomerDto(
    int CustomerId,
    string Name,
    string Phone,
    int Stamps,
    int Visits,
    int RewardsRedeemed,
    DateTime JoinedAt,
    DateTime? LastVisitAt);

public sealed record BusinessReportDto(
    int Days,
    IReadOnlyList<DailyCountDto> DailyStamps,
    IReadOnlyList<DailyCountDto> DailyRedemptions,
    int TotalStamps,
    int TotalVisits,
    int TotalRedemptions,
    int UniqueCustomers,
    int NewCustomers,
    IReadOnlyList<BusinessCustomerDto> TopCustomers);

public sealed record PagedResultDto<T>(IReadOnlyList<T> Items, int Total);

/// <summary>Entity → DTO mapping. Callers load the navigations each method lists.</summary>
public static class ContractMapping
{
    public static string? FileUrl(int? fileId) => fileId is null ? null : $"/api/files/{fileId}";

    public static string AdminRoleName(PlatformRole role) => role switch
    {
        PlatformRole.Admin => "superAdmin",
        PlatformRole.Support => "support",
        _ => string.Empty
    };

    /// <param name="memberRoles">Active business roles of the user.</param>
    public static UserDto ToUserDto(User u, IEnumerable<BusinessRole> memberRoles)
    {
        var set = memberRoles.ToHashSet();
        var roles = new List<string> { "customer" };
        if (set.Contains(BusinessRole.Owner)) roles.Add("owner");
        if (set.Contains(BusinessRole.Manager) || set.Contains(BusinessRole.Cashier)) roles.Add("cashier");
        if (u.PlatformRole != PlatformRole.None) roles.Add("admin");
        return new UserDto(u.Id, u.PhoneNumber, u.FullName, roles, u.CreatedAt, !u.IsActive,
            u.PlatformRole == PlatformRole.None ? null : AdminRoleName(u.PlatformRole),
            u.Email, u.PreferredLanguage, u.CityId);
    }

    /// <remarks>Needs Category and Branches loaded.</remarks>
    public static BusinessDto ToBusinessDto(Business b) => new(
        b.Id, b.OwnerUserId, b.Name, b.Category.Code, b.CityId, b.PhoneNumber ?? string.Empty, b.Status,
        b.CreatedAt, b.Description ?? string.Empty, FileUrl(b.LogoFileId), b.StatusReason,
        b.Branches.Where(x => x.IsActive).OrderBy(x => x.Id).Select(ToBranchDto).ToList());

    public static BranchDto ToBranchDto(Branch x) =>
        new(x.Id, x.BusinessId, x.Name, x.Address, x.Latitude, x.Longitude);

    /// <remarks>Needs Rewards loaded.</remarks>
    public static ProgramDto ToProgramDto(LoyaltyProgram p, bool structureLocked = false) => new(
        p.Id, p.BusinessId, p.Name, p.StampsRequired,
        p.Rewards.OrderBy(r => r.StampThreshold)
            .Select(r => new StageDto(r.StampThreshold, r.Title, r.Description ?? string.Empty)).ToList(),
        p.Status, p.CreatedAt, p.Description ?? string.Empty, p.MaxStampsPerVisit, p.CooldownMinutes,
        p.MaxStampsPerDay, structureLocked);

    public static CardDto ToCardDto(LoyaltyCard c) => new(
        c.Id, c.CustomerId, c.ProgramId, c.BusinessId, c.CreatedAt, c.CurrentStamps, c.RedeemedStages,
        c.CompletedCycles, c.LastStampAt);

    /// <remarks>Needs Program.Rewards, Business.Category and Business.Branches loaded.</remarks>
    public static CardDetailsDto ToCardDetailsDto(LoyaltyCard c) =>
        new(ToCardDto(c), ToProgramDto(c.Program, structureLocked: true), ToBusinessDto(c.Business));

    public static TransactionDto ToTransactionDto(StampTransaction t) => new(
        t.Id, t.Type, t.CardId, t.CustomerId, t.BusinessId, t.ProgramId, t.PerformedByUserId, t.CreatedAt,
        t.Count, t.StageStampCount, t.RewardTitle, t.BranchId, t.ReversedTransactionId, t.IsReversed, t.Note);

    public static StaffMemberDto ToStaffDto(BusinessMember m) => new(
        m.Id, m.BusinessId, m.UserId, m.User.FullName, m.User.PhoneNumber, m.CreatedAt, m.BranchId, m.IsActive, m.Role);
}

/// <summary>Reusable queries that load what the mappers need.</summary>
public static class ContractQueries
{
    public static IQueryable<Business> Businesses(IAppDbContext db) =>
        db.Businesses.AsNoTracking()
            .Include(b => b.Category)
            .Include(b => b.Branches.Where(x => x.IsActive));

    public static IQueryable<LoyaltyCard> Cards(IAppDbContext db, bool tracking = false)
    {
        var q = tracking ? db.LoyaltyCards : db.LoyaltyCards.AsNoTracking();
        return q.Include(c => c.Program).ThenInclude(p => p.Rewards)
            .Include(c => c.Business).ThenInclude(b => b.Category)
            .Include(c => c.Business).ThenInclude(b => b.Branches.Where(x => x.IsActive));
    }

    public static async Task<UserDto> UserAsync(IAppDbContext db, int userId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct)
                   ?? throw new AppException(Errors.NotFound);
        var roles = await db.BusinessMembers.AsNoTracking()
            .Where(m => m.UserId == userId && m.IsActive)
            .Select(m => m.Role)
            .ToListAsync(ct);
        return ContractMapping.ToUserDto(user, roles);
    }

    public static async Task<BusinessDto> BusinessAsync(IAppDbContext db, int businessId, CancellationToken ct)
    {
        var b = await Businesses(db).FirstOrDefaultAsync(x => x.Id == businessId, ct)
                ?? throw new AppException(Errors.BusinessNotFound);
        return ContractMapping.ToBusinessDto(b);
    }

    public static async Task<CardDetailsDto> CardDetailsAsync(IAppDbContext db, int cardId, CancellationToken ct)
    {
        var card = await Cards(db).FirstOrDefaultAsync(c => c.Id == cardId, ct)
                   ?? throw new AppException(Errors.NotFound);
        return ContractMapping.ToCardDetailsDto(card);
    }

    /// <summary>UTC instants of local midnights for the last <paramref name="days"/> days, oldest first.</summary>
    public static List<DateTime> DayStarts(DateTime nowUtc, int utcOffsetHours, int days)
    {
        var today = LocalDay.StartUtc(nowUtc, utcOffsetHours);
        return Enumerable.Range(0, days).Select(i => today.AddDays(i - (days - 1))).ToList();
    }

    public static List<DailyCountDto> Daily(IEnumerable<(DateTime At, int Weight)> items, List<DateTime> dayStarts)
    {
        var list = items.ToList();
        return dayStarts.Select(d => new DailyCountDto(d,
            list.Where(x => x.At >= d && x.At < d.AddDays(1)).Sum(x => x.Weight))).ToList();
    }
}

public static class LocalDay
{
    /// <summary>UTC instant of the most recent local midnight for the configured offset.</summary>
    public static DateTime StartUtc(DateTime nowUtc, int utcOffsetHours)
    {
        var offset = TimeSpan.FromHours(utcOffsetHours);
        return DateTime.SpecifyKind((nowUtc + offset).Date - offset, DateTimeKind.Utc);
    }
}

public static class Masking
{
    public static string Phone(string phone) => PhoneNumber.Mask(phone);
}
