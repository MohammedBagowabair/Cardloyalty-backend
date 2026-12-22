using CardLoyalty.Domain.Common;
using CardLoyalty.Domain.Enums;
using CardLoyalty.Domain.Exceptions;

namespace CardLoyalty.Domain.Entities;

/// <summary>
/// A stamp card defined by a business, e.g. "Buy 10 coffees": 5 stamps → free cookie,
/// 10 stamps → free coffee. Mirrors the mobile app's rules (packages/domain LoyaltyRules):
/// the card stops at <see cref="StampsRequired"/> until the final reward is redeemed,
/// then starts a new cycle from zero.
/// </summary>
public class LoyaltyProgram : AuditableEntity
{
    public const int MinStamps = 3;
    public const int MaxStamps = 30;
    public const int MaxStampsPerVisitLimit = 5;

    public int BusinessId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    /// <summary>Stamps needed to complete one card (the final reward).</summary>
    public int StampsRequired { get; set; }
    /// <summary>Most stamps a cashier may give in one action (e.g. 3 coffees at once).</summary>
    public int MaxStampsPerVisit { get; set; } = 1;
    /// <summary>Minimum minutes between two stamp visits on the same card (anti-abuse). 0 = none.</summary>
    public int CooldownMinutes { get; set; } = 30;
    /// <summary>Optional extra limit: stamps per customer per local day. 0 = no limit.</summary>
    public int MaxStampsPerDay { get; set; }
    public ProgramStatus Status { get; set; } = ProgramStatus.Draft;

    public Business Business { get; set; } = null!;
    public ICollection<ProgramReward> Rewards { get; set; } = new List<ProgramReward>();

    public bool IsActive => Status == ProgramStatus.Active;

    /// <summary>Problem codes (same names as the app's ProgramIssue); empty when valid.</summary>
    public static List<string> ValidateStructure(int stampsRequired, IReadOnlyCollection<int> thresholds, int maxStampsPerVisit)
    {
        var problems = new List<string>();
        if (stampsRequired < MinStamps) problems.Add("tooFewStamps");
        if (stampsRequired > MaxStamps) problems.Add("tooManyStamps");
        if (maxStampsPerVisit < 1 || maxStampsPerVisit > MaxStampsPerVisitLimit) problems.Add("invalidStampsPerVisit");
        if (thresholds.Count == 0)
        {
            problems.Add("noStages");
            return problems;
        }
        if (thresholds.Distinct().Count() != thresholds.Count) problems.Add("duplicateStage");
        if (thresholds.Any(t => t < 1 || t > stampsRequired)) problems.Add("stageOutOfRange");
        if (thresholds.Max() != stampsRequired) problems.Add("finalStageMismatch");
        return problems;
    }
}

public class ProgramReward : Entity
{
    public int ProgramId { get; set; }
    /// <summary>Stamp count that unlocks this reward.</summary>
    public int StampThreshold { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }

    public LoyaltyProgram Program { get; set; } = null!;
}

