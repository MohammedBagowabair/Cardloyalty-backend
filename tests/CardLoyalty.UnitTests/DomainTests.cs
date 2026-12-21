using CardLoyalty.Domain.Common;
using CardLoyalty.Domain.Entities;
using CardLoyalty.Domain.Enums;
using CardLoyalty.Domain.Exceptions;

namespace CardLoyalty.UnitTests;

public class LoyaltyCardTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);

    private static LoyaltyProgram Program(int required = 10, params (int threshold, string title)[] rewards)
    {
        var p = new LoyaltyProgram { Id = 1, StampsRequired = required };
        var id = 1;
        var ladder = rewards.Length > 0 ? rewards : new (int, string)[] { (5, "Cookie"), (10, "Coffee") };
        foreach (var (t, title) in ladder)
            p.Rewards.Add(new ProgramReward { Id = id++, StampThreshold = t, Title = title });
        return p;
    }

    [Fact]
    public void Adding_stamps_below_first_threshold_unlocks_nothing()
    {
        var card = new LoyaltyCard { ProgramId = 1 };
        var unlocked = card.AddStamps(4, Program(), Now);

        Assert.Empty(unlocked);
        Assert.Equal(4, card.CurrentStamps);
        Assert.Equal(0, card.CompletedCycles);
        Assert.Equal(Now, card.LastStampAt);
    }

    [Fact]
    public void Crossing_a_threshold_unlocks_that_stage_once()
    {
        var card = new LoyaltyCard { ProgramId = 1 };
        var program = Program();
        card.AddStamps(4, program, Now);
        var unlocked = card.AddStamps(1, program, Now);

        var stage = Assert.Single(unlocked);
        Assert.Equal(5, stage.Reward.StampThreshold);
        Assert.Equal(1, stage.CycleNumber);
        Assert.Empty(card.AddStamps(1, program, Now)); // 6 → nothing new
    }

    [Fact]
    public void Filling_the_card_completes_a_cycle_and_resets()
    {
        var card = new LoyaltyCard { ProgramId = 1 };
        var program = Program();
        card.AddStamps(9, program, Now);
        var unlocked = card.AddStamps(1, program, Now);

        Assert.Equal(10, Assert.Single(unlocked).Reward.StampThreshold);
        Assert.Equal(0, card.CurrentStamps);
        Assert.Equal(1, card.CompletedCycles);
        Assert.Equal(10, card.TotalStampsEarned);
    }

    [Fact]
    public void Large_quantity_wraps_across_cycles_and_unlocks_every_stage()
    {
        var card = new LoyaltyCard { ProgramId = 1 };
        var program = Program();
        card.AddStamps(8, program, Now);

        var unlocked = card.AddStamps(9, program, Now); // 8 → 10 (cycle 1 done) → 7 in cycle 2

        Assert.Equal(new[] { (10, 1), (5, 2) }, unlocked.Select(u => (u.Reward.StampThreshold, u.CycleNumber)).ToArray());
        Assert.Equal(7, card.CurrentStamps);
        Assert.Equal(1, card.CompletedCycles);
    }

    [Fact]
    public void Every_mutation_changes_the_concurrency_stamp()
    {
        var card = new LoyaltyCard { ProgramId = 1 };
        var before = card.ConcurrencyStamp;
        card.AddStamps(1, Program(), Now);
        Assert.NotEqual(before, card.ConcurrencyStamp);
    }

    [Fact]
    public void RemoveStamps_never_goes_below_zero()
    {
        var card = new LoyaltyCard { ProgramId = 1 };
        card.AddStamps(3, Program(), Now);

        var removed = card.RemoveStamps(5);

        Assert.Equal(3, removed);
        Assert.Equal(0, card.CurrentStamps);
    }

    [Fact]
    public void RestoreSnapshot_rolls_back_a_wrapped_cycle()
    {
        var card = new LoyaltyCard { ProgramId = 1 };
        var program = Program();
        card.AddStamps(8, program, Now);
        card.AddStamps(3, program, Now.AddHours(1)); // wraps to cycle 2, 1 stamp

        card.RestoreSnapshot(stampsBefore: 8, cyclesBefore: 0, quantityToSubtract: 3, lastStampAtBefore: Now);

        Assert.Equal(8, card.CurrentStamps);
        Assert.Equal(0, card.CompletedCycles);
        Assert.Equal(8, card.TotalStampsEarned);
        Assert.Equal(Now, card.LastStampAt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Non_positive_quantity_is_rejected(int qty)
    {
        var card = new LoyaltyCard { ProgramId = 1 };
        var ex = Assert.Throws<AppException>(() => card.AddStamps(qty, Program(), Now));
        Assert.Equal(Errors.InvalidStampQuantity.Code, ex.Code);
    }
}

public class ProgramStructureTests
{
    [Fact]
    public void Valid_ladder_has_no_problems() =>
        Assert.Empty(LoyaltyProgram.ValidateStructure(10, [3, 6, 10]));

    [Fact]
    public void Final_reward_must_match_stamps_required() =>
        Assert.NotEmpty(LoyaltyProgram.ValidateStructure(10, [5, 9]));

    [Fact]
    public void Duplicate_thresholds_are_rejected() =>
        Assert.NotEmpty(LoyaltyProgram.ValidateStructure(10, [5, 5, 10]));

    [Fact]
    public void Threshold_above_card_size_is_rejected() =>
        Assert.NotEmpty(LoyaltyProgram.ValidateStructure(10, [10, 12]));

    [Fact]
    public void Card_size_must_be_in_range() =>
        Assert.NotEmpty(LoyaltyProgram.ValidateStructure(1, [1]));
}

public class RewardTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Redeem_marks_reward_redeemed()
    {
        var reward = new CustomerReward { ExpiresAt = Now.AddDays(1) };
        reward.Redeem(42, Now);
        Assert.Equal(RewardStatus.Redeemed, reward.Status);
        Assert.Equal(42, reward.RedeemedByUserId);
    }

    [Fact]
    public void Redeem_twice_fails()
    {
        var reward = new CustomerReward();
        reward.Redeem(1, Now);
        Assert.Throws<AppException>(() => reward.Redeem(1, Now));
    }

    [Fact]
    public void Expired_reward_cannot_be_redeemed_and_can_be_expired()
    {
        var reward = new CustomerReward { ExpiresAt = Now.AddMinutes(-1) };
        var ex = Assert.Throws<AppException>(() => reward.Redeem(1, Now));
        Assert.Equal(Errors.RewardExpired.Code, ex.Code);
        Assert.True(reward.TryExpire(Now));
        Assert.Equal(RewardStatus.Expired, reward.Status);
    }
}

