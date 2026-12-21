using System.Security.Cryptography;
using CardLoyalty.Application.Common.Options;
using CardLoyalty.Application.Common.Security;
using CardLoyalty.Application.Features.Auth;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Application.Features.Businesses;

public sealed record SubscriptionInfoDto(bool IsActive, SubscriptionStatus? Status, DateTime? EndsAt, string? PlanNameAr, string? PlanNameEn);

public sealed record ManagedBusinessDto(
    int Id,
    string Name,
    string? Description,
    int CategoryId,
    int CityId,
    string? Address,
    double? Latitude,
    double? Longitude,
    string? PhoneNumber,
    string? LogoUrl,
    string? CoverUrl,
    BusinessStatus Status,
    string? StatusReason,
    BusinessRole MyRole,
    SubscriptionInfoDto Subscription,
    DateTime CreatedAt);

internal static class ManagedBusinessLoader
{
    public static async Task<ManagedBusinessDto> LoadAsync(IAppDbContext db, int businessId, BusinessRole role,
        DateTime nowUtc, CancellationToken ct)
    {
        var b = await db.Businesses.AsNoTracking().FirstAsync(x => x.Id == businessId, ct);

        var sub = await db.BusinessSubscriptions.AsNoTracking()
            .Where(s => s.BusinessId == businessId && s.Status != SubscriptionStatus.Cancelled)
            .OrderByDescending(s => s.EndsAt)
            .Select(s => new { s.Status, s.StartsAt, s.EndsAt, PlanNameAr = s.Plan != null ? s.Plan.NameAr : null, PlanNameEn = s.Plan != null ? s.Plan.NameEn : null })
            .FirstOrDefaultAsync(ct);

        var subDto = sub is null
            ? new SubscriptionInfoDto(false, null, null, null, null)
            : new SubscriptionInfoDto(sub.StartsAt <= nowUtc && sub.EndsAt > nowUtc, sub.Status, sub.EndsAt, sub.PlanNameAr, sub.PlanNameEn);

        return new ManagedBusinessDto(
            b.Id, b.Name, b.Description, b.CategoryId, b.CityId, b.Address, b.Latitude, b.Longitude, b.PhoneNumber,
            FileUrls.For(b.LogoFileId), FileUrls.For(b.CoverFileId),
            b.Status, b.StatusReason, role, subDto, b.CreatedAt);
    }
}

// ── POST /api/businesses — owner registers a new business (pending approval) ──

public sealed record RegisterBusinessCommand(
    string Name,
    string? Description,
    int CategoryId,
    int CityId,
    string? Address,
    double? Latitude,
    double? Longitude,
    string? PhoneNumber) : IRequest<ManagedBusinessDto>;

public sealed class RegisterBusinessValidator : AbstractValidator<RegisterBusinessCommand>
{
    public RegisterBusinessValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Description).MaximumLength(1000);
        RuleFor(x => x.CategoryId).GreaterThan(0);
        RuleFor(x => x.CityId).GreaterThan(0);
        RuleFor(x => x.Address).MaximumLength(300);
        RuleFor(x => x.Latitude).InclusiveBetween(-90d, 90d).When(x => x.Latitude is not null);
        RuleFor(x => x.Longitude).InclusiveBetween(-180d, 180d).When(x => x.Longitude is not null);
        RuleFor(x => x.PhoneNumber).MaximumLength(30);
    }
}

public sealed class RegisterBusinessHandler : IRequestHandler<RegisterBusinessCommand, ManagedBusinessDto>
{
    /// <summary>Stops a single account from spamming registrations.</summary>
    private const int MaxPendingPerOwner = 3;

    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;

