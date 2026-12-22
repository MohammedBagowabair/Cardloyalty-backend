using CardLoyalty.Domain.Common;
using CardLoyalty.Domain.Entities;
using CardLoyalty.Domain.Enums;
using CardLoyalty.Domain.Exceptions;

namespace CardLoyalty.UnitTests;

/// <summary>Mirrors the mobile app's LoyaltyRules tests so both sides agree.</summary>
public class LoyaltyCardTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);

    private static LoyaltyProgram Program(int required = 10, int perVisit = 3, int cooldown = 30,
        ProgramStatus status = ProgramStatus.Active)
    {
        var p = new LoyaltyProgram
        {
            Id = 1, StampsRequired = required, MaxStampsPerVisit = perVisit, CooldownMinutes = cooldown, Status = status
        };
        p.Rewards.Add(new ProgramReward { Id = 1, StampThreshold = 5, Title = "Cookie" });
        p.Rewards.Add(new ProgramReward { Id = 2, StampThreshold = required, Title = "Coffee" });
        return p;
    }

    private static LoyaltyCard CardWith(int stamps, LoyaltyProgram program)
    {
        var card = new LoyaltyCard { ProgramId = 1 };
        var t = Now.AddDays(-10);
        while (card.CurrentStamps < stamps)
        {
            var step = Math.Min(program.MaxStampsPerVisit, stamps - card.CurrentStamps);
            card.AddStamps(step, program, t);
            t = t.AddHours(2);
        }
        return card;
    }

    [Fact]
    public void Adding_stamps_below_a_stage_reaches_nothing()
    {
        var card = new LoyaltyCard { ProgramId = 1 };
        var (added, reached) = card.AddStamps(3, Program(), Now);

        Assert.Equal(3, added);
        Assert.Empty(reached);
        Assert.Equal(3, card.CurrentStamps);
        Assert.Equal(Now, card.LastStampAt);
    }

    [Fact]
    public void Crossing_a_stage_reports_it()
    {
        var program = Program();
        var card = CardWith(4, program);
        var (_, reached) = card.AddStamps(1, program, Now);
        Assert.Equal(5, Assert.Single(reached).StampThreshold);
    }

    [Fact]
    public void Stamps_are_capped_at_the_card_size()
    {
        var program = Program();
        var card = CardWith(9, program);
        var (added, reached) = card.AddStamps(3, program, Now);

        Assert.Equal(1, added);
        Assert.Equal(10, card.CurrentStamps);
        Assert.Equal(10, Assert.Single(reached).StampThreshold);
    }

    [Fact]
    public void A_full_card_takes_no_stamps_until_the_final_reward_is_redeemed()
    {
        var program = Program();
        var card = CardWith(10, program);
        var ex = Assert.Throws<AppException>(() => card.AddStamps(1, program, Now));
        Assert.Equal(Errors.CardFull.Code, ex.Code);
    }

    [Fact]
    public void Cooldown_blocks_a_second_visit()
    {
        var program = Program(cooldown: 30);
        var card = new LoyaltyCard { ProgramId = 1 };
        card.AddStamps(1, program, Now);
        var ex = Assert.Throws<AppException>(() => card.AddStamps(1, program, Now.AddMinutes(10)));
        Assert.Equal(Errors.StampCooldown.Code, ex.Code);
        Assert.Equal(TimeSpan.FromMinutes(20), card.CooldownRemaining(program, Now.AddMinutes(10)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Count_outside_one_to_max_per_visit_is_rejected(int count)
    {
        var ex = Assert.Throws<AppException>(() => new LoyaltyCard { ProgramId = 1 }.AddStamps(count, Program(), Now));
        Assert.Equal(Errors.InvalidStampQuantity.Code, ex.Code);
    }

    [Fact]
    public void Inactive_program_takes_no_stamps()
    {
        var ex = Assert.Throws<AppException>(() =>
            new LoyaltyCard { ProgramId = 1 }.AddStamps(1, Program(status: ProgramStatus.Paused), Now));
        Assert.Equal(Errors.ProgramInactive.Code, ex.Code);
    }

    [Fact]
    public void Redeeming_a_middle_stage_marks_it_once()
    {
        var program = Program();
        var card = CardWith(6, program);

        Assert.Equal("Cookie", card.Redeem(5, program).Title);
        Assert.Equal(new[] { 5 }, card.RedeemedStages);
        Assert.Equal(6, card.CurrentStamps);
        var ex = Assert.Throws<AppException>(() => card.Redeem(5, program));
        Assert.Equal(Errors.RewardNotAvailable.Code, ex.Code);
    }

    [Fact]
    public void A_stage_not_reached_cannot_be_redeemed()
    {
        var program = Program();
        var card = CardWith(4, program);
        Assert.Throws<AppException>(() => card.Redeem(5, program));
        Assert.Throws<AppException>(() => card.Redeem(7, program)); // not a stage
    }

    [Fact]
    public void Redeeming_the_final_stage_restarts_the_card()
    {
        var program = Program();
        var card = CardWith(10, program);
        card.Redeem(5, program);

        card.Redeem(10, program);

        Assert.Equal(0, card.CurrentStamps);
        Assert.Empty(card.RedeemedStages);
        Assert.Equal(1, card.CompletedCycles);
        Assert.Equal(10, card.TotalStampsEarned);
    }

    [Fact]
    public void Undo_cannot_go_below_a_redeemed_stage()
    {
        var program = Program();
        var card = CardWith(6, program);
        card.Redeem(5, program);

        Assert.Throws<AppException>(() => card.UndoStamps(2));
        card.UndoStamps(1);
        Assert.Equal(5, card.CurrentStamps);
    }

    [Fact]
    public void Every_change_rotates_the_concurrency_stamp()
    {
        var card = new LoyaltyCard { ProgramId = 1 };
        var before = card.ConcurrencyStamp;
        card.AddStamps(1, Program(), Now);
        Assert.NotEqual(before, card.ConcurrencyStamp);
    }
}

public class ProgramStructureTests
{
    [Fact]
    public void Valid_ladder_has_no_problems() =>
        Assert.Empty(LoyaltyProgram.ValidateStructure(10, [3, 6, 10], 1));

    [Theory]
    [InlineData(10, new[] { 5, 9 }, 1, "finalStageMismatch")]
    [InlineData(10, new[] { 5, 5, 10 }, 1, "duplicateStage")]
    [InlineData(10, new[] { 10, 12 }, 1, "stageOutOfRange")]
    [InlineData(2, new[] { 2 }, 1, "tooFewStamps")]
    [InlineData(31, new[] { 31 }, 1, "tooManyStamps")]
    [InlineData(10, new[] { 10 }, 6, "invalidStampsPerVisit")]
    [InlineData(10, new int[0], 1, "noStages")]
    public void Problems_use_the_app_issue_names(int required, int[] stages, int perVisit, string issue) =>
        Assert.Contains(issue, LoyaltyProgram.ValidateStructure(required, stages, perVisit));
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
