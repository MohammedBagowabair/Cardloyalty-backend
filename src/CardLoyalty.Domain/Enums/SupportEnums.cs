namespace CardLoyalty.Domain.Enums;

/// <summary>Where a help request stands: with the team, waiting for the user, or done.</summary>
public enum TicketStatus
{
    Open = 0,
    Waiting = 1,
    Resolved = 2
}

/// <summary>Which hat the person wore when they asked for help.</summary>
public enum TicketRequesterRole
{
    Customer = 0,
    Owner = 1,
    Cashier = 2
}
