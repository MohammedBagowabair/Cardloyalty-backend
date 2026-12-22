namespace CardLoyalty.Application.Features.Admin;

public sealed record AdminAuditEntryDto(int Id, DateTime CreatedAt, int? ActorUserId, string? ActorName, string Action,
    string Details, string? IpAddress);

// ── GET /api/admin/audit — changes made from the admin panel, newest first ──

public sealed record AdminGetAuditLogQuery(string? Action, int? ActorUserId, int Page = 1, int PageSize = 50)
    : IRequest<PagedList<AdminAuditEntryDto>>;

public sealed class AdminGetAuditLogHandler : IRequestHandler<AdminGetAuditLogQuery, PagedList<AdminAuditEntryDto>>
{
    private readonly IAppDbContext _db;

    public AdminGetAuditLogHandler(IAppDbContext db) => _db = db;

    public async Task<PagedList<AdminAuditEntryDto>> Handle(AdminGetAuditLogQuery request, CancellationToken ct)
    {
        var page = Math.Max(1, request.Page);
        var size = Math.Clamp(request.PageSize, 1, 200);
        var query = _db.AdminAuditEntries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(request.Action))
            query = query.Where(a => a.Action == request.Action);
        if (request.ActorUserId is not null)
            query = query.Where(a => a.ActorUserId == request.ActorUserId);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(a => a.Id)
            .Skip((page - 1) * size)
            .Take(size)
            .Select(a => new AdminAuditEntryDto(a.Id, a.CreatedAt, a.ActorUserId,
                a.Actor == null ? null : a.Actor.FullName, a.Action, a.Details, a.IpAddress))
            .ToListAsync(ct);
        return new PagedList<AdminAuditEntryDto>(items, total, page, size);
    }
}