    public RegisterBusinessHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider time)
    {
        _db = db;
        _currentUser = currentUser;
        _time = time;
    }

    public async Task<ManagedBusinessDto> Handle(RegisterBusinessCommand request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        await BusinessInputChecks.EnsureCategoryAndCityAsync(_db, request.CategoryId, request.CityId, ct);

        var pending = await _db.Businesses.CountAsync(
            b => b.OwnerUserId == userId && b.Status == BusinessStatus.PendingApproval, ct);
        if (pending >= MaxPendingPerOwner)
            throw new AppException(Errors.PlanLimitReached, new { maxPending = MaxPendingPerOwner });

        var business = new Business
        {
            Name = request.Name.Trim(),
            Description = request.Description?.Trim(),
            CategoryId = request.CategoryId,
            CityId = request.CityId,
            Address = request.Address?.Trim(),
            Latitude = request.Latitude,
            Longitude = request.Longitude,
            PhoneNumber = request.PhoneNumber?.Trim(),
            OwnerUserId = userId
        };
        business.Members.Add(new BusinessMember { UserId = userId, Role = BusinessRole.Owner, IsActive = true });
        _db.Businesses.Add(business);
        await _db.SaveChangesAsync(ct);

        return await ManagedBusinessLoader.LoadAsync(_db, business.Id, BusinessRole.Owner, _time.GetUtcNow().UtcDateTime, ct);
    }
}

internal static class BusinessInputChecks
{
    public static async Task EnsureCategoryAndCityAsync(IAppDbContext db, int categoryId, int cityId, CancellationToken ct)
    {
        if (!await db.Categories.AnyAsync(c => c.Id == categoryId && c.IsActive, ct))
            throw new AppException(Errors.CategoryNotFound);
        if (!await db.Cities.AnyAsync(c => c.Id == cityId && c.IsActive, ct))
            throw new AppException(Errors.CityNotFound);
    }
}

// ── GET /api/businesses/{id} — management view ──────────────────────────────

public sealed record GetManagedBusinessQuery(int BusinessId) : IRequest<ManagedBusinessDto>;

public sealed class GetManagedBusinessHandler : IRequestHandler<GetManagedBusinessQuery, ManagedBusinessDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly TimeProvider _time;

    public GetManagedBusinessHandler(IAppDbContext db, IBusinessAccessService access, TimeProvider time)
    {
        _db = db;
        _access = access;
        _time = time;
    }

    public async Task<ManagedBusinessDto> Handle(GetManagedBusinessQuery request, CancellationToken ct)
    {
        var member = await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.AnyStaff, ct);
        return await ManagedBusinessLoader.LoadAsync(_db, request.BusinessId, member.Role, _time.GetUtcNow().UtcDateTime, ct);
    }
}

// ── PUT /api/businesses/{id} ────────────────────────────────────────────────

public sealed record UpdateBusinessCommand(
    int BusinessId,
    string Name,
    string? Description,
    int CategoryId,
    int CityId,
    string? Address,
    double? Latitude,
    double? Longitude,
    string? PhoneNumber) : IRequest<ManagedBusinessDto>;

public sealed class UpdateBusinessValidator : AbstractValidator<UpdateBusinessCommand>
{
    public UpdateBusinessValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Description).MaximumLength(1000);
        RuleFor(x => x.CategoryId).GreaterThan(0);
        RuleFor(x => x.CityId).GreaterThan(0);
        RuleFor(x => x.Address).MaximumLength(300);
        RuleFor(x => x.Latitude).InclusiveBetween(-90d, 90d).When(x => x.Latitude is not null);
        RuleFor(x => x.Longitude).InclusiveBetween(-180d, 180d).When(x => x.Longitude is not null);
        RuleFor(x => x.PhoneNumber).MaximumLength(30);
    }
}

public sealed class UpdateBusinessHandler : IRequestHandler<UpdateBusinessCommand, ManagedBusinessDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly TimeProvider _time;

    public UpdateBusinessHandler(IAppDbContext db, IBusinessAccessService access, TimeProvider time)
    {
        _db = db;
        _access = access;
        _time = time;
    }

    public async Task<ManagedBusinessDto> Handle(UpdateBusinessCommand request, CancellationToken ct)
    {
        var member = await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);
        await BusinessInputChecks.EnsureCategoryAndCityAsync(_db, request.CategoryId, request.CityId, ct);

        var b = await _db.Businesses.FirstAsync(x => x.Id == request.BusinessId, ct);
        b.Name = request.Name.Trim();
        b.Description = request.Description?.Trim();
        b.CategoryId = request.CategoryId;
        b.CityId = request.CityId;
        b.Address = request.Address?.Trim();
        b.Latitude = request.Latitude;
        b.Longitude = request.Longitude;
        b.PhoneNumber = request.PhoneNumber?.Trim();
        await _db.SaveChangesAsync(ct);

        return await ManagedBusinessLoader.LoadAsync(_db, b.Id, member.Role, _time.GetUtcNow().UtcDateTime, ct);
    }
}

