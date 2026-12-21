using CardLoyalty.Application.Features.Auth;
using CardLoyalty.Application.Features.Customer;
using CardLoyalty.Application.Features.Me;
using CardLoyalty.Application.Features.Notifications;

namespace CardLoyalty.Api.Controllers;

[Route("api/me")]
[Authorize]
public sealed class MeController : ApiControllerBase
{
    public MeController(IMediator mediator) : base(mediator) { }

    /// <summary>Profile + business memberships (decides which app modes to show).</summary>
    [HttpGet]
    public Task<ApiResultModel<MeDto>> Get() => Send(new GetMeQuery());

    [HttpPut]
    public Task<ApiResultModel<MeDto>> Update(UpdateProfileCommand command) => Send(command);

    /// <summary>Register / refresh the FCM push token of this device.</summary>
    [HttpPost("devices")]
    public Task<ApiResultModel<bool>> RegisterDevice(RegisterDeviceCommand command) => Send(command);

    /// <summary>Short-lived signed token to render as the customer's QR code.</summary>
    [HttpGet("qr-token")]
    public Task<ApiResultModel<QrTokenIssue>> QrToken() => Send(new GetQrTokenQuery());

    // ── Customer wallet ─────────────────────────────────────────────────────

    [HttpGet("cards")]
    public Task<ApiResultModel<List<CardDto>>> Cards() => Send(new GetMyCardsQuery());

    [HttpGet("cards/{cardId:int}")]
    public Task<ApiResultModel<CardDetailsDto>> Card(int cardId) => Send(new GetMyCardQuery(cardId));

    [HttpGet("rewards")]
    public Task<ApiResultModel<PagedList<CustomerRewardDto>>> Rewards(
        [FromQuery] RewardStatus? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 20) =>
        Send(new GetMyRewardsQuery(status, page, pageSize));

    // ── Notifications ───────────────────────────────────────────────────────

    [HttpGet("notifications")]
    public Task<ApiResultModel<PagedList<NotificationDto>>> Notifications(
        [FromQuery] bool unreadOnly = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 20) =>
        Send(new GetNotificationsQuery(unreadOnly, page, pageSize));

    [HttpGet("notifications/unread-count")]
    public Task<ApiResultModel<int>> UnreadCount() => Send(new GetUnreadCountQuery());

    [HttpPost("notifications/{id:int}/read")]
    public Task<ApiResultModel<int>> MarkRead(int id) => Send(new MarkNotificationsReadCommand(id));

    [HttpPost("notifications/read-all")]
    public Task<ApiResultModel<int>> MarkAllRead() => Send(new MarkNotificationsReadCommand(null));
}
