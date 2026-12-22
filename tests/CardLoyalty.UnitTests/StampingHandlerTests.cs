using CardLoyalty.Application.Contracts;
using CardLoyalty.Application.Features.Cards;
using CardLoyalty.Application.Features.Cashier;
using CardLoyalty.Domain.Enums;
using CardLoyalty.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace CardLoyalty.UnitTests;

public class CashierFlowTests : IDisposable
{
    private readonly TestHarness _h = new();

    public void Dispose() => _h.Dispose();

    private Task<ScanResultDto> Scan(string? qr = null) =>
        new ScanCustomerHandler(_h.Db, _h.Access, _h.Qr, _h.Time, _h.LoyaltyOptions)
            .Handle(new ScanCustomerCommand(_h.Business.Id, qr ?? _h.CustomerQr()), CancellationToken.None);

    private Task<CardUpdateDto> Stamp(int cardId, int count = 1) =>
        new AddStampsHandler(_h.Db, _h.Access, _h.Notifications, _h.Time, _h.LoyaltyOptions)
            .Handle(new AddStampsCommand(cardId, count, null), CancellationToken.None);

    private Task<CardUpdateDto> Redeem(int cardId, int stage) =>
        new RedeemRewardHandler(_h.Db, _h.Access, _h.Notifications, _h.Time)
            .Handle(new RedeemRewardCommand(cardId, stage, null), CancellationToken.None);

    private Task<CardDetailsDto> Undo(int transactionId) =>
        new UndoTransactionHandler(_h.Db, _h.Access, _h.Notifications, _h.Time, _h.LoyaltyOptions)
            .Handle(new UndoTransactionCommand(transactionId), CancellationToken.None);

    /// <summary>Scans, then stamps <paramref name="total"/> stamps in visits spaced past the cooldown.</summary>
    private async Task<int> CardWithStamps(int total)
    {
        var cardId = (await Scan()).Cards.Single().Card.Id;
        while (total > 0)
        {
            var step = Math.Min(3, total);
            await Stamp(cardId, step);
            total -= step;
            _h.Time.Advance(TimeSpan.FromMinutes(6));
            await Scan();
        }
        return cardId;
    }

    [Fact]
    public async Task Scan_opens_a_visit_and_creates_the_card()
    {
        _h.ActAs(_h.Cashier);

        var result = await Scan();

        var card = Assert.Single(result.Cards);
        Assert.Equal(0, card.Card.Stamps);
        Assert.Equal("Customer", result.Customer.Name);
        Assert.Equal(1, await _h.Db.VisitSessions.CountAsync());
        Assert.Equal("cafe", card.Business.Category);
    }

    [Fact]
    public async Task Stamping_without_a_visit_is_refused()
    {
        _h.ActAs(_h.Cashier);
        var cardId = (await Scan()).Cards.Single().Card.Id;
        _h.Time.Advance(TimeSpan.FromMinutes(11)); // visit expired

        var ex = await Assert.ThrowsAsync<AppException>(() => Stamp(cardId));
        Assert.Equal(Errors.NoActiveVisit.Code, ex.Code);
    }

    [Fact]
    public async Task Stamp_adds_and_records_a_transaction()
    {
        _h.ActAs(_h.Cashier);
        var cardId = (await Scan()).Cards.Single().Card.Id;

        var update = await Stamp(cardId, 2);

        Assert.Equal(2, update.Details.Card.Stamps);
        Assert.Equal(StampTransactionType.Stamp, update.Transaction.Type);
        Assert.Equal(2, update.Transaction.Count);
        Assert.Equal(_h.Cashier.Id, update.Transaction.StaffId);
        Assert.True(await _h.Db.Notifications.AnyAsync(n => n.UserId == _h.Customer.Id));
    }

    [Fact]
    public async Task Cashier_cannot_scan_their_own_code()
    {
        _h.ActAs(_h.Cashier);
        var ex = await Assert.ThrowsAsync<AppException>(() => Scan(_h.Qr.Issue(_h.Cashier.Id).Token));
        Assert.Equal(Errors.SelfStampNotAllowed.Code, ex.Code);
    }

    [Fact]
    public async Task A_code_opens_one_visit_only()
    {
        var qr = _h.CustomerQr();
        _h.ActAs(_h.Cashier);
        await Scan(qr);
        await Scan(qr); // same cashier rescans: fine

        _h.ActAs(_h.Owner);
        var ex = await Assert.ThrowsAsync<AppException>(() => Scan(qr));
        Assert.Equal(Errors.QrAlreadyUsed.Code, ex.Code);
    }

    [Fact]
    public async Task Cooldown_blocks_a_quick_second_stamp()
    {
        _h.ActAs(_h.Cashier);
        var cardId = (await Scan()).Cards.Single().Card.Id;
        await Stamp(cardId);
        _h.Time.Advance(TimeSpan.FromMinutes(2));

        var ex = await Assert.ThrowsAsync<AppException>(() => Stamp(cardId));
        Assert.Equal(Errors.StampCooldown.Code, ex.Code);
    }