public class BusinessStatusTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Lifecycle_pending_approved_suspended_reactivated()
    {
        var b = new Business();
        Assert.Equal(BusinessStatus.PendingApproval, b.Status);
        b.Approve(1, Now);
        Assert.Equal(BusinessStatus.Active, b.Status);
        b.Suspend(1, "unpaid", Now);
        Assert.Equal(BusinessStatus.Suspended, b.Status);
        b.Reactivate(1, Now);
        Assert.Equal(BusinessStatus.Active, b.Status);
    }

    [Fact]
    public void Cannot_reject_an_active_business()
    {
        var b = new Business();
        b.Approve(1, Now);
        Assert.Throws<AppException>(() => b.Reject(1, "x", Now));
    }
}

public class PhoneNumberTests
{
    [Theory]
    [InlineData("771234567", "+967771234567")]
    [InlineData("0771234567", "+967771234567")]
    [InlineData("+967 77 123 4567", "+967771234567")]
    [InlineData("00967771234567", "+967771234567")]
    [InlineData("٧٧١٢٣٤٥٦٧", "+967771234567")]
    [InlineData("+966501234567", "+966501234567")]
    public void Normalizes_common_formats(string input, string expected)
    {
        Assert.True(PhoneNumber.TryNormalize(input, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("+967123")]
    [InlineData("+967612345678")]
    public void Rejects_invalid_numbers(string input) =>
        Assert.False(PhoneNumber.TryNormalize(input, out _));
}
