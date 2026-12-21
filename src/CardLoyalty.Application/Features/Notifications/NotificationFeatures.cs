namespace CardLoyalty.Application.Features.Notifications;

public sealed record NotificationDto(
    int Id,
    NotificationType Type,
    string Title,
    string Body,
    string? DataJson,
    bool IsRead,
    DateTime CreatedAt);

public sealed record GetNotificationsQuery(bool UnreadOnly = false, int Page = 1, int PageSize = 20)
    : IRequest<PagedList<NotificationDto>>;

public sealed class GetNotificationsHandler : IRequestHandler<GetNotificationsQuery, PagedList<NotificationDto>>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetNotificationsHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public Task<PagedList<NotificationDto>> Handle(GetNotificationsQuery request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var query = _db.Notifications.AsNoTracking().Where(n => n.UserId == userId);
        if (request.UnreadOnly)
            query = query.Where(n => !n.IsRead);

        return query.OrderByDescending(n => n.CreatedAt)
            .Select(n => new NotificationDto(n.Id, n.Type, n.Title, n.Body, n.DataJson, n.IsRead, n.CreatedAt))
            .ToPagedListAsync(request.Page, request.PageSize, ct);
    }
}

public sealed record GetUnreadCountQuery : IRequest<int>;

public sealed class GetUnreadCountHandler : IRequestHandler<GetUnreadCountQuery, int>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetUnreadCountHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public Task<int> Handle(GetUnreadCountQuery request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        return _db.Notifications.CountAsync(n => n.UserId == userId && !n.IsRead, ct);
    }
}

/// <summary>Marks one notification (Id) or all (Id = null) as read.</summary>
public sealed record MarkNotificationsReadCommand(int? NotificationId) : IRequest<int>;

public sealed class MarkNotificationsReadHandler : IRequestHandler<MarkNotificationsReadCommand, int>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;

    public MarkNotificationsReadHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider time)
    {
        _db = db;
        _currentUser = currentUser;
        _time = time;
    }

    public async Task<int> Handle(MarkNotificationsReadCommand request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var now = _time.GetUtcNow().UtcDateTime;

        var query = _db.Notifications.Where(n => n.UserId == userId && !n.IsRead);
        if (request.NotificationId is not null)
            query = query.Where(n => n.Id == request.NotificationId);

        var items = await query.Take(500).ToListAsync(ct);
        foreach (var n in items)
        {
            n.IsRead = true;
            n.ReadAt = now;
        }
        await _db.SaveChangesAsync(ct);
        return items.Count;
    }
}
