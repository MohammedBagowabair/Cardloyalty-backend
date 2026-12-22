using CardLoyalty.Application.Contracts;
using CardLoyalty.Application.Features.Catalog;
using Microsoft.AspNetCore.OutputCaching;

namespace CardLoyalty.Api.Controllers;

/// <summary>Discovery. Works without login; staff of a business also see its drafts.</summary>
[Route("api/catalog")]
[AllowAnonymous]
[EnableRateLimiting(RateLimits.Public)]
public sealed class CatalogController : ApiControllerBase
{
    public CatalogController(IMediator mediator) : base(mediator) { }

    [HttpGet("cities")]
    [OutputCache(PolicyName = "Catalog")]
    public Task<ApiResultModel<List<CityDto>>> Cities() => Send(new GetCitiesQuery());

    [HttpGet("categories")]
    [OutputCache(PolicyName = "Catalog")]
    public Task<ApiResultModel<List<CategoryDto>>> Categories() => Send(new GetCategoriesQuery());

    /// <summary>Active businesses. <paramref name="category"/> = cafe | juiceDessert | fastFood | barberSalon | carService.</summary>
    [HttpGet("businesses")]
    public Task<ApiResultModel<PagedResultDto<BusinessDto>>> Businesses(
        [FromQuery] string? category, [FromQuery] int? cityId, [FromQuery] string? search,
        [FromQuery] int offset = 0, [FromQuery] int limit = 100) =>
        Send(new SearchBusinessesQuery(category, cityId, search, offset, limit));

    [HttpGet("businesses/{businessId:int}")]
    public Task<ApiResultModel<BusinessDto>> Business(int businessId) => Send(new GetBusinessQuery(businessId));

    [HttpGet("businesses/{businessId:int}/programs")]
    public Task<ApiResultModel<List<ProgramDto>>> Programs(int businessId) => Send(new GetBusinessProgramsQuery(businessId));

    [HttpGet("programs/{programId:int}")]
    public Task<ApiResultModel<ProgramDto>> Program(int programId) => Send(new GetProgramQuery(programId));
}
