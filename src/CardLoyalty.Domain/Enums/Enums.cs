namespace CardLoyalty.Domain.Enums;

/// <summary>Role on the platform team (admin panel). Every user is implicitly a customer.</summary>
public enum PlatformRole
{
    None = 0,
    Support = 1,
    Admin = 2
}

/// <summary>Role of a user inside one business.</summary>
public enum BusinessRole
{
    Owner = 1,
    Manager = 2,
    Cashier = 3
}

public enum BusinessStatus
{
    PendingApproval = 0,
    Active = 1,
    Suspended = 2,
    Rejected = 3
}

public enum StampTransactionType
{
    /// <summary>Stamps added by a cashier during a visit.</summary>
    Stamp = 1,
    /// <summary>A reward stage handed to the customer.</summary>
    Redemption = 2,
    /// <summary>Undo of an earlier stamp transaction.</summary>
    Reversal = 3,
    /// <summary>Manual correction by owner/manager (positive or negative count).</summary>
    Adjust = 4
}

public enum ProgramStatus
{
    Draft = 0,
    Active = 1,
    Paused = 2,
    Archived = 3
}

public enum OtpPurpose
{
    Login = 1
}

public enum SubscriptionStatus
{
    Trial = 1,
    Active = 2,
    Cancelled = 3
}

public enum NotificationType
{
    General = 0,
    StampEarned = 1,
    RewardUnlocked = 2,
    RewardRedeemed = 3,
    StampsRevoked = 4,
    BusinessApproved = 10,
    BusinessRejected = 11,
    BusinessSuspended = 12,
    AddedAsStaff = 13
}

public enum DevicePlatform
{
    Android = 1,
    Ios = 2,
    Web = 3
}
