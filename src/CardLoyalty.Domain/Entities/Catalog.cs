using CardLoyalty.Domain.Common;
using CardLoyalty.Domain.Enums;

namespace CardLoyalty.Domain.Entities;

public class City : AuditableEntity
{
    public string NameAr { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public class Category : AuditableEntity
{
    public string NameAr { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    /// <summary>Stable code shared with the mobile app's BusinessCategory enum
    /// (cafe, juiceDessert, fastFood, barberSalon, carService).</summary>
    public string Code { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public class MediaFile : Entity
{
    public string OriginalName { get; set; } = string.Empty;
    /// <summary>Relative path under the storage root, e.g. "logos/2026/12/ab12....webp".</summary>
    public string StoragePath { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public int? UploadedByUserId { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class Notification : Entity
{
    public int UserId { get; set; }
    public NotificationType Type { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    /// <summary>Small JSON payload the app uses for deep links, e.g. {"businessId":3,"cardId":12}.</summary>
    public string? DataJson { get; set; }
    public bool IsRead { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReadAt { get; set; }
}
