using System.Text.Json;
using System.Text.Json.Nodes;

namespace CardLoyalty.Application.Common.Behaviors;

/// <summary>Admin commands that are written to the audit log once they succeed.</summary>
public interface IAuditedCommand;

/// <summary>Records every successful <see cref="IAuditedCommand"/> in <c>AdminAuditEntries</c>.</summary>
public sealed class AuditBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] Secret = ["password", "accessToken", "apiKey"];

    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;

    public AuditBehavior(IAppDbContext db, ICurrentUser currentUser, TimeProvider time)
    {
        _db = db;
        _currentUser = currentUser;
        _time = time;
    }

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (request is not IAuditedCommand)
            return await next();

        var response = await next();

        var details = JsonSerializer.SerializeToNode(request, request.GetType(), Json) as JsonObject ?? new JsonObject();
        foreach (var key in Secret)
            if (details.ContainsKey(key))
                details[key] = "***";
        var name = request.GetType().Name;
        if (name.StartsWith("Admin")) name = name[5..];
        if (name.EndsWith("Command")) name = name[..^7];

        var text = details.ToJsonString(Json);
        if (text.Length > 4000) text = text[..4000];

        _db.AdminAuditEntries.Add(new AdminAuditEntry
        {
            ActorUserId = _currentUser.UserId,
            Action = name,
            Details = text,
            IpAddress = _currentUser.IpAddress,
            CreatedAt = _time.GetUtcNow().UtcDateTime
        });
        await _db.SaveChangesAsync(cancellationToken);
        return response;
    }
}
