using CardLoyalty.Application.Features.Auth;

namespace CardLoyalty.Application.Features.Catalog;

public sealed record CityDto(int Id, string NameAr, string NameEn);
public sealed record CategoryDto(int Id, string NameAr, string NameEn, string IconKey);

public sealed record RewardStageDto(int Id, int StampThreshold, string Title, string? Description);

public sealed record ProgramPublicDto(
    int Id,
    string Name,
    string? Description,
    int StampsRequired,
    int? RewardValidityDays,
    IReadOnlyList<RewardStageDto> Rewards);

public sealed record BusinessSummaryDto(
    int Id,
    string Name,
    string? LogoUrl,
    int CategoryId,
    string CategoryNameAr,
    string CategoryNameEn,
    int CityId,
    string CityNameAr,
    string? Address,
    double? Latitude,
    double? Longitude,
    int ActiveProgramCount);

public sealed record BusinessDetailsDto(
    int Id,
    string Name,
    string? Description,
    string? LogoUrl,
    string? CoverUrl,
    int CategoryId,
    string CategoryNameAr,
    string CategoryNameEn,
    int CityId,
    string CityNameAr,
    string? Address,
    double? Latitude,
    double? Longitude,
    string? PhoneNumber,
    IReadOnlyList<ProgramPublicDto> Programs);

// ── Cities & categories (public, cached by the API) ─────────────────────────

public sealed record GetCitiesQuery : IRequest<List<CityDto>>;

public sealed class GetCitiesHandler : IRequestHandler<GetCitiesQuery, List<CityDto>>
{
    private readonly IAppDbContext _db;
    public GetCitiesHandler(IAppDbContext db) => _db = db;

    public Task<List<CityDto>> Handle(GetCitiesQuery request, CancellationToken ct) =>
        _db.Cities.AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.NameAr)
            .Select(c => new CityDto(c.Id, c.NameAr, c.NameEn))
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
            .Select(c => new CategoryDto(c.Id, c.NameAr, c.NameEn, c.IconKey))
            .ToListAsync(ct);
}

// ── Discover businesses ─────────────────────────────────────────────────────

public sealed record SearchBusinessesQuery(int? CityId, int? CategoryId, string? Search, int Page = 1, int PageSize = 20)
    : IRequest<PagedList<BusinessSummaryDto>>;

public sealed class SearchBusinessesHandler : IRequestHandler<SearchBusinessesQuery, PagedList<BusinessSummaryDto>>
{
    private readonly IAppDbContext _db;
    public SearchBusinessesHandler(IAppDbContext db) => _db = db;

    public Task<PagedList<BusinessSummaryDto>> Handle(SearchBusinessesQuery request, CancellationToken ct)
    {
        var query = _db.Businesses.AsNoTracking().Where(b => b.Status == BusinessStatus.Active);

        if (request.CityId is not null)
            query = query.Where(b => b.CityId == request.CityId);
        if (request.CategoryId is not null)
            query = query.Where(b => b.CategoryId == request.CategoryId);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            query = query.Where(b => b.Name.Contains(term) || (b.Address != null && b.Address.Contains(term)));
        }

        return query
            .OrderBy(b => b.Name)
            .Select(b => new BusinessSummaryDto(
                b.Id,
                b.Name,
                b.LogoFileId == null ? null : "/api/files/" + b.LogoFileId,
                b.CategoryId,
                b.Category.NameAr,
                b.Category.NameEn,
                b.CityId,
                b.City.NameAr,
                b.Address,
                b.Latitude,
                b.Longitude,
                b.Programs.Count(p => p.IsActive)))
            .ToPagedListAsync(request.Page, request.PageSize, ct);
    }
}

public sealed record GetBusinessDetailsQuery(int BusinessId) : IRequest<BusinessDetailsDto>;

public sealed class GetBusinessDetailsHandler : IRequestHandler<GetBusinessDetailsQuery, BusinessDetailsDto>
{
    private readonly IAppDbContext _db;
    public GetBusinessDetailsHandler(IAppDbContext db) => _db = db;

    public async Task<BusinessDetailsDto> Handle(GetBusinessDetailsQuery request, CancellationToken ct)
    {
        var b = await _db.Businesses.AsNoTracking()
            .Include(x => x.Category)
            .Include(x => x.City)
            .Include(x => x.Programs.Where(p => p.IsActive))
                .ThenInclude(p => p.Rewards)
            .FirstOrDefaultAsync(x => x.Id == request.BusinessId && x.Status == BusinessStatus.Active, ct)
            ?? throw new AppException(Errors.BusinessNotFound);

        return new BusinessDetailsDto(
            b.Id, b.Name, b.Description,
            FileUrls.For(b.LogoFileId), FileUrls.For(b.CoverFileId),
            b.CategoryId, b.Category.NameAr, b.Category.NameEn,
            b.CityId, b.City.NameAr,
            b.Address, b.Latitude, b.Longitude, b.PhoneNumber,
            b.Programs.OrderBy(p => p.Id).Select(ProgramMapping.ToPublicDto).ToList());
    }
}

public static class ProgramMapping
{
    public static ProgramPublicDto ToPublicDto(LoyaltyProgram p) => new(
        p.Id, p.Name, p.Description, p.StampsRequired, p.RewardValidityDays,
        p.Rewards.OrderBy(r => r.StampThreshold)
            .Select(r => new RewardStageDto(r.Id, r.StampThreshold, r.Title, r.Description))
            .ToList());
}
