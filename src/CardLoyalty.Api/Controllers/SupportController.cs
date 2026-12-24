using CardLoyalty.Application.Contracts;
using CardLoyalty.Application.Features.Support;

namespace CardLoyalty.Api.Controllers;

/// <summary>Help requests from customers and shop staff to the platform team.</summary>
[Route("api/support")]
[Authorize]
public sealed class SupportController : ApiControllerBase
{
    public SupportController(IMediator mediator) : base(mediator) { }

    public sealed record MessageRequest(string Body);

    [HttpGet("tickets")]
    public Task<ApiResultModel<List<SupportTicketDto>>> Mine() => Send(new GetMyTicketsQuery());

    [HttpGet("tickets/{ticketId:int}")]
    public Task<ApiResultModel<SupportTicketDto>> Get(int ticketId) => Send(new GetMyTicketQuery(ticketId));

    [HttpPost("tickets")]
    public Task<ApiResultModel<SupportTicketDto>> Open(OpenTicketCommand command) => Send(command);

    [HttpPost("tickets/{ticketId:int}/messages")]
    public Task<ApiResultModel<SupportTicketDto>> AddMessage(int ticketId, MessageRequest body) =>
        Send(new AddTicketMessageCommand(ticketId, body.Body));
}

/// <summary>The platform team's side of help requests.</summary>
[Route("api/admin/support")]
[Authorize(Policy = Policies.PlatformStaff)]
public sealed class AdminSupportController : ApiControllerBase
{
    public AdminSupportController(IMediator mediator) : base(mediator) { }

    public sealed record MessageRequest(string Body);
    public sealed record TicketStatusRequest(TicketStatus Status);

    [HttpGet("tickets")]
    public Task<ApiResultModel<PagedResultDto<SupportTicketDto>>> Search([FromQuery] TicketStatus? status, [FromQuery] int offset = 0, [FromQuery] int limit = 50) =>
        Send(new AdminSearchTicketsQuery(status, offset, limit));

    [HttpGet("tickets/{ticketId:int}")]
    public Task<ApiResultModel<SupportTicketDto>> Get(int ticketId) => Send(new AdminGetTicketQuery(ticketId));

    [HttpPost("tickets/{ticketId:int}/replies")]
    public Task<ApiResultModel<SupportTicketDto>> Reply(int ticketId, MessageRequest body) =>
        Send(new AdminReplyToTicketCommand(ticketId, body.Body));

    [HttpPost("tickets/{ticketId:int}/status")]
    public Task<ApiResultModel<SupportTicketDto>> SetStatus(int ticketId, TicketStatusRequest body) =>
        Send(new AdminSetTicketStatusCommand(ticketId, body.Status));
}
