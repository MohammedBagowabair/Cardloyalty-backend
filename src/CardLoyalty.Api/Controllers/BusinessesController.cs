using CardLoyalty.Application.Contracts;
using CardLoyalty.Application.Features.Businesses;
using CardLoyalty.Application.Features.Cashier;

namespace CardLoyalty.Api.Controllers;

/// <summary>Owner / manager area. Access is checked per business from the database.</summary>
[Route("api/businesses")]
[Authorize]
public sealed class BusinessesController : ApiControllerBase
{
    public BusinessesController(IMediator mediator) : base(mediator) { }

    public sealed record QrRequest(string QrToken);
    public sealed record AdjustRequest(int CustomerId, int ProgramId, int Quantity, string Note);

    /// <summary>Register a business. It stays PendingApproval until the platform team approves it.</summary>
    [HttpPost]
    public Task<ApiResultModel<BusinessDto>> Register(RegisterBusinessCommand command) => Send(command);

    [HttpPut("{businessId:int}")]
    public Task<ApiResultModel<BusinessDto>> Update(int businessId, UpdateBusinessCommand command) =>
        Send(command with { BusinessId = businessId });

    [HttpPost("{businessId:int}/resubmit")]
    public Task<ApiResultModel<BusinessDto>> Resubmit(int businessId) => Send(new ResubmitBusinessCommand(businessId));

    /// <summary>Upload logo or cover (jpg / png / webp, max 2 MB). kind = logo | cover.</summary>
    [HttpPost("{businessId:int}/images/{kind}")]
    [RequestSizeLimit(5 * 1024 * 1024)]
    [Consumes("multipart/form-data")]
    public async Task<ApiResultModel<string>> UploadImage(int businessId, BusinessImageKind kind, IFormFile file)
    {
        await using var stream = file.OpenReadStream();
        return await Send(new UploadBusinessImageCommand(businessId, kind, stream, file.FileName, file.Length));
    }

    // ── Branches ────────────────────────────────────────────────────────────

    [HttpPost("{businessId:int}/branches")]
    public Task<ApiResultModel<BranchDto>> AddBranch(int businessId, AddBranchCommand command) =>
        Send(command with { BusinessId = businessId });

    [HttpDelete("{businessId:int}/branches/{branchId:int}")]
    public Task<ApiResultModel<BusinessDto>> RemoveBranch(int businessId, int branchId) =>
        Send(new RemoveBranchCommand(businessId, branchId));

    // ── Programs (created as draft) ─────────────────────────────────────────

    [HttpPost("{businessId:int}/programs")]
    public Task<ApiResultModel<ProgramDto>> CreateProgram(int businessId, CreateProgramCommand command) =>
        Send(command with { BusinessId = businessId });

    // ── Staff ───────────────────────────────────────────────────────────────

    [HttpGet("{businessId:int}/staff")]
    public Task<ApiResultModel<List<StaffMemberDto>>> Staff(int businessId) => Send(new GetStaffQuery(businessId));

    [HttpPost("{businessId:int}/staff")]
    public Task<ApiResultModel<StaffMemberDto>> AddStaff(int businessId, AddStaffCommand command) =>
        Send(command with { BusinessId = businessId });

    // ── Reports ─────────────────────────────────────────────────────────────

    [HttpGet("{businessId:int}/stats")]
    public Task<ApiResultModel<BusinessStatsDto>> Stats(int businessId) => Send(new GetBusinessStatsQuery(businessId));

    [HttpGet("{businessId:int}/customers")]
    public Task<ApiResultModel<List<BusinessCustomerDto>>> Customers(int businessId) =>
        Send(new GetBusinessCustomersQuery(businessId));

    [HttpGet("{businessId:int}/report")]
    public Task<ApiResultModel<BusinessReportDto>> Report(int businessId, [FromQuery] int days = 7) =>
        Send(new GetBusinessReportQuery(businessId, days));

    [HttpGet("{businessId:int}/transactions")]
    public Task<ApiResultModel<PagedResultDto<TransactionDto>>> Transactions(
        int businessId, [FromQuery] int? customerId, [FromQuery] StampTransactionType? type,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int offset = 0, [FromQuery] int limit = 50) =>
        Send(new GetBusinessTransactionsQuery(businessId, customerId, type, from, to, offset, limit));

    // ── Counter ─────────────────────────────────────────────────────────────

    /// <summary>Scan the customer's QR: opens a 10-minute visit and returns their cards here.</summary>
    [HttpPost("{businessId:int}/scan")]
    [EnableRateLimiting(RateLimits.Scanner)]
    public Task<ApiResultModel<ScanResultDto>> Scan(int businessId, QrRequest body) =>
        Send(new ScanCustomerCommand(businessId, body.QrToken));

    /// <summary>Owner/manager correction (+/-) with a mandatory note; no visit needed.</summary>
    [HttpPost("{businessId:int}/adjust")]
    public Task<ApiResultModel<CardUpdateDto>> Adjust(int businessId, AdjustRequest body) =>
        Send(new AdjustStampsCommand(businessId, body.CustomerId, body.ProgramId, body.Quantity, body.Note));
}
