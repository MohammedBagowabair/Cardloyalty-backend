using System.Security.Cryptography;
using CardLoyalty.Application.Common.Options;
using CardLoyalty.Application.Common.Security;
using CardLoyalty.Domain.Common;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Application.Features.Businesses;

internal static class BusinessInput
{
    public static async Task<Category> CategoryAsync(IAppDbContext db, string code, CancellationToken ct) =>
        await db.Categories.FirstOrDefaultAsync(c => c.Code == code && c.IsActive, ct)
        ?? throw new AppException(Errors.CategoryNotFound);

    public static async Task EnsureCityAsync(IAppDbContext db, int cityId, CancellationToken ct)
    {
        if (!await db.Cities.AnyAsync(c => c.Id == cityId && c.IsActive, ct))
            throw new AppException(Errors.CityNotFound);
    }

    public static string Phone(string input) =>
        PhoneNumber.TryNormalize(input, out var phone) ? phone : throw new AppException(Errors.InvalidPhone);
}

// ── POST /api/businesses — register (pending approval) ──────────────────────

public sealed record RegisterBusinessCommand(string Name, string Category, int CityId, string Phone, string? Description, string? Address)
    : IRequest<BusinessDto>;

public sealed class RegisterBusinessValidator : AbstractValidator<RegisterBusinessCommand>
{
    public RegisterBusinessValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Category).NotEmpty().MaximumLength(50);
        RuleFor(x => x.CityId).GreaterThan(0);
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(30);
        RuleFor(x => x.Description).MaximumLength(1000);
        RuleFor(x => x.Address).MaximumLength(300);
    }
}

public sealed class RegisterBusinessHandler : IRequestHandler<RegisterBusinessCommand, BusinessDto>
{
    /// <summary>Stops a single account from spamming registrations.</summary>
    private const int MaxPendingPerOwner = 3;

    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public RegisterBusinessHandler(IAppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<BusinessDto> Handle(RegisterBusinessCommand request, CancellationToken ct)
    {
        var userId = _currentUser.RequireUserId();
        var category = await BusinessInput.CategoryAsync(_db, request.Category, ct);
        await BusinessInput.EnsureCityAsync(_db, request.CityId, ct);
        var phone = BusinessInput.Phone(request.Phone);

        var pending = await _db.Businesses.CountAsync(b => b.OwnerUserId == userId && b.Status == BusinessStatus.PendingApproval, ct);
        if (pending >= MaxPendingPerOwner)
            throw new AppException(Errors.PlanLimitReached, new { maxPending = MaxPendingPerOwner });

        var name = request.Name.Trim();
        var business = new Business
        {
            Name = name,
            Description = request.Description?.Trim(),
            CategoryId = category.Id,
            CityId = request.CityId,
            Address = request.Address?.Trim(),
            PhoneNumber = phone,
            OwnerUserId = userId
        };
        business.Members.Add(new BusinessMember { UserId = userId, Role = BusinessRole.Owner, IsActive = true });
        business.Branches.Add(new Branch { Name = name, Address = request.Address?.Trim() ?? string.Empty });
        _db.Businesses.Add(business);
        await _db.SaveChangesAsync(ct);

        return await ContractQueries.BusinessAsync(_db, business.Id, ct);
    }
}

// ── PUT /api/businesses/{id} ────────────────────────────────────────────────

public sealed record UpdateBusinessCommand(int BusinessId, string Name, string Category, int CityId, string Phone,
    string? Description, string? Address) : IRequest<BusinessDto>;

public sealed class UpdateBusinessValidator : AbstractValidator<UpdateBusinessCommand>
{
    public UpdateBusinessValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Category).NotEmpty().MaximumLength(50);
        RuleFor(x => x.CityId).GreaterThan(0);
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(30);
        RuleFor(x => x.Description).MaximumLength(1000);
        RuleFor(x => x.Address).MaximumLength(300);
    }
}

