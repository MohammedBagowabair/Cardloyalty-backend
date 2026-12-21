using CardLoyalty.Application.Features.Stamping;

namespace CardLoyalty.Api.Controllers;

/// <summary>
/// Cashier flow: scan the customer's QR → add stamps and/or redeem rewards.
/// Typical sequence: POST scan → POST stamps (and/or POST redeem) with the same qrToken.
/// </summary>
[Route("api/businesses/{businessId:int}/scanner")]
[Authorize]
[EnableRateLimiting(RateLimits.Scanner)]
public sealed class ScannerController : ApiControllerBase
{
    public ScannerController(IMediator mediator) : base(mediator) { }

    public sealed record QrRequest(string QrToken);
    public sealed record StampRequest(string QrToken, int ProgramId, int Quantity, string? Note);
    public sealed record RedeemRequest(string QrToken, int RewardId);
    public sealed record RevokeRequest(int TransactionId, string Reason);
    public sealed record AdjustRequest(int CustomerId, int ProgramId, int Quantity, string Note);

    /// <summary>Preview: customer, cards in this business, available rewards, whether stamping is allowed now.</summary>
    [HttpPost("scan")]
    public Task<ApiResultModel<ScanResultDto>> Scan(int businessId, QrRequest body) =>
        Send(new ScanCustomerCommand(businessId, body.QrToken));

    /// <summary>Add stamps. Safe to retry with the same QR token (idempotent).</summary>
    [HttpPost("stamps")]
    public Task<ApiResultModel<StampResultDto>> Stamp(int businessId, StampRequest body) =>
        Send(new AddStampsCommand(businessId, body.QrToken, body.ProgramId, body.Quantity, body.Note));

    [HttpPost("redeem")]
    public Task<ApiResultModel<RedeemResultDto>> Redeem(int businessId, RedeemRequest body) =>
        Send(new RedeemRewardCommand(businessId, body.RewardId, body.QrToken));

    /// <summary>Undo the latest stamp on a card (cashier: own stamps within 30 min).</summary>
    [HttpPost("revoke")]
    public Task<ApiResultModel<RevokeResultDto>> Revoke(int businessId, RevokeRequest body) =>
        Send(new RevokeStampCommand(businessId, body.TransactionId, body.Reason));

    /// <summary>Owner/manager manual correction (+/-) with a mandatory note.</summary>
    [HttpPost("adjust")]
    public Task<ApiResultModel<StampResultDto>> Adjust(int businessId, AdjustRequest body) =>
        Send(new AdjustStampsCommand(businessId, body.CustomerId, body.ProgramId, body.Quantity, body.Note));
}
