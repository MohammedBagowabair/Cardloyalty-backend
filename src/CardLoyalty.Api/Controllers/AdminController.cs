using CardLoyalty.Application.Features.Admin;

namespace CardLoyalty.Api.Controllers;

/// <summary>Platform team panel. Support = read + approvals; Admin = everything.</summary>
[Route("api/admin")]
[Authorize(Policy = Policies.PlatformStaff)]
public sealed class AdminController : ApiControllerBase
{
    public AdminController(IMediator mediator) : base(mediator) { }

    public sealed record StatusRequest(string? Reason);
    public sealed record SubscriptionRequest(int PlanId, int Periods, decimal AmountPaidYer, string? PaymentReference, string? Notes);
    public sealed record ActiveRequest(bool IsActive);
    public sealed record RoleRequest(PlatformRole Role, string? Email, string? Password);

    [HttpGet("dashboard")]
    public Task<ApiResultModel<AdminDashboardDto>> Dashboard() => Send(new AdminGetDashboardQuery());

    /// <summary>Changes made from the admin panel (approvals, payments, roles, catalog), newest first.</summary>
    [HttpGet("audit")]
    public Task<ApiResultModel<PagedList<AdminAuditEntryDto>>> Audit(
        [FromQuery] string? action, [FromQuery] int? actorUserId, [FromQuery] int page = 1, [FromQuery] int pageSize = 50) =>
        Send(new AdminGetAuditLogQuery(action, actorUserId, page, pageSize));

    // ── Businesses ──────────────────────────────────────────────────────────

    [HttpGet("businesses")]
    public Task<ApiResultModel<PagedList<AdminBusinessListItemDto>>> Businesses(
        [FromQuery] BusinessStatus? status, [FromQuery] int? cityId, [FromQuery] int? categoryId, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20) =>
        Send(new AdminGetBusinessesQuery(status, cityId, categoryId, search, page, pageSize));

    [HttpGet("businesses/{businessId:int}")]
    public Task<ApiResultModel<AdminBusinessDetailsDto>> Business(int businessId) =>
        Send(new AdminGetBusinessQuery(businessId));

    [HttpPost("businesses/{businessId:int}/approve")]
    public Task<ApiResultModel<AdminBusinessDetailsDto>> Approve(int businessId) =>
        Send(new AdminChangeBusinessStatusCommand(businessId, BusinessStatusAction.Approve, null));

    [HttpPost("businesses/{businessId:int}/reject")]
    public Task<ApiResultModel<AdminBusinessDetailsDto>> Reject(int businessId, StatusRequest body) =>
        Send(new AdminChangeBusinessStatusCommand(businessId, BusinessStatusAction.Reject, body.Reason));

    [HttpPost("businesses/{businessId:int}/suspend")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public Task<ApiResultModel<AdminBusinessDetailsDto>> Suspend(int businessId, StatusRequest body) =>
        Send(new AdminChangeBusinessStatusCommand(businessId, BusinessStatusAction.Suspend, body.Reason));

    [HttpPost("businesses/{businessId:int}/reactivate")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public Task<ApiResultModel<AdminBusinessDetailsDto>> Reactivate(int businessId) =>
        Send(new AdminChangeBusinessStatusCommand(businessId, BusinessStatusAction.Reactivate, null));

    /// <summary>Record an offline payment and extend the subscription.</summary>
    [HttpPost("businesses/{businessId:int}/subscriptions")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public Task<ApiResultModel<AdminSubscriptionDto>> AddSubscription(int businessId, SubscriptionRequest body) =>
        Send(new AdminAddSubscriptionCommand(businessId, body.PlanId, body.Periods, body.AmountPaidYer, body.PaymentReference, body.Notes));

    [HttpPost("businesses/{businessId:int}/subscriptions/{subscriptionId:int}/cancel")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public Task<ApiResultModel<bool>> CancelSubscription(int businessId, int subscriptionId) =>
        Send(new AdminCancelSubscriptionCommand(businessId, subscriptionId));

    // ── Users ───────────────────────────────────────────────────────────────

    [HttpGet("users")]
    public Task<ApiResultModel<PagedList<AdminUserDto>>> Users(
        [FromQuery] string? search, [FromQuery] PlatformRole? platformRole, [FromQuery] bool? isActive,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20) =>
        Send(new AdminGetUsersQuery(search, platformRole, isActive, page, pageSize));

    [HttpPost("users/{userId:int}/active")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public Task<ApiResultModel<bool>> SetUserActive(int userId, ActiveRequest body) =>
        Send(new AdminSetUserActiveCommand(userId, body.IsActive));

    [HttpPost("users/{userId:int}/platform-role")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public Task<ApiResultModel<bool>> SetPlatformRole(int userId, RoleRequest body) =>
        Send(new AdminSetPlatformRoleCommand(userId, body.Role, body.Email, body.Password));

    // ── Catalog ─────────────────────────────────────────────────────────────

    [HttpGet("categories")]
    public Task<ApiResultModel<List<AdminCategoryDto>>> Categories() => Send(new AdminGetCategoriesQuery());

    [HttpPost("categories")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public Task<ApiResultModel<AdminCategoryDto>> CreateCategory(AdminSaveCategoryCommand command) =>
        Send(command with { Id = null });

    [HttpPut("categories/{id:int}")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public Task<ApiResultModel<AdminCategoryDto>> UpdateCategory(int id, AdminSaveCategoryCommand command) =>
        Send(command with { Id = id });

    [HttpGet("cities")]
    public Task<ApiResultModel<List<AdminCityDto>>> Cities() => Send(new AdminGetCitiesQuery());

    [HttpPost("cities")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public Task<ApiResultModel<AdminCityDto>> CreateCity(AdminSaveCityCommand command) => Send(command with { Id = null });

    [HttpPut("cities/{id:int}")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public Task<ApiResultModel<AdminCityDto>> UpdateCity(int id, AdminSaveCityCommand command) => Send(command with { Id = id });

    [HttpGet("plans")]
    public Task<ApiResultModel<List<AdminPlanDto>>> Plans() => Send(new AdminGetPlansQuery());

    [HttpPost("plans")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public Task<ApiResultModel<AdminPlanDto>> CreatePlan(AdminSavePlanCommand command) => Send(command with { Id = null });

    [HttpPut("plans/{id:int}")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public Task<ApiResultModel<AdminPlanDto>> UpdatePlan(int id, AdminSavePlanCommand command) => Send(command with { Id = id });
}
