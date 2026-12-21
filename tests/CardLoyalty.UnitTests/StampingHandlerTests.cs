using CardLoyalty.Application.Features.Stamping;
using CardLoyalty.Domain.Enums;
using CardLoyalty.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace CardLoyalty.UnitTests;

public class StampingHandlerTests : IDisposable
{
    private readonly TestHarness _h = new();

    public void Dispose() => _h.Dispose();

    private AddStampsHandler AddHandler() =>
        new(_h.Db, _h.Access, _h.Qr, _h.Notifications, _h.Time, _h.LoyaltyOptions);

    private Task<StampResultDto> Stamp(int qty = 1, string? qr = null, int? programId = null) =>
        AddHandler().Handle(new AddStampsCommand(_h.Business.Id, qr ?? _h.CustomerQr(), programId ?? _h.Program.Id, qty, null),
            CancellationToken.None);

    [Fact]
    public async Task First_stamp_creates_card_and_transaction()
    {
        _h.ActAs(_h.Cashier);

        var result = await Stamp();

        Assert.Equal(1, result.CurrentStamps);
        Assert.False(result.WasReplay);
        var card = await _h.Db.LoyaltyCards.SingleAsync();
        Assert.Equal(_h.Customer.Id, card.CustomerId);
        var tx = await _h.Db.StampTransactions.SingleAsync();
        Assert.Equal(StampTransactionType.Earn, tx.Type);
        Assert.Equal(_h.Cashier.Id, tx.PerformedByUserId);
        Assert.NotNull(tx.QrNonce);
        Assert.True(await _h.Db.Notifications.AnyAsync(n => n.UserId == _h.Customer.Id));
    }

    [Fact]
    public async Task Reaching_threshold_unlocks_reward()
    {
        _h.ActAs(_h.Cashier);
        await Stamp(3);
        _h.Time.Advance(TimeSpan.FromMinutes(10));

        var result = await Stamp(2);

        var unlocked = Assert.Single(result.UnlockedRewards);
        Assert.Equal("Free cookie", unlocked.Title);
        var reward = await _h.Db.CustomerRewards.SingleAsync();
        Assert.Equal(RewardStatus.Available, reward.Status);
        Assert.NotNull(reward.ExpiresAt);
    }

    [Fact]
    public async Task Cashier_cannot_stamp_own_card()
    {
        _h.ActAs(_h.Cashier);
        var ownQr = _h.Qr.Issue(_h.Cashier.Id).Token;

        var ex = await Assert.ThrowsAsync<AppException>(() => Stamp(qr: ownQr));
        Assert.Equal(Errors.SelfStampNotAllowed.Code, ex.Code);
    }

    [Fact]
    public async Task Customer_cannot_be_stamped_again_within_cooldown()
    {
        _h.ActAs(_h.Cashier);
        await Stamp();
        _h.Time.Advance(TimeSpan.FromMinutes(2));

        var ex = await Assert.ThrowsAsync<AppException>(() => Stamp());
        Assert.Equal(Errors.StampCooldown.Code, ex.Code);
    }

    [Fact]
    public async Task Daily_limit_is_enforced()
    {
        _h.ActAs(_h.Cashier);
        await Stamp(3);
        _h.Time.Advance(TimeSpan.FromMinutes(10));

        var ex = await Assert.ThrowsAsync<AppException>(() => Stamp(3)); // 3 + 3 > 5
        Assert.Equal(Errors.DailyStampLimit.Code, ex.Code);
    }

    [Fact]
    public async Task Quantity_above_program_max_is_rejected()
    {
        _h.ActAs(_h.Cashier);
        var ex = await Assert.ThrowsAsync<AppException>(() => Stamp(4));
        Assert.Equal(Errors.InvalidStampQuantity.Code, ex.Code);
    }

    [Fact]
    public async Task Retrying_the_same_qr_is_idempotent()
    {
        _h.ActAs(_h.Cashier);
        var qr = _h.CustomerQr();

        var first = await Stamp(qr: qr);
        var second = await Stamp(qr: qr);

        Assert.True(second.WasReplay);
        Assert.Equal(first.TransactionId, second.TransactionId);
        Assert.Equal(1, await _h.Db.StampTransactions.CountAsync());
    }

    [Fact]
    public async Task Reusing_a_qr_for_a_different_stamp_is_rejected()
    {
        _h.ActAs(_h.Cashier);
        var qr = _h.CustomerQr();
        await Stamp(qr: qr);

        // Same (still valid) QR, different quantity → not a retry, so it must be refused.
        var ex = await Assert.ThrowsAsync<AppException>(() => Stamp(qty: 2, qr: qr));
        Assert.Equal(Errors.QrAlreadyUsed.Code, ex.Code);
    }

