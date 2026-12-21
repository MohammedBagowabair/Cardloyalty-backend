using CardLoyalty.Application.Features.Businesses;

namespace CardLoyalty.Api.Controllers;

/// <summary>Business-owner / manager area. Access is checked per business from the database.</summary>
[Route("api/businesses")]
[Authorize]
public sealed class BusinessesController : ApiControllerBase
{
    public BusinessesController(IMediator mediator) : base(mediator) { }

    /// <summary>Register a new business. It starts as PendingApproval until the platform team approves it.</summary>
    [HttpPost]
    public Task<ApiResultModel<ManagedBusinessDto>> Register(RegisterBusinessCommand command) => Send(command);

    [HttpGet("{businessId:int}")]
    public Task<ApiResultModel<ManagedBusinessDto>> Get(int businessId) => Send(new GetManagedBusinessQuery(businessId));

    [HttpPut("{businessId:int}")]
    public Task<ApiResultModel<ManagedBusinessDto>> Update(int businessId, UpdateBusinessCommand command) =>
        Send(command with { BusinessId = businessId });

    [HttpPost("{businessId:int}/resubmit")]
    public Task<ApiResultModel<ManagedBusinessDto>> Resubmit(int businessId) => Send(new ResubmitBusinessCommand(businessId));

    /// <summary>Upload logo or cover (jpg / png / webp, max 2 MB). kind = logo | cover.</summary>
    [HttpPost("{businessId:int}/images/{kind}")]
    [RequestSizeLimit(5 * 1024 * 1024)]
    [Consumes("multipart/form-data")]
    public async Task<ApiResultModel<string>> UploadImage(int businessId, BusinessImageKind kind, IFormFile file)
    {
        await using var stream = file.OpenReadStream();
        return await Send(new UploadBusinessImageCommand(businessId, kind, stream, file.FileName, file.Length));
    }

    [HttpGet("{businessId:int}/dashboard")]
    public Task<ApiResultModel<BusinessDashboardDto>> Dashboard(int businessId) =>
        Send(new GetBusinessDashboardQuery(businessId));

    // ── Programs ────────────────────────────────────────────────────────────

    [HttpGet("{businessId:int}/programs")]
    public Task<ApiResultModel<List<ProgramDto>>> Programs(int businessId) => Send(new GetBusinessProgramsQuery(businessId));

    [HttpPost("{businessId:int}/programs")]
    public Task<ApiResultModel<ProgramDto>> CreateProgram(int businessId, CreateProgramCommand command) =>
        Send(command with { BusinessId = businessId });

    [HttpPut("{businessId:int}/programs/{programId:int}")]
    public Task<ApiResultModel<ProgramDto>> UpdateProgram(int businessId, int programId, UpdateProgramCommand command) =>
        Send(command with { BusinessId = businessId, ProgramId = programId });

    [HttpPost("{businessId:int}/programs/{programId:int}/activate")]
    public Task<ApiResultModel<ProgramDto>> ActivateProgram(int businessId, int programId) =>
        Send(new SetProgramActiveCommand(businessId, programId, true));

    [HttpPost("{businessId:int}/programs/{programId:int}/deactivate")]
    public Task<ApiResultModel<ProgramDto>> DeactivateProgram(int businessId, int programId) =>
        Send(new SetProgramActiveCommand(businessId, programId, false));

    // ── Staff ───────────────────────────────────────────────────────────────

    [HttpGet("{businessId:int}/staff")]
    public Task<ApiResultModel<List<StaffMemberDto>>> Staff(int businessId) => Send(new GetStaffQuery(businessId));

    [HttpPost("{businessId:int}/staff")]
    public Task<ApiResultModel<StaffMemberDto>> AddStaff(int businessId, AddStaffCommand command) =>
        Send(command with { BusinessId = businessId });

    [HttpPut("{businessId:int}/staff/{memberId:int}")]
    public Task<ApiResultModel<StaffMemberDto>> UpdateStaff(int businessId, int memberId, UpdateStaffCommand command) =>
        Send(command with { BusinessId = businessId, MemberId = memberId });

    // ── Reports ─────────────────────────────────────────────────────────────

    [HttpGet("{businessId:int}/transactions")]
    public Task<ApiResultModel<PagedList<BusinessTransactionDto>>> Transactions(
        int businessId,
        [FromQuery] DateTime? fromUtc, [FromQuery] DateTime? toUtc,
        [FromQuery] int? performedByUserId, [FromQuery] int? customerId, [FromQuery] StampTransactionType? type,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20) =>
        Send(new GetBusinessTransactionsQuery(businessId, fromUtc, toUtc, performedByUserId, customerId, type, page, pageSize));

    [HttpGet("{businessId:int}/customers")]
    public Task<ApiResultModel<PagedList<BusinessCustomerDto>>> Customers(
        int businessId, [FromQuery] string? search, [FromQuery] int? programId,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20) =>
        Send(new GetBusinessCustomersQuery(businessId, search, programId, page, pageSize));
}