// ── POST /api/businesses/{id}/resubmit — after rejection ────────────────────

public sealed record ResubmitBusinessCommand(int BusinessId) : IRequest<ManagedBusinessDto>;

public sealed class ResubmitBusinessHandler : IRequestHandler<ResubmitBusinessCommand, ManagedBusinessDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly TimeProvider _time;

    public ResubmitBusinessHandler(IAppDbContext db, IBusinessAccessService access, TimeProvider time)
    {
        _db = db;
        _access = access;
        _time = time;
    }

    public async Task<ManagedBusinessDto> Handle(ResubmitBusinessCommand request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.OwnerOnly, ct);
        var now = _time.GetUtcNow().UtcDateTime;
        var b = await _db.Businesses.FirstAsync(x => x.Id == request.BusinessId, ct);
        b.Resubmit(now);
        await _db.SaveChangesAsync(ct);
        return await ManagedBusinessLoader.LoadAsync(_db, b.Id, BusinessRole.Owner, now, ct);
    }
}

// ── POST /api/businesses/{id}/images/{kind} — logo / cover upload ───────────

public enum BusinessImageKind
{
    Logo = 1,
    Cover = 2
}

public sealed record UploadBusinessImageCommand(
    int BusinessId,
    BusinessImageKind Kind,
    Stream Content,
    string FileName,
    long Length) : IRequest<string>;

public sealed class UploadBusinessImageHandler : IRequestHandler<UploadBusinessImageCommand, string>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;
    private readonly IFileStorage _storage;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;
    private readonly FileStorageOptions _options;

    public UploadBusinessImageHandler(IAppDbContext db, IBusinessAccessService access, IFileStorage storage,
        ICurrentUser currentUser, TimeProvider time, IOptions<FileStorageOptions> options)
    {
        _db = db;
        _access = access;
        _storage = storage;
        _currentUser = currentUser;
        _time = time;
        _options = options.Value;
    }

    public async Task<string> Handle(UploadBusinessImageCommand request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);

        if (request.Length <= 0)
            throw new AppException(Errors.FileEmpty);
        if (request.Length > _options.MaxImageBytes)
            throw new AppException(Errors.FileTooLarge, new { maxBytes = _options.MaxImageBytes });

        var extension = Path.GetExtension(request.FileName).ToLowerInvariant();
        if (!_options.AllowedImageExtensions.Contains(extension))
            throw new AppException(Errors.FileTypeNotAllowed);

        using var buffer = new MemoryStream();
        await request.Content.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        if (bytes.Length == 0)
            throw new AppException(Errors.FileEmpty);
        if (bytes.Length > _options.MaxImageBytes)
            throw new AppException(Errors.FileTooLarge, new { maxBytes = _options.MaxImageBytes });

        var contentType = ImageSignature.Detect(bytes)
                          ?? throw new AppException(Errors.FileTypeNotAllowed);

        buffer.Position = 0;
        var folder = request.Kind == BusinessImageKind.Logo ? "logos" : "covers";
        var path = await _storage.SaveAsync(buffer, folder, extension, ct);

        var file = new MediaFile
        {
            OriginalName = Path.GetFileName(request.FileName),
            StoragePath = path,
            ContentType = contentType,
            SizeBytes = bytes.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            UploadedByUserId = _currentUser.UserId,
            CreatedAt = _time.GetUtcNow().UtcDateTime
        };
        _db.MediaFiles.Add(file);

        var business = await _db.Businesses.FirstAsync(b => b.Id == request.BusinessId, ct);
        if (request.Kind == BusinessImageKind.Logo)
            business.LogoFile = file;
        else
            business.CoverFile = file;

        await _db.SaveChangesAsync(ct);
        return FileUrls.For(file.Id)!;
    }
}

/// <summary>Checks magic bytes so a renamed executable can never be stored as an image.</summary>
public static class ImageSignature
{
    public static string? Detect(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
            return "image/jpeg";
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 &&
            b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A)
            return "image/png";
        if (b.Length >= 12 && b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F' &&
            b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P')
            return "image/webp";
        return null;
    }
}
