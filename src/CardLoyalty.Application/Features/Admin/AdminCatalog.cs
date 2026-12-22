using CardLoyalty.Application.Common.Behaviors;
namespace CardLoyalty.Application.Features.Admin;

// ════════════════════════════ Categories ═══════════════════════════════════

public sealed record AdminCategoryDto(int Id, string NameAr, string NameEn, string Code, int SortOrder, bool IsActive, int BusinessesCount);

public sealed record AdminGetCategoriesQuery : IRequest<List<AdminCategoryDto>>;

public sealed class AdminGetCategoriesHandler : IRequestHandler<AdminGetCategoriesQuery, List<AdminCategoryDto>>
{
    private readonly IAppDbContext _db;
    public AdminGetCategoriesHandler(IAppDbContext db) => _db = db;

    public Task<List<AdminCategoryDto>> Handle(AdminGetCategoriesQuery request, CancellationToken ct) =>
        _db.Categories.AsNoTracking()
            .OrderBy(c => c.SortOrder).ThenBy(c => c.NameAr)
            .Select(c => new AdminCategoryDto(c.Id, c.NameAr, c.NameEn, c.Code, c.SortOrder, c.IsActive,
                _db.Businesses.Count(b => b.CategoryId == c.Id)))
            .ToListAsync(ct);
}

/// <summary>Create (Id = null) or update a category.</summary>
public sealed record AdminSaveCategoryCommand(int? Id, string NameAr, string NameEn, string Code, int SortOrder, bool IsActive)
    : IRequest<AdminCategoryDto>, IAuditedCommand;

public sealed class AdminSaveCategoryValidator : AbstractValidator<AdminSaveCategoryCommand>
{
    public AdminSaveCategoryValidator()
    {
        RuleFor(x => x.NameAr).NotEmpty().MaximumLength(100);
        RuleFor(x => x.NameEn).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Code).NotEmpty().MaximumLength(50);
    }
}

public sealed class AdminSaveCategoryHandler : IRequestHandler<AdminSaveCategoryCommand, AdminCategoryDto>
{
    private readonly IAppDbContext _db;
    public AdminSaveCategoryHandler(IAppDbContext db) => _db = db;

    public async Task<AdminCategoryDto> Handle(AdminSaveCategoryCommand request, CancellationToken ct)
    {
        Category entity;
        if (request.Id is null)
        {
            entity = new Category();
            _db.Categories.Add(entity);
        }
        else
        {
            entity = await _db.Categories.FirstOrDefaultAsync(c => c.Id == request.Id, ct)
                     ?? throw new AppException(Errors.NotFound);
        }

        entity.NameAr = request.NameAr.Trim();
        entity.NameEn = request.NameEn.Trim();
        entity.Code = request.Code.Trim();
        entity.SortOrder = request.SortOrder;
        entity.IsActive = request.IsActive;
        await _db.SaveChangesAsync(ct);

        var count = await _db.Businesses.CountAsync(b => b.CategoryId == entity.Id, ct);
        return new AdminCategoryDto(entity.Id, entity.NameAr, entity.NameEn, entity.Code, entity.SortOrder, entity.IsActive, count);
    }
}

// ════════════════════════════ Cities ═══════════════════════════════════════

public sealed record AdminCityDto(int Id, string NameAr, string NameEn, int SortOrder, bool IsActive, int BusinessesCount);

public sealed record AdminGetCitiesQuery : IRequest<List<AdminCityDto>>;

public sealed class AdminGetCitiesHandler : IRequestHandler<AdminGetCitiesQuery, List<AdminCityDto>>
{
    private readonly IAppDbContext _db;
    public AdminGetCitiesHandler(IAppDbContext db) => _db = db;

    public Task<List<AdminCityDto>> Handle(AdminGetCitiesQuery request, CancellationToken ct) =>
        _db.Cities.AsNoTracking()
            .OrderBy(c => c.SortOrder).ThenBy(c => c.NameAr)
            .Select(c => new AdminCityDto(c.Id, c.NameAr, c.NameEn, c.SortOrder, c.IsActive,
                _db.Businesses.Count(b => b.CityId == c.Id)))
            .ToListAsync(ct);
}

public sealed record AdminSaveCityCommand(int? Id, string NameAr, string NameEn, int SortOrder, bool IsActive)
    : IRequest<AdminCityDto>, IAuditedCommand;

public sealed class AdminSaveCityValidator : AbstractValidator<AdminSaveCityCommand>
{
    public AdminSaveCityValidator()
    {
        RuleFor(x => x.NameAr).NotEmpty().MaximumLength(100);
        RuleFor(x => x.NameEn).NotEmpty().MaximumLength(100);
    }
}