public sealed class UpdateBusinessHandler : IRequestHandler<UpdateBusinessCommand, BusinessDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public UpdateBusinessHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<BusinessDto> Handle(UpdateBusinessCommand request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);
        var category = await BusinessInput.CategoryAsync(_db, request.Category, ct);
        await BusinessInput.EnsureCityAsync(_db, request.CityId, ct);

        var b = await _db.Businesses.FirstAsync(x => x.Id == request.BusinessId, ct);
        b.Name = request.Name.Trim();
        b.CategoryId = category.Id;
        b.CityId = request.CityId;
        b.PhoneNumber = BusinessInput.Phone(request.Phone);
        // Optional fields: left out (null) = keep what is stored; "" = clear it.
        if (request.Description is not null)
            b.Description = request.Description.Trim();
        if (request.Address is not null)
            b.Address = request.Address.Trim();
        await _db.SaveChangesAsync(ct);
        return await ContractQueries.BusinessAsync(_db, b.Id, ct);
    }
}

// ── POST /api/businesses/{id}/resubmit — after rejection ────────────────────

public sealed record ResubmitBusinessCommand(int BusinessId) : IRequest<BusinessDto>;

public sealed class ResubmitBusinessHandler : IRequestHandler<ResubmitBusinessCommand, BusinessDto>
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

    public async Task<BusinessDto> Handle(ResubmitBusinessCommand request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.OwnerOnly, ct);
        var b = await _db.Businesses.FirstAsync(x => x.Id == request.BusinessId, ct);
        b.Resubmit(_time.GetUtcNow().UtcDateTime);
        await _db.SaveChangesAsync(ct);
        return await ContractQueries.BusinessAsync(_db, b.Id, ct);
    }
}

// ── Branches ────────────────────────────────────────────────────────────────

public sealed record AddBranchCommand(int BusinessId, string Name, string Address, double? Latitude, double? Longitude)
    : IRequest<BranchDto>;

public sealed class AddBranchValidator : AbstractValidator<AddBranchCommand>
{
    public AddBranchValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Address).MaximumLength(300);
        RuleFor(x => x.Latitude).InclusiveBetween(-90d, 90d).When(x => x.Latitude is not null);
        RuleFor(x => x.Longitude).InclusiveBetween(-180d, 180d).When(x => x.Longitude is not null);
    }
}

public sealed class AddBranchHandler : IRequestHandler<AddBranchCommand, BranchDto>
{
    private const int MaxBranches = 20;

    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public AddBranchHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<BranchDto> Handle(AddBranchCommand request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);
        if (await _db.Branches.CountAsync(b => b.BusinessId == request.BusinessId && b.IsActive, ct) >= MaxBranches)
            throw new AppException(Errors.PlanLimitReached, new { maxBranches = MaxBranches });

        var branch = new Branch
        {
            BusinessId = request.BusinessId,
            Name = request.Name.Trim(),
            Address = request.Address?.Trim() ?? string.Empty,
            Latitude = request.Latitude,
            Longitude = request.Longitude
        };
        _db.Branches.Add(branch);
        await _db.SaveChangesAsync(ct);
        return ContractMapping.ToBranchDto(branch);
    }
}

/// <summary>Removes a branch (kept for history). Cashiers of that branch then work at every branch.</summary>
public sealed record RemoveBranchCommand(int BusinessId, int BranchId) : IRequest<BusinessDto>;

public sealed class RemoveBranchHandler : IRequestHandler<RemoveBranchCommand, BusinessDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public RemoveBranchHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<BusinessDto> Handle(RemoveBranchCommand request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);
        var branch = await _db.Branches.FirstOrDefaultAsync(b => b.Id == request.BranchId && b.BusinessId == request.BusinessId && b.IsActive, ct)
                     ?? throw new AppException(Errors.BranchNotFound);
        branch.IsActive = false;

        var members = await _db.BusinessMembers.Where(m => m.BranchId == branch.Id).ToListAsync(ct);
        foreach (var m in members)
            m.BranchId = null;

        await _db.SaveChangesAsync(ct);
        return await ContractQueries.BusinessAsync(_db, request.BusinessId, ct);
    }
}

// ── POST /api/businesses/{id}/images/{kind} — logo / cover upload ───────────

public enum BusinessImageKind
{
    Logo = 1,
    Cover = 2
}

public sealed record UploadBusinessImageCommand(int BusinessId, BusinessImageKind Kind, Stream Content, string FileName, long Length)
    : IRequest<string>;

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

        var contentType = ImageSignature.Detect(bytes) ?? throw new AppException(Errors.FileTypeNotAllowed);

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
        return ContractMapping.FileUrl(file.Id)!;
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
