using CardLoyalty.Application.Contracts;
using CardLoyalty.Application.Features.Businesses;
using CardLoyalty.Application.Features.Cards;
using CardLoyalty.Application.Features.Cashier;

namespace CardLoyalty.Api.Controllers;

/// <summary>Cards, counter actions, programs and staff addressed by their own id.</summary>
[Route("api")]
[Authorize]
public sealed class LoyaltyController : ApiControllerBase
{
    public LoyaltyController(IMediator mediator) : base(mediator) { }

    public sealed record StampRequest(int Count, int? BranchId);
    public sealed record RedeemRequest(int StageStampCount, int? BranchId);
    public sealed record StatusRequest(ProgramStatus Status);
    public sealed record ActiveRequest(bool IsActive);
    public sealed record BranchRequest(int? BranchId);

    // ── Cards ───────────────────────────────────────────────────────────────

    [HttpGet("cards/{cardId:int}")]
    public Task<ApiResultModel<CardDetailsDto>> Card(int cardId) => Send(new GetCardQuery(cardId));

    [HttpGet("cards/{cardId:int}/history")]
    public Task<ApiResultModel<List<TransactionDto>>> History(int cardId) => Send(new GetCardHistoryQuery(cardId));

    /// <summary>Add stamps during an open visit (scan first).</summary>
    [HttpPost("cards/{cardId:int}/stamps")]
    [EnableRateLimiting(RateLimits.Scanner)]
    public Task<ApiResultModel<CardUpdateDto>> Stamp(int cardId, StampRequest body) =>
        Send(new AddStampsCommand(cardId, body.Count, body.BranchId));

    /// <summary>Hand over a reached reward stage during an open visit.</summary>
    [HttpPost("cards/{cardId:int}/redemptions")]
    [EnableRateLimiting(RateLimits.Scanner)]
    public Task<ApiResultModel<CardUpdateDto>> Redeem(int cardId, RedeemRequest body) =>
        Send(new RedeemRewardCommand(cardId, body.StageStampCount, body.BranchId));

    /// <summary>Undo a stamp within 5 minutes (cashiers: their own only).</summary>
    [HttpPost("transactions/{transactionId:int}/undo")]
    [EnableRateLimiting(RateLimits.Scanner)]
    public Task<ApiResultModel<CardDetailsDto>> Undo(int transactionId) => Send(new UndoTransactionCommand(transactionId));

    // ── Programs ────────────────────────────────────────────────────────────

    [HttpPut("programs/{programId:int}")]
    public Task<ApiResultModel<ProgramDto>> UpdateProgram(int programId, UpdateProgramCommand command) =>
        Send(command with { ProgramId = programId });

    /// <summary>draft | active | paused | archived.</summary>
    [HttpPost("programs/{programId:int}/status")]
    public Task<ApiResultModel<ProgramDto>> SetProgramStatus(int programId, StatusRequest body) =>
        Send(new SetProgramStatusCommand(programId, body.Status));

    // ── Staff ───────────────────────────────────────────────────────────────

    [HttpPost("staff/{memberId:int}/active")]
    public Task<ApiResultModel<StaffMemberDto>> SetStaffActive(int memberId, ActiveRequest body) =>
        Send(new SetStaffActiveCommand(memberId, body.IsActive));

    /// <summary>Limit a cashier to one branch; null = every branch.</summary>
    [HttpPost("staff/{memberId:int}/branch")]
    public Task<ApiResultModel<StaffMemberDto>> AssignBranch(int memberId, BranchRequest body) =>
        Send(new AssignStaffBranchCommand(memberId, body.BranchId));

    [HttpDelete("staff/{memberId:int}")]
    public Task<ApiResultModel<bool>> RemoveStaff(int memberId) => Send(new RemoveStaffCommand(memberId));
}