public sealed class AdminSaveCityHandler : IRequestHandler<AdminSaveCityCommand, AdminCityDto>
{
    private readonly IAppDbContext _db;
    public AdminSaveCityHandler(IAppDbContext db) => _db = db;

    public async Task<AdminCityDto> Handle(AdminSaveCityCommand request, CancellationToken ct)
    {
        City entity;
        if (request.Id is null)
        {
            entity = new City();
            _db.Cities.Add(entity);
        }
        else
        {
            entity = await _db.Cities.FirstOrDefaultAsync(c => c.Id == request.Id, ct)
                     ?? throw new AppException(Errors.NotFound);
        }

        entity.NameAr = request.NameAr.Trim();
        entity.NameEn = request.NameEn.Trim();
        entity.SortOrder = request.SortOrder;
        entity.IsActive = request.IsActive;
        await _db.SaveChangesAsync(ct);

        var count = await _db.Businesses.CountAsync(b => b.CityId == entity.Id, ct);
        return new AdminCityDto(entity.Id, entity.NameAr, entity.NameEn, entity.SortOrder, entity.IsActive, count);
    }
}

// ════════════════════════════ Subscription plans ═══════════════════════════

public sealed record AdminPlanDto(int Id, string NameAr, string NameEn, decimal PriceYer, int DurationDays,
    int MaxPrograms, int MaxStaff, int SortOrder, bool IsActive);

public sealed record AdminGetPlansQuery : IRequest<List<AdminPlanDto>>;

public sealed class AdminGetPlansHandler : IRequestHandler<AdminGetPlansQuery, List<AdminPlanDto>>
{
    private readonly IAppDbContext _db;
    public AdminGetPlansHandler(IAppDbContext db) => _db = db;

    public Task<List<AdminPlanDto>> Handle(AdminGetPlansQuery request, CancellationToken ct) =>
        _db.SubscriptionPlans.AsNoTracking()
            .OrderBy(p => p.SortOrder).ThenBy(p => p.PriceYer)
            .Select(p => new AdminPlanDto(p.Id, p.NameAr, p.NameEn, p.PriceYer, p.DurationDays, p.MaxPrograms,
                p.MaxStaff, p.SortOrder, p.IsActive))
            .ToListAsync(ct);
}

public sealed record AdminSavePlanCommand(int? Id, string NameAr, string NameEn, decimal PriceYer, int DurationDays,
    int MaxPrograms, int MaxStaff, int SortOrder, bool IsActive) : IRequest<AdminPlanDto>, IAuditedCommand;

public sealed class AdminSavePlanValidator : AbstractValidator<AdminSavePlanCommand>
{
    public AdminSavePlanValidator()
    {
        RuleFor(x => x.NameAr).NotEmpty().MaximumLength(100);
        RuleFor(x => x.NameEn).NotEmpty().MaximumLength(100);
        RuleFor(x => x.PriceYer).GreaterThanOrEqualTo(0);
        RuleFor(x => x.DurationDays).InclusiveBetween(1, 3660);
        RuleFor(x => x.MaxPrograms).InclusiveBetween(1, 100);
        RuleFor(x => x.MaxStaff).InclusiveBetween(0, 500);
    }
}

public sealed class AdminSavePlanHandler : IRequestHandler<AdminSavePlanCommand, AdminPlanDto>
{
    private readonly IAppDbContext _db;
    public AdminSavePlanHandler(IAppDbContext db) => _db = db;

    public async Task<AdminPlanDto> Handle(AdminSavePlanCommand request, CancellationToken ct)
    {
        SubscriptionPlan entity;
        if (request.Id is null)
        {
            entity = new SubscriptionPlan();
            _db.SubscriptionPlans.Add(entity);
        }
        else
        {
            entity = await _db.SubscriptionPlans.FirstOrDefaultAsync(p => p.Id == request.Id, ct)
                     ?? throw new AppException(Errors.NotFound);
        }

        entity.NameAr = request.NameAr.Trim();
        entity.NameEn = request.NameEn.Trim();
        entity.PriceYer = request.PriceYer;
        entity.DurationDays = request.DurationDays;
        entity.MaxPrograms = request.MaxPrograms;
        entity.MaxStaff = request.MaxStaff;
        entity.SortOrder = request.SortOrder;
        entity.IsActive = request.IsActive;
        await _db.SaveChangesAsync(ct);

        return new AdminPlanDto(entity.Id, entity.NameAr, entity.NameEn, entity.PriceYer, entity.DurationDays,
            entity.MaxPrograms, entity.MaxStaff, entity.SortOrder, entity.IsActive);
    }
}
