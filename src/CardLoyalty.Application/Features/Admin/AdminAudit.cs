namespace CardLoyalty.Application.Features.Admin;

/// <param name="TargetName">Name of the business, program, user, city or category the change was about.</param>
public sealed record AdminAuditEntryDto(int Id, DateTime CreatedAt, int? ActorUserId, string? ActorName, string Action,
    string Details, string? IpAddress, string? TargetName = null);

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
        return new PagedList<AdminAuditEntryDto>(await WithTargetNamesAsync(items, ct), total, page, size);
    }

    /// <summary>Looks up the names of the records the changes were about (ids are in the request JSON).</summary>
    private async Task<List<AdminAuditEntryDto>> WithTargetNamesAsync(List<AdminAuditEntryDto> items, CancellationToken ct)
    {
        static int? IdOf(string json, string key)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                return doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number
                    ? v.GetInt32()
                    : null;
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        var businessIds = items.Select(i => IdOf(i.Details, "businessId")).OfType<int>().Distinct().ToList();
        var userIds = items.Select(i => IdOf(i.Details, "userId")).OfType<int>().Distinct().ToList();
        var programIds = items.Select(i => IdOf(i.Details, "programId")).OfType<int>().Distinct().ToList();
        var businesses = await _db.Businesses.AsNoTracking().Where(b => businessIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, b => b.Name, ct);
        var users = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var programs = await _db.LoyaltyPrograms.AsNoTracking().Where(p => programIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, ct);

        return items.Select(i => i with
        {
            TargetName = IdOf(i.Details, "businessId") is int b && businesses.TryGetValue(b, out var bn) ? bn
                : IdOf(i.Details, "programId") is int p && programs.TryGetValue(p, out var pn) ? pn
                : IdOf(i.Details, "userId") is int u && users.TryGetValue(u, out var un) ? un
                : null
        }).ToList();
    }
}