    [Fact]
    public async Task Non_member_cannot_stamp()
    {
        _h.ActAs(_h.Customer);
        var other = _h.Qr.Issue(_h.Owner.Id).Token;

        var ex = await Assert.ThrowsAsync<AppException>(() => Stamp(qr: other));
        Assert.Equal(Errors.NotBusinessMember.Code, ex.Code);
    }

    [Fact]
    public async Task Expired_subscription_blocks_stamping()
    {
        _h.ActAs(_h.Cashier);
        _h.Time.Advance(TimeSpan.FromDays(31));

        var ex = await Assert.ThrowsAsync<AppException>(() => Stamp());
        Assert.Equal(Errors.SubscriptionExpired.Code, ex.Code);
    }

    [Fact]
    public async Task Revoke_restores_card_and_cancels_unlocked_reward()
    {
        _h.ActAs(_h.Cashier);
        await Stamp(3);
        _h.Time.Advance(TimeSpan.FromMinutes(10));
        var second = await Stamp(2); // unlocks cookie
        _h.Time.Advance(TimeSpan.FromMinutes(1));

        var revoke = new RevokeStampHandler(_h.Db, _h.Access, _h.Notifications, _h.Time, _h.LoyaltyOptions);
        var result = await revoke.Handle(new RevokeStampCommand(_h.Business.Id, second.TransactionId, "wrong customer"),
            CancellationToken.None);

        Assert.Equal(3, result.CurrentStamps);
        Assert.Equal(1, result.CancelledRewards);
        Assert.Equal(RewardStatus.Cancelled, (await _h.Db.CustomerRewards.SingleAsync()).Status);
    }

    [Fact]
    public async Task Cashier_cannot_revoke_after_window()
    {
        _h.ActAs(_h.Cashier);
        var stamp = await Stamp();
        _h.Time.Advance(TimeSpan.FromMinutes(45));

        var revoke = new RevokeStampHandler(_h.Db, _h.Access, _h.Notifications, _h.Time, _h.LoyaltyOptions);
        var ex = await Assert.ThrowsAsync<AppException>(() =>
            revoke.Handle(new RevokeStampCommand(_h.Business.Id, stamp.TransactionId, "late"), CancellationToken.None));
        Assert.Equal(Errors.RevokeNotAllowed.Code, ex.Code);
    }

    [Fact]
    public async Task Redeem_requires_the_owners_qr_and_works_once()
    {
        _h.ActAs(_h.Cashier);
        await Stamp(3);
        _h.Time.Advance(TimeSpan.FromMinutes(10));
        var result = await Stamp(2);
        var rewardId = Assert.Single(result.UnlockedRewards).RewardId;

        var redeem = new RedeemRewardHandler(_h.Db, _h.Access, _h.Qr, _h.Notifications, _h.Time);

        var wrongQr = _h.Qr.Issue(_h.Owner.Id).Token;
        var wrong = await Assert.ThrowsAsync<AppException>(() =>
            redeem.Handle(new RedeemRewardCommand(_h.Business.Id, rewardId, wrongQr), CancellationToken.None));
        Assert.Equal(Errors.RewardWrongCustomer.Code, wrong.Code);

        var ok = await redeem.Handle(new RedeemRewardCommand(_h.Business.Id, rewardId, _h.CustomerQr()), CancellationToken.None);
        Assert.Equal("Free cookie", ok.Title);

        var again = await Assert.ThrowsAsync<AppException>(() =>
            redeem.Handle(new RedeemRewardCommand(_h.Business.Id, rewardId, _h.CustomerQr()), CancellationToken.None));
        Assert.Equal(Errors.RewardNotAvailable.Code, again.Code);
    }

    [Fact]
    public async Task Scan_shows_programs_and_stamp_availability()
    {
        _h.ActAs(_h.Cashier);
        await Stamp();

        var scan = new ScanCustomerHandler(_h.Db, _h.Access, _h.Qr, _h.Time, _h.LoyaltyOptions);
        var result = await scan.Handle(new ScanCustomerCommand(_h.Business.Id, _h.CustomerQr()), CancellationToken.None);

        var program = Assert.Single(result.Programs);
        Assert.Equal(1, program.CurrentStamps);
        Assert.False(program.CanStampNow);               // cooldown 5 min
        Assert.Equal(Errors.StampCooldown.Code, program.BlockedReasonCode);
        Assert.Equal("Customer", result.Customer.FullName);
    }
}
