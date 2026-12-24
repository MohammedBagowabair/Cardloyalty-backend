using CardLoyalty.Application.Common.Behaviors;

namespace CardLoyalty.Application.Features.Support;

public sealed record SupportMessageDto(string AuthorName, bool FromTeam, string Body, DateTime SentAt);

public sealed record SupportTicketDto(
    int Id,
    int RequesterId,
    string RequesterName,
    string RequesterPhone,
    TicketRequesterRole RequesterRole,
    int? BusinessId,
    string Subject,
    TicketStatus Status,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    IReadOnlyList<SupportMessageDto> Messages);

internal static class SupportLoad
{
    /// <summary>Unresolved requests one person may have at a time (spam guard).</summary>
    public const int MaxOpenTicketsPerUser = 5;
    public const int MaxBody = 2000;
    public const int MaxSubject = 150;

    public static IQueryable<SupportTicket> WithDetails(this IQueryable<SupportTicket> query) =>
        query.Include(t => t.Requester)
            .Include(t => t.Messages).ThenInclude(m => m.Author);

    public static SupportTicketDto ToDto(SupportTicket t) => new(
        t.Id,
        t.RequesterUserId,
        t.Requester.FullName,
        t.Requester.PhoneNumber,
        t.RequesterRole,
        t.BusinessId,
        t.Subject,
        t.Status,
        t.CreatedAt,
        t.UpdatedAt,
        t.Messages.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id)
            .Select(m => new SupportMessageDto(m.Author.FullName, m.FromTeam, m.Body, m.CreatedAt))
            .ToList());

    public static async Task<SupportTicketDto> ReloadAsync(IAppDbContext db, int ticketId, CancellationToken ct)
    {
        var ticket = await db.SupportTickets.AsNoTracking().WithDetails().FirstAsync(t => t.Id == ticketId, ct);
        return ToDto(ticket);
    }
}

// ── The signed-in user's own requests ───────────────────────────────────────

public sealed record GetMyTicketsQuery : IRequest<List<SupportTicketDto>>;

public sealed class GetMyTicketsHandler : IRequestHandler<GetMyTicketsQuery, List<SupportTicketDto>>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetMyTicketsHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<List<SupportTicketDto>> Handle(GetMyTicketsQuery request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var tickets = await _db.SupportTickets.AsNoTracking().WithDetails()
            .Where(t => t.RequesterUserId == userId)
            .OrderByDescending(t => t.UpdatedAt).ThenByDescending(t => t.Id)
            .Take(50)
            .ToListAsync(ct);
        return tickets.Select(SupportLoad.ToDto).ToList();
    }
}

public sealed record GetMyTicketQuery(int TicketId) : IRequest<SupportTicketDto>;

public sealed class GetMyTicketHandler : IRequestHandler<GetMyTicketQuery, SupportTicketDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetMyTicketHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<SupportTicketDto> Handle(GetMyTicketQuery request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var ticket = await _db.SupportTickets.AsNoTracking().WithDetails()
                         .FirstOrDefaultAsync(t => t.Id == request.TicketId && t.RequesterUserId == userId, ct)
                     ?? throw new AppException(Errors.NotFound);
        return SupportLoad.ToDto(ticket);
    }
}

/// <summary>Opens a request. With a BusinessId the caller must work there (owner or staff).</summary>
public sealed record OpenTicketCommand(string Subject, string Message, int? BusinessId) : IRequest<SupportTicketDto>;

public sealed class OpenTicketValidator : AbstractValidator<OpenTicketCommand>
{
    public OpenTicketValidator()
    {
        RuleFor(x => x.Subject).NotEmpty().MaximumLength(SupportLoad.MaxSubject);
        RuleFor(x => x.Message).NotEmpty().MaximumLength(SupportLoad.MaxBody);
    }
}

