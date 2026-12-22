using CardLoyalty.Application.Contracts;
using CardLoyalty.Application.Features.Cards;
using CardLoyalty.Application.Features.Me;
using CardLoyalty.Application.Features.Notifications;

namespace CardLoyalty.Api.Controllers;

/// <summary>Everything about the signed-in user: profile, wallet, work places, inbox.</summary>
[Route("api/me")]
[Authorize]
public sealed class MeController : ApiControllerBase
{
    public MeController(IMediator mediator) : base(mediator) { }

    public sealed record JoinRequest(int ProgramId);

    [HttpGet]
    public Task<ApiResultModel<UserDto>> Get() => Send(new GetMeQuery());

    [HttpPut]
    public Task<ApiResultModel<UserDto>> Update(UpdateProfileCommand command) => Send(command);

    /// <summary>Register / refresh the FCM push token of this device.</summary>
    [HttpPost("devices")]
    public Task<ApiResultModel<bool>> RegisterDevice(RegisterDeviceCommand command) => Send(command);

    /// <summary>Short-lived signed token to render as the customer's QR code.</summary>
    [HttpGet("qr-token")]
    public Task<ApiResultModel<QrTokenIssue>> QrToken() => Send(new GetQrTokenQuery());

    /// <summary>Businesses where the user works (owner, manager or cashier).</summary>
    [HttpGet("memberships")]
    public Task<ApiResultModel<List<StaffMemberDto>>> Memberships() => Send(new GetMyMembershipsQuery());

    /// <summary>Businesses the user owns.</summary>
    [HttpGet("businesses")]
    public Task<ApiResultModel<List<BusinessDto>>> Businesses() => Send(new GetMyBusinessesQuery());

    /// <summary>The cashier's own transactions today, newest first.</summary>
    [HttpGet("activity/today")]
    public Task<ApiResultModel<List<ActivityEntryDto>>> TodayActivity() => Send(new GetMyTodayActivityQuery());

    // ── Wallet ──────────────────────────────────────────────────────────────

    [HttpGet("cards")]
    public Task<ApiResultModel<List<CardDetailsDto>>> Cards() => Send(new GetMyCardsQuery());

    /// <summary>Join a program (idempotent: returns the existing card).</summary>
    [HttpPost("cards")]
    public Task<ApiResultModel<CardDetailsDto>> Join(JoinRequest body) => Send(new JoinProgramCommand(body.ProgramId));

    [HttpGet("transactions")]
    public Task<ApiResultModel<PagedResultDto<TransactionDto>>> Transactions(
        [FromQuery] StampTransactionType? type, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int offset = 0, [FromQuery] int limit = 50) =>
        Send(new GetMyTransactionsQuery(type, from, to, offset, limit));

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
