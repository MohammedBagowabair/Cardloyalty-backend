using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace CardLoyalty.Api.Controllers;

/// <summary>Serves public images (business logos / covers). Files are content-addressed, so cache hard.</summary>
[Route("api/files")]
[AllowAnonymous]
[ApiController]
public sealed class FilesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IFileStorage _storage;

    public FilesController(IAppDbContext db, IFileStorage storage)
    {
        _db = db;
        _storage = storage;
    }

    [HttpGet("{id:int}")]
    [EnableRateLimiting(RateLimits.Public)]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        var file = await _db.MediaFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct);
        if (file is null)
            return NotFound();

        var stream = await _storage.OpenReadAsync(file.StoragePath, ct);
        if (stream is null)
            return NotFound();

        Response.Headers[HeaderNames.CacheControl] = "public, max-age=604800, immutable";
        return File(stream, file.ContentType, enableRangeProcessing: false);
    }
}
