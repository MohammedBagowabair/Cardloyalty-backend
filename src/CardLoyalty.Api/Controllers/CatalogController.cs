using CardLoyalty.Application.Features.Catalog;
using Microsoft.AspNetCore.OutputCaching;

namespace CardLoyalty.Api.Controllers;

/// <summary>Public discovery endpoints (no login required).</summary>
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

    [HttpGet("businesses")]
    public Task<ApiResultModel<PagedList<BusinessSummaryDto>>> Businesses(
        [FromQuery] int? cityId, [FromQuery] int? categoryId, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20) =>
        Send(new SearchBusinessesQuery(cityId, categoryId, search, page, pageSize));

    [HttpGet("businesses/{businessId:int}")]
    public Task<ApiResultModel<BusinessDetailsDto>> Business(int businessId) =>
        Send(new GetBusinessDetailsQuery(businessId));
}
