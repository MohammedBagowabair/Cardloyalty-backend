namespace CardLoyalty.Application.Features.Catalog;

public sealed record CityDto(int Id, string NameAr, string NameEn, bool IsActive);
public sealed record CategoryDto(int Id, string Code, string NameAr, string NameEn);

// ── Cities & categories ─────────────────────────────────────────────────────

public sealed record GetCitiesQuery : IRequest<List<CityDto>>;

public sealed class GetCitiesHandler : IRequestHandler<GetCitiesQuery, List<CityDto>>
{
    private readonly IAppDbContext _db;
    public GetCitiesHandler(IAppDbContext db) => _db = db;

    public Task<List<CityDto>> Handle(GetCitiesQuery request, CancellationToken ct) =>
        _db.Cities.AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.NameAr)
            .Select(c => new CityDto(c.Id, c.NameAr, c.NameEn, c.IsActive))
            .ToListAsync(ct);
}

public sealed record GetCategoriesQuery : IRequest<List<CategoryDto>>;

public sealed class GetCategoriesHandler : IRequestHandler<GetCategoriesQuery, List<CategoryDto>>
{
    private readonly IAppDbContext _db;
    public GetCategoriesHandler(IAppDbContext db) => _db = db;

    public Task<List<CategoryDto>> Handle(GetCategoriesQuery request, CancellationToken ct) =>
        _db.Categories.AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.NameAr)
            .Select(c => new CategoryDto(c.Id, c.Code, c.NameAr, c.NameEn))
            .ToListAsync(ct);
}

// ── Discover active businesses ──────────────────────────────────────────────

public sealed record SearchBusinessesQuery(string? Category, int? CityId, string? Search, int Offset = 0, int Limit = 100)
    : IRequest<PagedResultDto<BusinessDto>>;

public sealed class SearchBusinessesHandler : IRequestHandler<SearchBusinessesQuery, PagedResultDto<BusinessDto>>
{
    private readonly IAppDbContext _db;
    public SearchBusinessesHandler(IAppDbContext db) => _db = db;

    public async Task<PagedResultDto<BusinessDto>> Handle(SearchBusinessesQuery request, CancellationToken ct)
    {
        var q = ContractQueries.Businesses(_db).Where(b => b.Status == BusinessStatus.Active);
        if (!string.IsNullOrWhiteSpace(request.Category))
            q = q.Where(b => b.Category.Code == request.Category);
        if (request.CityId is not null)
            q = q.Where(b => b.CityId == request.CityId);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            q = q.Where(b => b.Name.Contains(term));
        }

        var total = await q.CountAsync(ct);
        var items = await q.OrderBy(b => b.Name)
            .Skip(Math.Max(0, request.Offset)).Take(Math.Clamp(request.Limit, 1, 200))
            .ToListAsync(ct);
        return new PagedResultDto<BusinessDto>(items.Select(ContractMapping.ToBusinessDto).ToList(), total);
    }
}

// ── One business: public when active, always visible to its staff and the platform team ──

public sealed record GetBusinessQuery(int BusinessId) : IRequest<BusinessDto>;

public sealed class GetBusinessHandler : IRequestHandler<GetBusinessQuery, BusinessDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetBusinessHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<BusinessDto> Handle(GetBusinessQuery request, CancellationToken ct)
    {
        var dto = await ContractQueries.BusinessAsync(_db, request.BusinessId, ct);
        if (dto.Status != BusinessStatus.Active && !await CatalogAccess.CanSeeAllAsync(_db, _currentUser, request.BusinessId, ct))
            throw new AppException(Errors.BusinessNotFound);
        return dto;
    }
}

// ── Programs of a business: active only for customers, all but archived for its staff ──

public sealed record GetBusinessProgramsQuery(int BusinessId) : IRequest<List<ProgramDto>>;

public sealed class GetBusinessProgramsHandler : IRequestHandler<GetBusinessProgramsQuery, List<ProgramDto>>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetBusinessProgramsHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<List<ProgramDto>> Handle(GetBusinessProgramsQuery request, CancellationToken ct)
    {
        var insider = await CatalogAccess.CanSeeAllAsync(_db, _currentUser, request.BusinessId, ct);
        var q = _db.LoyaltyPrograms.AsNoTracking().Include(p => p.Rewards).Where(p => p.BusinessId == request.BusinessId);
        q = insider
            ? q.Where(p => p.Status != ProgramStatus.Archived)
            : q.Where(p => p.Status == ProgramStatus.Active && p.Business.Status == BusinessStatus.Active);

        var programs = await q.OrderBy(p => p.Id).ToListAsync(ct);
        var ids = programs.Select(p => p.Id).ToList();
        var withCards = await _db.LoyaltyCards.Where(c => ids.Contains(c.ProgramId)).Select(c => c.ProgramId).Distinct().ToListAsync(ct);
        return programs.Select(p => ContractMapping.ToProgramDto(p, withCards.Contains(p.Id))).ToList();
    }
}

public sealed record GetProgramQuery(int ProgramId) : IRequest<ProgramDto>;

public sealed class GetProgramHandler : IRequestHandler<GetProgramQuery, ProgramDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetProgramHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<ProgramDto> Handle(GetProgramQuery request, CancellationToken ct)
    {
        var p = await _db.LoyaltyPrograms.AsNoTracking().Include(x => x.Rewards).Include(x => x.Business)
            .FirstOrDefaultAsync(x => x.Id == request.ProgramId, ct)
            ?? throw new AppException(Errors.ProgramNotFound);

        var visible = p.Status == ProgramStatus.Active && p.Business.Status == BusinessStatus.Active;
        if (!visible && !await CatalogAccess.CanSeeAllAsync(_db, _currentUser, p.BusinessId, ct))
        {
            // Customers keep seeing programs they hold a card in, even when paused.
            var userId = _currentUser.UserId;
            if (userId is null || !await _db.LoyaltyCards.AnyAsync(c => c.ProgramId == p.Id && c.CustomerId == userId, ct))
                throw new AppException(Errors.ProgramNotFound);
        }

        var locked = await _db.LoyaltyCards.AnyAsync(c => c.ProgramId == p.Id, ct);
        return ContractMapping.ToProgramDto(p, locked);
    }
}

internal static class CatalogAccess
{
    /// <summary>Active staff of the business, or the platform team.</summary>
    public static async Task<bool> CanSeeAllAsync(IAppDbContext db, ICurrentUser user, int businessId, CancellationToken ct)
    {
        if (user.UserId is not { } id)
            return false;
        if (user.PlatformRole != PlatformRole.None)
            return true;
        return await db.BusinessMembers.AnyAsync(m => m.BusinessId == businessId && m.UserId == id && m.IsActive, ct);
    }
}