public sealed class OpenTicketHandler : IRequestHandler<OpenTicketCommand, SupportTicketDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;

    public OpenTicketHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider time)
    {
        _db = db;
        _currentUser = currentUser;
        _time = time;
    }

    public async Task<SupportTicketDto> Handle(OpenTicketCommand request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var openCount = await _db.SupportTickets.CountAsync(t => t.RequesterUserId == userId && t.Status != TicketStatus.Resolved, ct);
        if (openCount >= SupportLoad.MaxOpenTicketsPerUser)
            throw new AppException(Errors.Validation, new Dictionary<string, string[]>
            {
                ["subject"] = [$"You already have {SupportLoad.MaxOpenTicketsPerUser} open requests. Please wait for a reply."]
            });

        var role = TicketRequesterRole.Customer;
        if (request.BusinessId is { } businessId)
        {
            var member = await _db.BusinessMembers.AsNoTracking()
                             .FirstOrDefaultAsync(m => m.BusinessId == businessId && m.UserId == userId && m.IsActive, ct)
                         ?? throw new AppException(Errors.NotBusinessMember);
            role = member.Role == BusinessRole.Owner ? TicketRequesterRole.Owner : TicketRequesterRole.Cashier;
        }

        var now = _time.GetUtcNow().UtcDateTime;
        var ticket = new SupportTicket
        {
            RequesterUserId = userId,
            RequesterRole = role,
            BusinessId = request.BusinessId,
            Subject = request.Subject.Trim(),
            Status = TicketStatus.Open,
            CreatedAt = now,
            UpdatedAt = now,
            Messages = [new SupportTicketMessage { AuthorUserId = userId, FromTeam = false, Body = request.Message.Trim(), CreatedAt = now }]
        };
        _db.SupportTickets.Add(ticket);
        await _db.SaveChangesAsync(ct);
        return await SupportLoad.ReloadAsync(_db, ticket.Id, ct);
    }
}

/// <summary>The user writes again; the request goes back to the team (and reopens if it was resolved).</summary>
public sealed record AddTicketMessageCommand(int TicketId, string Body) : IRequest<SupportTicketDto>;

public sealed class AddTicketMessageValidator : AbstractValidator<AddTicketMessageCommand>
{
    public AddTicketMessageValidator() => RuleFor(x => x.Body).NotEmpty().MaximumLength(SupportLoad.MaxBody);
}

public sealed class AddTicketMessageHandler : IRequestHandler<AddTicketMessageCommand, SupportTicketDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;

    public AddTicketMessageHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider time)
    {
        _db = db;
        _currentUser = currentUser;
        _time = time;
    }

    public async Task<SupportTicketDto> Handle(AddTicketMessageCommand request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var ticket = await _db.SupportTickets.FirstOrDefaultAsync(t => t.Id == request.TicketId && t.RequesterUserId == userId, ct)
                     ?? throw new AppException(Errors.NotFound);
        var now = _time.GetUtcNow().UtcDateTime;
        _db.SupportTicketMessages.Add(new SupportTicketMessage
        {
            TicketId = ticket.Id, AuthorUserId = userId, FromTeam = false, Body = request.Body.Trim(), CreatedAt = now
        });
        ticket.Status = TicketStatus.Open;
        ticket.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        return await SupportLoad.ReloadAsync(_db, ticket.Id, ct);
    }
}

// ── Platform team ───────────────────────────────────────────────────────────

public sealed record AdminSearchTicketsQuery(TicketStatus? Status, int Offset = 0, int Limit = 50)
    : IRequest<PagedResultDto<SupportTicketDto>>;

public sealed class AdminSearchTicketsHandler : IRequestHandler<AdminSearchTicketsQuery, PagedResultDto<SupportTicketDto>>
{
    private readonly IAppDbContext _db;

    public AdminSearchTicketsHandler(IAppDbContext db) => _db = db;

    public async Task<PagedResultDto<SupportTicketDto>> Handle(AdminSearchTicketsQuery request, CancellationToken ct)
    {
        var query = _db.SupportTickets.AsNoTracking();
        if (request.Status is { } status)
            query = query.Where(t => t.Status == status);
        var total = await query.CountAsync(ct);
        var tickets = await query.WithDetails()
            .OrderByDescending(t => t.UpdatedAt).ThenByDescending(t => t.Id)
            .Skip(Math.Max(0, request.Offset))
            .Take(Math.Clamp(request.Limit, 1, 100))
            .ToListAsync(ct);
        return new PagedResultDto<SupportTicketDto>(tickets.Select(SupportLoad.ToDto).ToList(), total);
    }
}

