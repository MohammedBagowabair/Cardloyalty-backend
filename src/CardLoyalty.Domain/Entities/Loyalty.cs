using CardLoyalty.Domain.Common;
using CardLoyalty.Domain.Enums;
using CardLoyalty.Domain.Exceptions;

namespace CardLoyalty.Domain.Entities;

/// <summary>
/// A stamp card defined by a business, e.g. "Buy 10 coffees": 5 stamps → free cookie,
/// 10 stamps → free coffee. When the card is full it starts a new cycle automatically.
/// </summary>
public class LoyaltyProgram : AuditableEntity
{
    public const int MinStamps = 2;
    public const int MaxStamps = 50;

    public int BusinessId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    /// <summary>Stamps needed to complete one card (one cycle).</summary>
    public int StampsRequired { get; set; }
    /// <summary>Maximum stamps a cashier may give in a single scan (e.g. 3 coffees bought at once).</summary>
    public int MaxStampsPerVisit { get; set; } = 1;
    /// <summary>Minimum minutes between two stamp scans on the same card (anti-fraud). 0 = no limit.</summary>
    public int MinMinutesBetweenStamps { get; set; } = 5;
    /// <summary>Maximum stamps one customer can receive per local day on this program. 0 = no limit.</summary>
    public int MaxStampsPerDay { get; set; } = 5;
    /// <summary>Days an unlocked reward stays valid. Null = never expires.</summary>
    public int? RewardValidityDays { get; set; }
    public bool IsActive { get; set; } = true;

    public Business Business { get; set; } = null!;
    public ICollection<ProgramReward> Rewards { get; set; } = new List<ProgramReward>();

    /// <summary>Returns problems with the reward ladder; empty when valid.</summary>
    public static List<string> ValidateStructure(int stampsRequired, IReadOnlyCollection<int> thresholds)
    {
        var problems = new List<string>();
        if (stampsRequired < MinStamps || stampsRequired > MaxStamps)
            problems.Add($"StampsRequired must be between {MinStamps} and {MaxStamps}.");
        if (thresholds.Count == 0)
            problems.Add("At least one reward is required.");
        if (thresholds.Any(t => t < 1 || t > stampsRequired))
            problems.Add("Every reward threshold must be between 1 and StampsRequired.");
        if (thresholds.Distinct().Count() != thresholds.Count)
            problems.Add("Reward thresholds must be unique.");
        if (!thresholds.Contains(stampsRequired))
            problems.Add("The final reward must be at exactly StampsRequired stamps.");
        return problems;
    }
}

public class ProgramReward : Entity
{
    public int ProgramId { get; set; }
    /// <summary>Stamp count (within one cycle) that unlocks this reward.</summary>
    public int StampThreshold { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }

    public LoyaltyProgram Program { get; set; } = null!;
}

/// <summary>Result of adding stamps: which reward stages were crossed and in which cycle.</summary>
public sealed record UnlockedStage(ProgramReward Reward, int CycleNumber);