    [Fact]
    public async Task Middle_reward_is_redeemed_once()
    {
        _h.ActAs(_h.Cashier);
        var cardId = await CardWithStamps(5);

        var update = await Redeem(cardId, 5);

        Assert.Equal(StampTransactionType.Redemption, update.Transaction.Type);
        Assert.Equal("Free cookie", update.Transaction.RewardTitle);
        Assert.Equal(new[] { 5 }, update.Details.Card.RedeemedStages);
        var ex = await Assert.ThrowsAsync<AppException>(() => Redeem(cardId, 5));
        Assert.Equal(Errors.RewardNotAvailable.Code, ex.Code);
    }

    [Fact]
    public async Task Full_card_refuses_stamps_and_final_reward_restarts_it()
    {
        _h.ActAs(_h.Cashier);
        var cardId = await CardWithStamps(10);

        var full = await Assert.ThrowsAsync<AppException>(() => Stamp(cardId));
        Assert.Equal(Errors.CardFull.Code, full.Code);

        var update = await Redeem(cardId, 10);
        Assert.Equal(0, update.Details.Card.Stamps);
        Assert.Equal(1, update.Details.Card.CompletedCycles);
    }

    [Fact]
    public async Task Undo_within_five_minutes_takes_the_stamps_back()
    {
        _h.ActAs(_h.Cashier);
        var cardId = (await Scan()).Cards.Single().Card.Id;
        var stamp = await Stamp(cardId, 3);
        _h.Time.Advance(TimeSpan.FromMinutes(1));

        var details = await Undo(stamp.Transaction.Id);

        Assert.Equal(0, details.Card.Stamps);
        Assert.True((await _h.Db.StampTransactions.SingleAsync(t => t.Id == stamp.Transaction.Id)).IsReversed);
        Assert.True(await _h.Db.StampTransactions.AnyAsync(t => t.Type == StampTransactionType.Reversal));
    }

    [Fact]
    public async Task Undo_after_the_window_is_refused()
    {
        _h.ActAs(_h.Cashier);
        var cardId = (await Scan()).Cards.Single().Card.Id;
        var stamp = await Stamp(cardId);
        _h.Time.Advance(TimeSpan.FromMinutes(6));

        var ex = await Assert.ThrowsAsync<AppException>(() => Undo(stamp.Transaction.Id));
        Assert.Equal(Errors.UndoWindowExpired.Code, ex.Code);
    }

    [Fact]
    public async Task Non_member_cannot_scan()
    {
        _h.ActAs(_h.Customer);
        var ex = await Assert.ThrowsAsync<AppException>(() => Scan(_h.Qr.Issue(_h.Owner.Id).Token));
        Assert.Equal(Errors.NotBusinessMember.Code, ex.Code);
    }

    [Fact]
    public async Task Expired_subscription_blocks_scanning()
    {
        _h.ActAs(_h.Cashier);
        _h.Time.Advance(TimeSpan.FromDays(31));
        var ex = await Assert.ThrowsAsync<AppException>(() => Scan());
        Assert.Equal(Errors.SubscriptionExpired.Code, ex.Code);
    }

    [Fact]
    public async Task Joining_a_program_is_idempotent()
    {
        _h.ActAs(_h.Customer);
        var join = new JoinProgramHandler(_h.Db, _h.CurrentUser, _h.Time);

        var first = await join.Handle(new JoinProgramCommand(_h.Program.Id), CancellationToken.None);
        var second = await join.Handle(new JoinProgramCommand(_h.Program.Id), CancellationToken.None);

        Assert.Equal(first.Card.Id, second.Card.Id);
        Assert.Equal(1, await _h.Db.LoyaltyCards.CountAsync());
    }
}

public class StaffTests : IDisposable
{
    private readonly TestHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Fact]
    public async Task Existing_member_is_reported_before_the_plan_limit()
    {
        _h.ActAs(_h.Owner);
        var handler = new CardLoyalty.Application.Features.Businesses.AddStaffHandler(_h.Db, _h.Access, _h.Notifications);
        // Fill the default limit of 3 staff (the cashier is one).
        foreach (var phone in new[] { "+967771000001", "+967771000002" })
            await handler.Handle(new(_h.Business.Id, "Staff", phone, null), CancellationToken.None);

        var ex = await Assert.ThrowsAsync<AppException>(() => handler.Handle(
            new(_h.Business.Id, "Again", _h.Cashier.PhoneNumber, null), CancellationToken.None));
        Assert.Equal(Errors.StaffAlreadyMember.Code, ex.Code);

        var full = await Assert.ThrowsAsync<AppException>(() => handler.Handle(
            new(_h.Business.Id, "New", "+967771000003", null), CancellationToken.None));
        Assert.Equal(Errors.PlanLimitReached.Code, full.Code);
    }
}