public sealed record AdminGetTicketQuery(int TicketId) : IRequest<SupportTicketDto>;

public sealed class AdminGetTicketHandler : IRequestHandler<AdminGetTicketQuery, SupportTicketDto>
{
    private readonly IAppDbContext _db;

    public AdminGetTicketHandler(IAppDbContext db) => _db = db;

    public async Task<SupportTicketDto> Handle(AdminGetTicketQuery request, CancellationToken ct)
    {
        var ticket = await _db.SupportTickets.AsNoTracking().WithDetails().FirstOrDefaultAsync(t => t.Id == request.TicketId, ct)
                     ?? throw new AppException(Errors.NotFound);
        return SupportLoad.ToDto(ticket);
    }
}

/// <summary>A team reply: the request then waits for the user, who gets a notification.</summary>
public sealed record AdminReplyToTicketCommand(int TicketId, string Body) : IRequest<SupportTicketDto>, IAuditedCommand;

public sealed class AdminReplyToTicketValidator : AbstractValidator<AdminReplyToTicketCommand>
{
    public AdminReplyToTicketValidator() => RuleFor(x => x.Body).NotEmpty().MaximumLength(SupportLoad.MaxBody);
}

public sealed class AdminReplyToTicketHandler : IRequestHandler<AdminReplyToTicketCommand, SupportTicketDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;
    private readonly INotificationService _notifications;

    public AdminReplyToTicketHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider time, INotificationService notifications)
    {
        _db = db;
        _currentUser = currentUser;
        _time = time;
        _notifications = notifications;
    }

    public async Task<SupportTicketDto> Handle(AdminReplyToTicketCommand request, CancellationToken ct)
    {
        var staffId = _currentUser.RequireUserId();
        var ticket = await _db.SupportTickets.FirstOrDefaultAsync(t => t.Id == request.TicketId, ct)
                     ?? throw new AppException(Errors.NotFound);
        var now = _time.GetUtcNow().UtcDateTime;
        _db.SupportTicketMessages.Add(new SupportTicketMessage
        {
            TicketId = ticket.Id, AuthorUserId = staffId, FromTeam = true, Body = request.Body.Trim(), CreatedAt = now
        });
        ticket.Status = TicketStatus.Waiting;
        ticket.UpdatedAt = now;
        _notifications.Add(ticket.RequesterUserId, NotificationType.General, "رد من فريق الدعم", ticket.Subject, new { ticketId = ticket.Id });
        await _db.SaveChangesAsync(ct);
        await _notifications.PushPendingAsync(ct);
        return await SupportLoad.ReloadAsync(_db, ticket.Id, ct);
    }
}

public sealed record AdminSetTicketStatusCommand(int TicketId, TicketStatus Status) : IRequest<SupportTicketDto>, IAuditedCommand;

public sealed class AdminSetTicketStatusHandler : IRequestHandler<AdminSetTicketStatusCommand, SupportTicketDto>
{
    private readonly IAppDbContext _db;
    private readonly TimeProvider _time;

    public AdminSetTicketStatusHandler(IAppDbContext db, TimeProvider time)
    {
        _db = db;
        _time = time;
    }

    public async Task<SupportTicketDto> Handle(AdminSetTicketStatusCommand request, CancellationToken ct)
    {
        var ticket = await _db.SupportTickets.FirstOrDefaultAsync(t => t.Id == request.TicketId, ct)
                     ?? throw new AppException(Errors.NotFound);
        ticket.Status = request.Status;
        ticket.UpdatedAt = _time.GetUtcNow().UtcDateTime;
        await _db.SaveChangesAsync(ct);
        return await SupportLoad.ReloadAsync(_db, ticket.Id, ct);
    }
}
