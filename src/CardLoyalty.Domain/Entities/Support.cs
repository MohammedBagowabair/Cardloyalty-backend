using CardLoyalty.Domain.Common;
using CardLoyalty.Domain.Enums;

namespace CardLoyalty.Domain.Entities;

/// <summary>A help request from a customer or shop staff to the platform team. Never deleted.</summary>
public class SupportTicket : Entity
{
    public int RequesterUserId { get; set; }
    public User Requester { get; set; } = null!;
    public TicketRequesterRole RequesterRole { get; set; }
    /// <summary>The shop the request is about, when sent by its staff.</summary>
    public int? BusinessId { get; set; }
    public string Subject { get; set; } = string.Empty;
    public TicketStatus Status { get; set; } = TicketStatus.Open;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<SupportTicketMessage> Messages { get; set; } = new();
}

public class SupportTicketMessage : Entity
{
    public int TicketId { get; set; }
    public int AuthorUserId { get; set; }
    public User Author { get; set; } = null!;
    /// <summary>True for replies from the platform team.</summary>
    public bool FromTeam { get; set; }
    public string Body { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}
