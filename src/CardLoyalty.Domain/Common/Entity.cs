namespace CardLoyalty.Domain.Common;

public abstract class Entity
{
    public int Id { get; set; }
}

public interface IAuditable
{
    DateTime CreatedAt { get; set; }
    int? CreatedByUserId { get; set; }
    DateTime? UpdatedAt { get; set; }
    int? UpdatedByUserId { get; set; }
}

/// <summary>Entity whose audit columns are filled automatically by the DbContext interceptor.</summary>
public abstract class AuditableEntity : Entity, IAuditable
{
    public DateTime CreatedAt { get; set; }
    public int? CreatedByUserId { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public int? UpdatedByUserId { get; set; }
}