/// <summary>One customer's card in one program. Created on the first stamp.</summary>
public class LoyaltyCard : Entity
{
    public int ProgramId { get; set; }
    public int BusinessId { get; set; }
    public int CustomerId { get; set; }
    /// <summary>Stamps in the current cycle (0 .. StampsRequired-1).</summary>
    public int CurrentStamps { get; private set; }
    /// <summary>How many full cards the customer has completed.</summary>
    public int CompletedCycles { get; private set; }
    public int TotalStampsEarned { get; private set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastStampAt { get; private set; }
    /// <summary>Optimistic concurrency token — changes on every mutation.</summary>
    public Guid ConcurrencyStamp { get; private set; } = Guid.NewGuid();

    public LoyaltyProgram Program { get; set; } = null!;
    public Business Business { get; set; } = null!;
    public User Customer { get; set; } = null!;

    /// <summary>The 1-based number of the cycle currently being filled.</summary>
    public int CurrentCycleNumber => CompletedCycles + 1;

    /// <summary>
    /// Adds stamps, wrapping into new cycles when the card fills up, and returns every reward
    /// stage crossed. Rewards must be passed in (program.Rewards loaded).
    /// </summary>
    public IReadOnlyList<UnlockedStage> AddStamps(int quantity, LoyaltyProgram program, DateTime nowUtc)
    {
        if (quantity <= 0)
            throw new AppException(Errors.InvalidStampQuantity);
        if (program.Id != ProgramId)
            throw new InvalidOperationException("Program does not match card.");

        var ladder = program.Rewards.OrderBy(r => r.StampThreshold).ToList();
        var unlocked = new List<UnlockedStage>();
        var current = CurrentStamps;
        var cycles = CompletedCycles;
        var remaining = quantity;

        while (remaining > 0)
        {
            var add = Math.Min(program.StampsRequired - current, remaining);
            var next = current + add;

            foreach (var reward in ladder)
            {
                if (reward.StampThreshold > current && reward.StampThreshold <= next)
                    unlocked.Add(new UnlockedStage(reward, cycles + 1));
            }

            current = next;
            remaining -= add;

            if (current >= program.StampsRequired)
            {
                cycles++;
                current = 0;
            }
        }

        CurrentStamps = current;
        CompletedCycles = cycles;
        TotalStampsEarned += quantity;
        LastStampAt = nowUtc;
        ConcurrencyStamp = Guid.NewGuid();
        return unlocked;
    }

    /// <summary>Manual negative correction, limited to the current cycle.</summary>
    public int RemoveStamps(int quantity)
    {
        if (quantity <= 0)
            throw new AppException(Errors.InvalidStampQuantity);
        var removed = Math.Min(quantity, CurrentStamps);
        CurrentStamps -= removed;
        TotalStampsEarned = Math.Max(0, TotalStampsEarned - removed);
        ConcurrencyStamp = Guid.NewGuid();
        return removed;
    }

    /// <summary>Rolls the card back to the snapshot captured before a transaction (used by revoke).</summary>
    public void RestoreSnapshot(int stampsBefore, int cyclesBefore, int quantityToSubtract, DateTime? lastStampAtBefore)
    {
        CurrentStamps = stampsBefore;
        CompletedCycles = cyclesBefore;
        TotalStampsEarned = Math.Max(0, TotalStampsEarned - quantityToSubtract);
        LastStampAt = lastStampAtBefore;
        ConcurrencyStamp = Guid.NewGuid();
    }
}

/// <summary>Immutable ledger row. Card balances can always be rebuilt from this table.</summary>
public class StampTransaction : Entity
{
    public int CardId { get; set; }
    public int BusinessId { get; set; }
    public int ProgramId { get; set; }
    public int CustomerId { get; set; }
    public int PerformedByUserId { get; set; }
    public StampTransactionType Type { get; set; }
    /// <summary>Signed: positive adds stamps, negative removes (Adjust only).</summary>
    public int Quantity { get; set; }
    public int StampsBefore { get; set; }
    public int StampsAfter { get; set; }
    public int CyclesBefore { get; set; }
    public int CyclesAfter { get; set; }
    public DateTime? LastStampAtBefore { get; set; }
    /// <summary>Nonce of the customer QR used. Unique per business → a QR can stamp only once.</summary>
    public string? QrNonce { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }

    public bool IsRevoked { get; set; }
    public DateTime? RevokedAt { get; set; }
    public int? RevokedByUserId { get; set; }
    public string? RevokeReason { get; set; }

    public LoyaltyCard Card { get; set; } = null!;
    public User Customer { get; set; } = null!;
    public User PerformedBy { get; set; } = null!;
    public ICollection<CustomerReward> UnlockedRewards { get; set; } = new List<CustomerReward>();
}

/// <summary>A reward a customer has unlocked and can redeem at the business.</summary>
public class CustomerReward : Entity
{
    public int CardId { get; set; }
    public int ProgramRewardId { get; set; }
    public int BusinessId { get; set; }
    public int CustomerId { get; set; }
    public int SourceTransactionId { get; set; }
    /// <summary>Snapshot so history survives later edits to the program text.</summary>
    public string Title { get; set; } = string.Empty;
    public int StampThreshold { get; set; }
    public int CycleNumber { get; set; }
    public RewardStatus Status { get; private set; } = RewardStatus.Available;
    public DateTime UnlockedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? RedeemedAt { get; private set; }
    public int? RedeemedByUserId { get; private set; }
    public DateTime? ClosedAt { get; private set; }
    public Guid ConcurrencyStamp { get; private set; } = Guid.NewGuid();

    public LoyaltyCard Card { get; set; } = null!;
    public ProgramReward ProgramReward { get; set; } = null!;
    public Business Business { get; set; } = null!;
    public StampTransaction SourceTransaction { get; set; } = null!;

    public bool IsExpired(DateTime nowUtc) => ExpiresAt is not null && ExpiresAt <= nowUtc;

    public void Redeem(int cashierUserId, DateTime nowUtc)
    {
        if (Status != RewardStatus.Available)
            throw new AppException(Errors.RewardNotAvailable);
        if (IsExpired(nowUtc))
            throw new AppException(Errors.RewardExpired);
        Status = RewardStatus.Redeemed;
        RedeemedAt = nowUtc;
        RedeemedByUserId = cashierUserId;
        ClosedAt = nowUtc;
        ConcurrencyStamp = Guid.NewGuid();
    }

    public void Cancel(DateTime nowUtc)
    {
        if (Status != RewardStatus.Available)
            throw new AppException(Errors.RewardNotAvailable);
        Status = RewardStatus.Cancelled;
        ClosedAt = nowUtc;
        ConcurrencyStamp = Guid.NewGuid();
    }

    public bool TryExpire(DateTime nowUtc)
    {
        if (Status != RewardStatus.Available || !IsExpired(nowUtc))
            return false;
        Status = RewardStatus.Expired;
        ClosedAt = nowUtc;
        ConcurrencyStamp = Guid.NewGuid();
        return true;
    }
}