/// <summary>One customer's card in one program.</summary>
public class LoyaltyCard : Entity
{
    public int ProgramId { get; set; }
    public int BusinessId { get; set; }
    public int CustomerId { get; set; }
    /// <summary>Stamps in the current cycle (0 .. StampsRequired).</summary>
    public int CurrentStamps { get; private set; }
    /// <summary>Stage stamp counts already redeemed in the current cycle, e.g. "5" or "3,6".</summary>
    public string RedeemedStagesCsv { get; private set; } = string.Empty;
    /// <summary>How many times the card was completed and restarted.</summary>
    public int CompletedCycles { get; private set; }
    public int TotalStampsEarned { get; private set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastStampAt { get; private set; }
    /// <summary>Optimistic concurrency token — changes on every mutation.</summary>
    public Guid ConcurrencyStamp { get; private set; } = Guid.NewGuid();

    public LoyaltyProgram Program { get; set; } = null!;
    public Business Business { get; set; } = null!;
    public User Customer { get; set; } = null!;

    public IReadOnlyList<int> RedeemedStages =>
        string.IsNullOrEmpty(RedeemedStagesCsv)
            ? Array.Empty<int>()
            : RedeemedStagesCsv.Split(',').Select(int.Parse).OrderBy(x => x).ToArray();

    public bool IsFull(LoyaltyProgram program) => CurrentStamps >= program.StampsRequired;

    /// <summary>Time left before the next stamp is allowed (zero when allowed now).</summary>
    public TimeSpan CooldownRemaining(LoyaltyProgram program, DateTime nowUtc)
    {
        if (LastStampAt is null || program.CooldownMinutes <= 0)
            return TimeSpan.Zero;
        var left = LastStampAt.Value.AddMinutes(program.CooldownMinutes) - nowUtc;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>
    /// Adds up to <paramref name="count"/> stamps (capped at the card size) and returns how many
    /// were added plus the reward stages that became reachable.
    /// </summary>
    public (int Added, IReadOnlyList<ProgramReward> Reached) AddStamps(int count, LoyaltyProgram program, DateTime nowUtc)
    {
        if (program.Id != ProgramId)
            throw new InvalidOperationException("Program does not match card.");
        if (!program.IsActive)
            throw new AppException(Errors.ProgramInactive);
        if (count < 1 || count > program.MaxStampsPerVisit)
            throw new AppException(Errors.InvalidStampQuantity, new { max = program.MaxStampsPerVisit });
        if (IsFull(program))
            throw new AppException(Errors.CardFull);
        var wait = CooldownRemaining(program, nowUtc);
        if (wait > TimeSpan.Zero)
            throw new AppException(Errors.StampCooldown, new { nextAllowedAt = nowUtc + wait, secondsLeft = (int)Math.Ceiling(wait.TotalSeconds) });

        var before = CurrentStamps;
        CurrentStamps = Math.Min(CurrentStamps + count, program.StampsRequired);
        var added = CurrentStamps - before;
        TotalStampsEarned += added;
        LastStampAt = nowUtc;
        ConcurrencyStamp = Guid.NewGuid();

        var reached = program.Rewards
            .Where(r => r.StampThreshold > before && r.StampThreshold <= CurrentStamps)
            .OrderBy(r => r.StampThreshold)
            .ToList();
        return (added, reached);
    }

    /// <summary>
    /// Redeems one reached stage. Redeeming the final stage restarts the card (stamps and
    /// redeemed stages reset, one more completed cycle). Returns the redeemed stage.
    /// </summary>
    public ProgramReward Redeem(int stageStampCount, LoyaltyProgram program)
    {
        if (program.Id != ProgramId)
            throw new InvalidOperationException("Program does not match card.");
        var stage = program.Rewards.FirstOrDefault(r => r.StampThreshold == stageStampCount);
        if (stage is null || stageStampCount > CurrentStamps || RedeemedStages.Contains(stageStampCount))
            throw new AppException(Errors.RewardNotAvailable);

        if (stageStampCount >= program.StampsRequired)
        {
            CurrentStamps = 0;
            RedeemedStagesCsv = string.Empty;
            CompletedCycles++;
        }
        else
        {
            RedeemedStagesCsv = string.Join(',', RedeemedStages.Append(stageStampCount).OrderBy(x => x));
        }
        ConcurrencyStamp = Guid.NewGuid();
        return stage;
    }

    /// <summary>
    /// Takes back <paramref name="count"/> stamps of a stamp action in the current cycle. Not allowed
    /// below zero or below a stage the customer already redeemed.
    /// </summary>
    public void UndoStamps(int count)
    {
        var after = CurrentStamps - count;
        var highestRedeemed = RedeemedStages.Count == 0 ? 0 : RedeemedStages.Max();
        if (count < 0 || after < 0 || after < highestRedeemed)
            throw new AppException(Errors.RevokeNotAllowed, new { reason = "reward-already-used" });
        CurrentStamps = after;
        TotalStampsEarned = Math.Max(0, TotalStampsEarned - count);
        ConcurrencyStamp = Guid.NewGuid();
    }

    /// <summary>Owner/manager correction: removes stamps in the current cycle, never below redeemed stages.</summary>
    /// <summary>After an undo the cooldown counts from the last stamp that still stands (null = none).</summary>
    public void RestoreLastStampAt(DateTime? lastStampAt) => LastStampAt = lastStampAt;

    public int RemoveStamps(int count)
    {
        if (count <= 0)
            throw new AppException(Errors.InvalidStampQuantity);
        var highestRedeemed = RedeemedStages.Count == 0 ? 0 : RedeemedStages.Max();
        var removable = Math.Max(0, CurrentStamps - highestRedeemed);
        var removed = Math.Min(count, removable);
        CurrentStamps -= removed;
        TotalStampsEarned = Math.Max(0, TotalStampsEarned - removed);
        ConcurrencyStamp = Guid.NewGuid();
        return removed;
    }

    /// <summary>Owner/manager correction: adds stamps without cooldown or per-visit limits.</summary>
    public int GrantStamps(int count, LoyaltyProgram program, DateTime nowUtc)
    {
        if (count <= 0)
            throw new AppException(Errors.InvalidStampQuantity);
        var before = CurrentStamps;
        CurrentStamps = Math.Min(CurrentStamps + count, program.StampsRequired);
        var added = CurrentStamps - before;
        TotalStampsEarned += added;
        LastStampAt = nowUtc;
        ConcurrencyStamp = Guid.NewGuid();
        return added;
    }
}

/// <summary>Immutable ledger row: stamps, redemptions, reversals and manual adjustments.</summary>
public class StampTransaction : Entity
{
    public int CardId { get; set; }
    public int BusinessId { get; set; }
    public int ProgramId { get; set; }
    public int CustomerId { get; set; }
    public int PerformedByUserId { get; set; }
    public int? BranchId { get; set; }
    public StampTransactionType Type { get; set; }
    /// <summary>Stamps added (Stamp, Adjust) or taken back (Reversal); signed for Adjust.</summary>
    public int Count { get; set; }
    /// <summary>Redeemed stage (Redemption only).</summary>
    public int? StageStampCount { get; set; }
    public string? RewardTitle { get; set; }
    public int StampsAfter { get; set; }
    /// <summary>Card cycle number after this transaction; an undo is refused once the card cycled.</summary>
    public int CyclesAfter { get; set; }
    public int? ReversedTransactionId { get; set; }
    public bool IsReversed { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }

    public LoyaltyCard Card { get; set; } = null!;
    public User Customer { get; set; } = null!;
    public User PerformedBy { get; set; } = null!;
}

/// <summary>
/// Created when a cashier scans a customer's QR. Stamps and redemptions on that customer's
/// cards are allowed only during an open visit, so the customer must be at the counter.
/// The QR nonce is unique per business, so a code can open only one visit.
/// </summary>
public class VisitSession : Entity
{
    public int BusinessId { get; set; }
    public int StaffUserId { get; set; }
    public int CustomerId { get; set; }
    public string QrNonce { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}
