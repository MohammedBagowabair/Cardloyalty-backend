using System.Text.Json;
using CardLoyalty.Domain.Entities;
using CardLoyalty.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CardLoyalty.IntegrationTests;

/// <summary>
/// Database integrity audit: every test builds its own shop/people through the API, snapshots the whole
/// database, acts, and checks exactly which rows changed. Runs on a throwaway LocalDB database.
/// </summary>
[Collection(IntegrityCollection.Name)]
public class IntegrityTests
{
    private readonly IntegrityFactory _f;
    private readonly World _w;
    private HttpClient Http => _w.Http;

    public IntegrityTests(IntegrityFactory factory)
    {
        _f = factory;
        _w = new World(factory);
    }

    private static void Ok((int Status, Envelope Body) r, string what)
    {
        Assert.True(r.Body.Code == 0, $"{what}: expected success, got {r.Status} code {r.Body.Code} {r.Body.Message}");
    }

    private static void Refused((int Status, Envelope Body) r, string what, params int[] codes)
    {
        Assert.True(r.Status != 500, $"{what}: server error 500 ({r.Body.Message})");
        Assert.True(r.Body.Code != 0, $"{what}: expected a refusal but it succeeded");
        if (codes.Length > 0)
            Assert.True(codes.Contains(r.Body.Code), $"{what}: expected code {string.Join("/", codes)}, got {r.Body.Code} {r.Body.Message}");
    }

    private async Task NoViolations()
    {
        var problems = await _f.IntegrityViolations();
        Assert.True(problems.Count == 0, "Integrity violations:\n" + string.Join("\n", problems));
    }

    // ═════════════════════════ Schema and existing data ═════════════════════════

    [Fact]
    public async Task Schema_foreign_keys_are_all_trusted_and_none_cascade()
    {
        _f.CreateClient(); // starts the app: migrations + seed
        var problems = (await _f.IntegrityViolations()).Where(p => p.Contains("foreign keys")).ToList();
        Assert.Empty(problems);
        var fkCount = await _f.Db(db => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sys.foreign_keys").SingleAsync());
        Assert.Equal(35, fkCount); // 31 + 4 for support requests
    }

    [Fact]
    public async Task Seeded_demo_data_passes_every_integrity_check()
    {
        _f.CreateClient();
        await NoViolations();
    }

    // ═════════════════════════ Update: no overwrites, no collateral ═════════════════════════

    [Fact]
    public async Task Business_update_keeps_fields_not_sent_and_touches_only_that_row()
    {
        var shop = await _w.OpenShop();
        var other = await _w.OpenShop();
        var before = await _f.Snapshot();

        Ok(await Http.Call(HttpMethod.Put, $"/api/businesses/{shop.BusinessId}",
            new { name = "Renamed shop", category = "cafe", cityId = await _w.CityId(), phone = "771234567" }, shop.OwnerToken), "update");

        var diff = before.Diff(await _f.Snapshot());
        diff.NothingRemoved().OnlyTables("Businesses").OnlyModified("Businesses", shop.BusinessId);
        var b = await _f.Db(db => db.Businesses.AsNoTracking().FirstAsync(x => x.Id == shop.BusinessId));
        Assert.Equal("Renamed shop", b.Name);
        Assert.Equal("Original address", b.Address);
        Assert.Equal("Original description", b.Description); // not sent → must be kept
        var o = await _f.Db(db => db.Businesses.AsNoTracking().FirstAsync(x => x.Id == other.BusinessId));
        Assert.Equal("Original description", o.Description);

        // An explicit empty value still clears it.
        Ok(await Http.Call(HttpMethod.Put, $"/api/businesses/{shop.BusinessId}",
            new { name = "Renamed shop", category = "cafe", cityId = await _w.CityId(), phone = "771234567", description = "" }, shop.OwnerToken), "clear");
        b = await _f.Db(db => db.Businesses.AsNoTracking().FirstAsync(x => x.Id == shop.BusinessId));
        Assert.True(string.IsNullOrEmpty(b.Description));
    }

    [Fact]
    public async Task Program_structure_change_before_cards_replaces_only_its_own_rewards()
    {
        var shop = await _w.OpenShop();
        var (_, draft) = await Http.Call(HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/programs",
            World.Program("Draft", 6, [3, 6]), shop.OwnerToken);
        var draftId = draft.Content.GetProperty("id").GetInt32();
        var oldRewardIds = await _f.Db(db => db.ProgramRewards.Where(r => r.ProgramId == draftId).Select(r => r.Id).ToListAsync());
        var before = await _f.Snapshot();

        // Threshold 3 is kept while 6 → 8: the old row must go before the new one arrives (unique index).
        Ok(await Http.Call(HttpMethod.Put, $"/api/programs/{draftId}", World.Program("Draft", 8, [3, 8]), shop.OwnerToken), "restructure");

        var diff = before.Diff(await _f.Snapshot());
        diff.OnlyTables("LoyaltyPrograms", "ProgramRewards").OnlyModified("LoyaltyPrograms", draftId);
        Assert.Equal(oldRewardIds.Select(i => i.ToString()).OrderBy(x => x), diff.Keys("ProgramRewards", "removed").OrderBy(x => x));
        var thresholds = await _f.Db(db => db.ProgramRewards.Where(r => r.ProgramId == draftId).OrderBy(r => r.StampThreshold).Select(r => r.StampThreshold).ToListAsync());
        Assert.Equal(new[] { 3, 8 }, thresholds);
        var live = await _f.Db(db => db.ProgramRewards.CountAsync(r => r.ProgramId == shop.ProgramId));
        Assert.Equal(2, live);
        await NoViolations();
    }

    [Fact]
    public async Task Program_text_edit_after_cards_exist_updates_rewards_in_place_and_structure_stays_locked()
    {
        var shop = await _w.OpenShop();
        var customer = await _w.Person();
        await _w.Scan(shop, customer.Token);
        var before = await _f.Snapshot();

        var edit = new
        {
            name = "Renamed card", stampsRequired = 6,
            stages = new[] { new { stampCount = 3, title = "Free cookie", description = "new" }, new { stampCount = 6, title = "Free coffee", description = "new" } },
            description = "edited", maxStampsPerVisit = 1, cooldownMinutes = 0, maxStampsPerDay = 0
        };
        Ok(await Http.Call(HttpMethod.Put, $"/api/programs/{shop.ProgramId}", edit, shop.OwnerToken), "text edit");
        var diff = before.Diff(await _f.Snapshot());
        diff.NothingRemoved().OnlyTables("LoyaltyPrograms", "ProgramRewards");
        Assert.Empty(diff.Keys("ProgramRewards", "added"));
        Assert.Equal(2, diff.Keys("ProgramRewards", "modified").Count);

        var mid = await _f.Snapshot();
        Refused(await Http.Call(HttpMethod.Put, $"/api/programs/{shop.ProgramId}", World.Program("x", 8, [3, 8]), shop.OwnerToken), "restructure", 4004);
        mid.Diff(await _f.Snapshot()).Empty();
    }

    // ═════════════════════════ Stamp / redeem / undo ledger ═════════════════════════

    [Fact]
    public async Task Stamp_and_redeem_change_only_that_card_and_append_to_the_ledger()
    {
        var shop = await _w.OpenShop(stamps: 6, stages: [3, 6]);
        var a = await _w.Person();
        var b = await _w.Person();
        var cardA = await _w.Scan(shop, a.Token);
        var cardB = await _w.Scan(shop, b.Token);
        Ok(await _w.Stamp(cardB, shop.CashierToken), "stamp B");
        var before = await _f.Snapshot();

        var txIds = new List<int>();
        for (var i = 0; i < 3; i++)
        {
            var r = await _w.Stamp(cardA, shop.CashierToken);
            Ok(r, $"stamp {i}");
            txIds.Add(r.Body.Content.GetProperty("transaction").GetProperty("id").GetInt32());
        }
        Ok(await Http.Call(HttpMethod.Post, $"/api/cards/{cardA}/redemptions", new { stageStampCount = 3 }, shop.CashierToken), "redeem");

        var diff = before.Diff(await _f.Snapshot());
        diff.NothingRemoved().OnlyTables("LoyaltyCards", "StampTransactions", "Notifications").OnlyModified("LoyaltyCards", cardA);
        Assert.Empty(diff.Keys("StampTransactions", "modified"));
        Assert.Equal(4, diff.Keys("StampTransactions", "added").Count);
        Assert.Equal(3, await _w.CardStamps(cardA));
        Assert.Equal(1, await _w.CardStamps(cardB));

        // The stamp that unlocked a reward that was then handed over cannot be undone.
        var mid = await _f.Snapshot();
        Refused(await Http.Call(HttpMethod.Post, $"/api/transactions/{txIds[2]}/undo", token: shop.CashierToken), "undo used", 5009);
        mid.Diff(await _f.Snapshot()).Empty();
        await NoViolations();
    }

    [Fact]
    public async Task Undoing_a_mistaken_stamp_lets_the_cashier_stamp_again_straight_away()
    {
        var shop = await _w.OpenShop(cooldown: 30);
        var c = await _w.Person();
        var card = await _w.Scan(shop, c.Token);
        var first = await _w.Stamp(card, shop.CashierToken);
        Ok(first, "stamp");
        var txId = first.Body.Content.GetProperty("transaction").GetProperty("id").GetInt32();
        Ok(await Http.Call(HttpMethod.Post, $"/api/transactions/{txId}/undo", token: shop.CashierToken), "undo");
        Assert.Equal(0, await _w.CardStamps(card));

        Ok(await _w.Stamp(card, shop.CashierToken), "stamp again after undo");
        Assert.Equal(1, await _w.CardStamps(card));
        // The cooldown still protects against a real second stamp.
        Refused(await _w.Stamp(card, shop.CashierToken), "second real stamp", 5005);
        await NoViolations();
    }

    // ═════════════════════════ Concurrency ═════════════════════════

    [Fact]
    public async Task Parallel_stamps_on_one_card_never_lose_or_double_count()
    {
        var shop = await _w.OpenShop(stamps: 10, stages: [10]);
        var c = await _w.Person();
        var card = await _w.Scan(shop, c.Token);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => _w.Stamp(card, shop.CashierToken)));
        Assert.DoesNotContain(results, r => r.Status == 500);
        var ok = results.Count(r => r.Body.Code == 0);
        Assert.True(ok >= 1);
        var ledger = await _f.Db(db => db.StampTransactions.Where(t => t.CardId == card && t.Type == StampTransactionType.Stamp).SumAsync(t => t.Count));
        Assert.Equal(ok, await _w.CardStamps(card));
        Assert.Equal(ok, ledger);
        await NoViolations();
    }

    [Fact]
    public async Task Parallel_redemptions_hand_a_reward_over_once()
    {
        var shop = await _w.OpenShop(stamps: 6, stages: [3, 6]);
        var c = await _w.Person();
        var card = await _w.Scan(shop, c.Token);
        for (var i = 0; i < 3; i++) Ok(await _w.Stamp(card, shop.CashierToken), "stamp");

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            Http.Call(HttpMethod.Post, $"/api/cards/{card}/redemptions", new { stageStampCount = 3 }, shop.CashierToken)));
        Assert.DoesNotContain(results, r => r.Status == 500);
        Assert.Equal(1, results.Count(r => r.Body.Code == 0));
        Assert.Equal(1, await _f.Db(db => db.StampTransactions.CountAsync(t => t.CardId == card && t.Type == StampTransactionType.Redemption)));
        await NoViolations();
    }

    [Fact]
    public async Task One_QR_scanned_by_two_staff_at_once_opens_one_visit_and_one_card()
    {
        var shop = await _w.OpenShop();
        var c = await _w.Person();
        var (_, qr) = await Http.Call(HttpMethod.Get, "/api/me/qr-token", token: c.Token);
        var token = qr.Content.GetProperty("token").GetString();
        var results = await Task.WhenAll(
            Http.Call(HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/scan", new { qrToken = token }, shop.CashierToken),
            Http.Call(HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/scan", new { qrToken = token }, shop.OwnerToken));
        Assert.DoesNotContain(results, r => r.Status == 500);
        Assert.Equal(1, results.Count(r => r.Body.Code == 0));
        Assert.Equal(1, await _f.Db(db => db.VisitSessions.CountAsync(v => v.BusinessId == shop.BusinessId && v.CustomerId == c.UserId)));
        Assert.Equal(1, await _f.Db(db => db.LoyaltyCards.CountAsync(x => x.ProgramId == shop.ProgramId && x.CustomerId == c.UserId)));
    }

    [Fact]
    public async Task Joining_a_program_in_parallel_creates_one_card()
    {
        var shop = await _w.OpenShop();
        var c = await _w.Person();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            Http.Call(HttpMethod.Post, "/api/me/cards", new { programId = shop.ProgramId }, c.Token)));
        Assert.DoesNotContain(results, r => r.Status == 500);
        Assert.Equal(1, await _f.Db(db => db.LoyaltyCards.CountAsync(x => x.ProgramId == shop.ProgramId && x.CustomerId == c.UserId)));
    }

    [Fact]
    public async Task Adding_the_same_phone_as_staff_in_parallel_creates_one_member()
    {
        var shop = await _w.OpenShop();
        var phone = World.NewPhone();
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            Http.Call(HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/staff", new { name = "Twin", phone }, shop.OwnerToken)));
        Assert.DoesNotContain(results, r => r.Status == 500);
        Assert.Equal(1, await _f.Db(db => db.Users.CountAsync(u => u.PhoneNumber.EndsWith(phone))));
        Assert.Equal(1, await _f.Db(db => db.BusinessMembers.CountAsync(m => m.BusinessId == shop.BusinessId && m.User.PhoneNumber.EndsWith(phone))));
    }

    [Fact]
    public async Task Parallel_wrong_codes_cannot_get_past_the_attempt_limit()
    {
        var phone = World.NewPhone();
        Ok(await Http.Call(HttpMethod.Post, "/api/auth/otp/request", new { phoneNumber = phone }), "request");
        var results = await Task.WhenAll(Enumerable.Range(0, 15).Select(_ =>
            Http.Call(HttpMethod.Post, "/api/auth/otp/verify", new { phoneNumber = phone, code = "000000" })));
        Assert.DoesNotContain(results, r => r.Status == 500);
        // 15 wrong guesses against a 5-attempt limit: the right code must now be refused.
        Refused(await Http.Call(HttpMethod.Post, "/api/auth/otp/verify", new { phoneNumber = phone, code = "123456" }), "right code after lockout");
    }

    [Fact]
    public async Task Parallel_refresh_of_one_session_yields_one_new_session()
    {
        var phone = World.NewPhone();
        await Http.Call(HttpMethod.Post, "/api/auth/otp/request", new { phoneNumber = phone });
        var (_, v) = await Http.Call(HttpMethod.Post, "/api/auth/otp/verify", new { phoneNumber = phone, code = "123456" });
        var refresh = v.Content.GetProperty("refreshToken").GetString();
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            Http.Call(HttpMethod.Post, "/api/auth/refresh", new { refreshToken = refresh })));
        Assert.DoesNotContain(results, r => r.Status == 500);
        Assert.Equal(1, results.Count(r => r.Body.Code == 0));
        await NoViolations();
    }

    // ═════════════════════════ Delete behaviour ═════════════════════════

    [Fact]
    public async Task Removing_a_cashier_deletes_only_the_membership_and_keeps_their_history()
    {
        var shop = await _w.OpenShop();
        var c = await _w.Person();
        var card = await _w.Scan(shop, c.Token);
        Ok(await _w.Stamp(card, shop.CashierToken), "stamp");
        var before = await _f.Snapshot();

        Ok(await Http.Call(HttpMethod.Delete, $"/api/staff/{shop.CashierMemberId}", token: shop.OwnerToken), "remove");

        var diff = before.Diff(await _f.Snapshot());
        diff.OnlyTables("BusinessMembers");
        Assert.Equal(new[] { shop.CashierMemberId.ToString() }, diff.Keys("BusinessMembers", "removed"));
        Assert.True(await _f.Db(db => db.Users.AnyAsync(u => u.Id == shop.CashierId)));
        var (_, txs) = await Http.Call(HttpMethod.Get, $"/api/businesses/{shop.BusinessId}/transactions", token: shop.OwnerToken);
        Assert.Contains(txs.Content.GetProperty("items").EnumerateArray(), t => t.GetProperty("cardId").GetInt32() == card);
        Refused(await _w.Stamp(card, shop.CashierToken), "removed cashier stamps", 3004);
        await NoViolations();
    }

    [Fact]
    public async Task Removing_a_branch_is_a_soft_delete_that_keeps_history_and_frees_its_staff()
    {
        var shop = await _w.OpenShop();
        var (_, br) = await Http.Call(HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/branches", new { name = "Second", address = "Street 2" }, shop.OwnerToken);
        var branchId = br.Content.GetProperty("id").GetInt32();
        Ok(await Http.Call(HttpMethod.Post, $"/api/staff/{shop.CashierMemberId}/branch", new { branchId }, shop.OwnerToken), "assign");
        var c = await _w.Person();
        var card = await _w.Scan(shop, c.Token);
        Ok(await _w.Stamp(card, shop.CashierToken), "stamp at branch");
        var before = await _f.Snapshot();

        Ok(await Http.Call(HttpMethod.Delete, $"/api/businesses/{shop.BusinessId}/branches/{branchId}", token: shop.OwnerToken), "remove branch");

        var diff = before.Diff(await _f.Snapshot());
        diff.NothingRemoved().OnlyTables("Branches", "BusinessMembers")
            .OnlyModified("Branches", branchId).OnlyModified("BusinessMembers", shop.CashierMemberId);
        Assert.Equal(1, await _f.Db(db => db.StampTransactions.CountAsync(t => t.CardId == card && t.BranchId == branchId)));
        Ok(await _w.Stamp(card, shop.CashierToken), "stamp after branch removal");
        await NoViolations();

        // Another shop's branch cannot be removed through this shop's address.
        var other = await _w.OpenShop();
        Refused(await Http.Call(HttpMethod.Delete, $"/api/businesses/{shop.BusinessId}/branches/{other.BranchId}", token: shop.OwnerToken), "cross-shop branch", 3012);
    }

    [Fact]
    public async Task Archiving_a_program_keeps_cards_and_history()
    {
        var shop = await _w.OpenShop();
        var c = await _w.Person();
        var card = await _w.Scan(shop, c.Token);
        Ok(await _w.Stamp(card, shop.CashierToken), "stamp");
        var before = await _f.Snapshot();
        Ok(await Http.Call(HttpMethod.Post, $"/api/programs/{shop.ProgramId}/status", new { status = "archived" }, shop.OwnerToken), "archive");
        before.Diff(await _f.Snapshot()).NothingRemoved().OnlyTables("LoyaltyPrograms").OnlyModified("LoyaltyPrograms", shop.ProgramId);
        Ok(await Http.Call(HttpMethod.Get, $"/api/cards/{card}/history", token: c.Token), "history");
    }

    [Fact]
    public async Task Cancelling_a_subscription_keeps_the_payment_record()
    {
        var shop = await _w.OpenShop();
        var admin = await _w.Admin();
        var (_, plans) = await Http.Call(HttpMethod.Get, "/api/admin/plans", token: admin);
        var planId = plans.Content.EnumerateArray().First(p => p.GetProperty("isActive").GetBoolean()).GetProperty("id").GetInt32();
        var (_, sub) = await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{shop.BusinessId}/subscriptions",
            new { planId, periods = 1, amountPaidYer = 5000m, paymentReference = "REF-" + Guid.NewGuid().ToString("N")[..8] }, admin);
        var subId = sub.Content.GetProperty("id").GetInt32();
        Ok(await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{shop.BusinessId}/subscriptions/{subId}/cancel", token: admin), "cancel");
        var row = await _f.Db(db => db.BusinessSubscriptions.AsNoTracking().FirstAsync(s => s.Id == subId));
        Assert.Equal(SubscriptionStatus.Cancelled, row.Status);
        Assert.Equal(5000m, row.AmountPaidYer);
    }

    [Fact]
    public async Task Maintenance_job_purges_only_expired_sessions_codes_and_tokens()
    {
        var shop = await _w.OpenShop();
        var c = await _w.Person();
        var now = DateTime.UtcNow;
        var (oldVisit, freshVisit) = await _f.Db(async db =>
        {
            var old = new VisitSession { BusinessId = shop.BusinessId, StaffUserId = shop.CashierId, CustomerId = c.UserId, QrNonce = "old-" + Guid.NewGuid(), CreatedAt = now.AddDays(-3), ExpiresAt = now.AddDays(-3) };
            var fresh = new VisitSession { BusinessId = shop.BusinessId, StaffUserId = shop.CashierId, CustomerId = c.UserId, QrNonce = "new-" + Guid.NewGuid(), CreatedAt = now, ExpiresAt = now.AddMinutes(10) };
            db.VisitSessions.AddRange(old, fresh);
            await db.SaveChangesAsync();
            return (old.Id, fresh.Id);
        });
        var before = await _f.Snapshot();
        var stamps = before.Tables["StampTransactions"].Count;

        await _f.NewMaintenanceJob().RunOnceAsync(CancellationToken.None);

        var after = await _f.Snapshot();
        var diff = before.Diff(after);
        diff.OnlyTables("VisitSessions", "OtpCodes", "RefreshTokens");
        Assert.Empty(diff.Changes.Where(x => x.Kind != "removed"));
        Assert.Contains(oldVisit.ToString(), diff.Keys("VisitSessions", "removed"));
        Assert.DoesNotContain(freshVisit.ToString(), diff.Keys("VisitSessions", "removed"));
        Assert.Equal(stamps, after.Tables["StampTransactions"].Count);
    }

    // ═════════════════════════ Business rules ═════════════════════════

    [Fact]
    public async Task Reactivating_staff_respects_the_plan_staff_limit()
    {
        var shop = await _w.OpenShop(); // 1 cashier, trial limit 3
        for (var i = 0; i < 2; i++)
            Ok(await Http.Call(HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/staff", new { name = "C" + i, phone = World.NewPhone() }, shop.OwnerToken), "add");
        Ok(await Http.Call(HttpMethod.Post, $"/api/staff/{shop.CashierMemberId}/active", new { isActive = false }, shop.OwnerToken), "deactivate");
        Ok(await Http.Call(HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/staff", new { name = "C3", phone = World.NewPhone() }, shop.OwnerToken), "add into freed slot");

        Refused(await Http.Call(HttpMethod.Post, $"/api/staff/{shop.CashierMemberId}/active", new { isActive = true }, shop.OwnerToken), "reactivate over limit", 3007);
        Assert.Equal(3, await _f.Db(db => db.BusinessMembers.CountAsync(m => m.BusinessId == shop.BusinessId && m.IsActive && m.Role != BusinessRole.Owner)));
    }

    [Fact]
    public async Task Owner_can_adjust_stamps_only_for_their_own_customers()
    {
        var shop = await _w.OpenShop();
        var stranger = await _w.Person();
        var before = await _f.Snapshot();
        Refused(await Http.Call(HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/adjust",
            new { customerId = stranger.UserId, programId = shop.ProgramId, quantity = 5, note = "gift" }, shop.OwnerToken), "stranger");
        before.Diff(await _f.Snapshot()).Empty();

        var customer = await _w.Person();
        var card = await _w.Scan(shop, customer.Token);
        Ok(await Http.Call(HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/adjust",
            new { customerId = customer.UserId, programId = shop.ProgramId, quantity = 2, note = "missed stamps" }, shop.OwnerToken), "own customer");
        Assert.Equal(2, await _w.CardStamps(card));
        Refused(await Http.Call(HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/adjust",
            new { customerId = shop.CashierId, programId = shop.ProgramId, quantity = 2, note = "staff" }, shop.OwnerToken), "own cashier");
        await NoViolations();
    }

    [Fact]
    public async Task Approving_twice_is_refused_and_leaves_one_trial()
    {
        var shop = await _w.OpenShop();
        Refused(await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{shop.BusinessId}/approve", token: await _w.Admin()), "approve again", 3003);
        Assert.Equal(1, await _f.Db(db => db.BusinessSubscriptions.CountAsync(s => s.BusinessId == shop.BusinessId)));
    }

    [Fact]
    public async Task Recording_the_same_payment_twice_does_not_add_a_second_subscription()
    {
        var shop = await _w.OpenShop();
        var admin = await _w.Admin();
        var (_, plans) = await Http.Call(HttpMethod.Get, "/api/admin/plans", token: admin);
        var planId = plans.Content.EnumerateArray().First(p => p.GetProperty("isActive").GetBoolean()).GetProperty("id").GetInt32();
        var reference = "TRX-" + Guid.NewGuid().ToString("N")[..8];
        var body = new { planId, periods = 1, amountPaidYer = 5000m, paymentReference = reference };
        Ok(await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{shop.BusinessId}/subscriptions", body, admin), "first");
        Refused(await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{shop.BusinessId}/subscriptions", body, admin), "duplicate");
        Assert.Equal(1, await _f.Db(db => db.BusinessSubscriptions.CountAsync(s => s.BusinessId == shop.BusinessId && s.PaymentReference == reference)));
    }

    [Fact]
    public async Task Using_an_email_that_is_taken_is_a_clean_refusal_not_a_crash()
    {
        var a = await _w.Person();
        var b = await _w.Person();
        var email = $"dup{Guid.NewGuid():N}"[..12] + "@test.local";
        Ok(await Http.Call(HttpMethod.Put, "/api/me", new { fullName = "A", email }, a.Token), "A");
        var r = await Http.Call(HttpMethod.Put, "/api/me", new { fullName = "B", email }, b.Token);
        Refused(r, "B takes A's email");
        Assert.Null(await _f.Db(db => db.Users.Where(u => u.Id == b.UserId).Select(u => u.Email).FirstAsync()));
        Refused(await Http.Call(HttpMethod.Put, "/api/me", new { fullName = "B", email = "ADMIN@cardloyalty.local" }, b.Token), "admin email");
    }

    // ═════════════════════════ Security ═════════════════════════

    [Fact]
    public async Task Another_shops_staff_cannot_read_or_change_anything()
    {
        var a = await _w.OpenShop();
        var b = await _w.OpenShop();
        var cust = await _w.Person();
        var cardB = await _w.Scan(b, cust.Token);
        var txB = (await _w.Stamp(cardB, b.CashierToken)).Body.Content.GetProperty("transaction").GetProperty("id").GetInt32();
        var (_, qr) = await Http.Call(HttpMethod.Get, "/api/me/qr-token", token: cust.Token);
        var qrToken = qr.Content.GetProperty("token").GetString();
        var before = await _f.Snapshot();

        var attacks = new (HttpMethod M, string Path, object? Body)[]
        {
            (HttpMethod.Put, $"/api/businesses/{b.BusinessId}", new { name = "pwned", category = "cafe", cityId = 1, phone = "771111111" }),
            (HttpMethod.Post, $"/api/businesses/{b.BusinessId}/programs", World.Program("x", 5, [5])),
            (HttpMethod.Put, $"/api/programs/{b.ProgramId}", World.Program("x", 6, [3, 6])),
            (HttpMethod.Post, $"/api/programs/{b.ProgramId}/status", new { status = "archived" }),
            (HttpMethod.Post, $"/api/staff/{b.CashierMemberId}/active", new { isActive = false }),
            (HttpMethod.Post, $"/api/staff/{b.CashierMemberId}/branch", new { branchId = (int?)null }),
            (HttpMethod.Delete, $"/api/staff/{b.CashierMemberId}", null),
            (HttpMethod.Post, $"/api/businesses/{b.BusinessId}/staff", new { name = "spy", phone = World.NewPhone() }),
            (HttpMethod.Post, $"/api/businesses/{b.BusinessId}/branches", new { name = "x", address = "y" }),
            (HttpMethod.Delete, $"/api/businesses/{b.BusinessId}/branches/{b.BranchId}", null),
            (HttpMethod.Post, $"/api/businesses/{b.BusinessId}/adjust", new { customerId = cust.UserId, programId = b.ProgramId, quantity = 5, note = "x" }),
            (HttpMethod.Post, $"/api/businesses/{a.BusinessId}/adjust", new { customerId = cust.UserId, programId = b.ProgramId, quantity = 5, note = "x" }),
            (HttpMethod.Post, $"/api/cards/{cardB}/stamps", new { count = 1 }),
            (HttpMethod.Post, $"/api/cards/{cardB}/redemptions", new { stageStampCount = 3 }),
            (HttpMethod.Post, $"/api/transactions/{txB}/undo", null),
            (HttpMethod.Post, $"/api/businesses/{b.BusinessId}/scan", new { qrToken }),
            (HttpMethod.Post, $"/api/businesses/{b.BusinessId}/resubmit", null),
            (HttpMethod.Get, $"/api/businesses/{b.BusinessId}/staff", null),
            (HttpMethod.Get, $"/api/businesses/{b.BusinessId}/customers", null),
            (HttpMethod.Get, $"/api/businesses/{b.BusinessId}/transactions", null),
            (HttpMethod.Get, $"/api/businesses/{b.BusinessId}/report", null),
            (HttpMethod.Get, $"/api/businesses/{b.BusinessId}/stats", null),
            (HttpMethod.Get, $"/api/cards/{cardB}", null),
            (HttpMethod.Get, $"/api/cards/{cardB}/history", null),
            (HttpMethod.Get, "/api/admin/stats", null),
        };
        foreach (var token in new[] { a.OwnerToken, a.CashierToken })
            foreach (var (m, path, body) in attacks)
                Refused(await Http.Call(m, path, body, token), $"{m} {path}");
        before.Diff(await _f.Snapshot()).Empty();

        // A shop's own cashier cannot use owner tools; another customer cannot see the card; no token = 401.
        Refused(await Http.Call(HttpMethod.Get, $"/api/businesses/{b.BusinessId}/staff", token: b.CashierToken), "cashier staff list", 1002);
        Refused(await Http.Call(HttpMethod.Post, $"/api/businesses/{b.BusinessId}/adjust", new { customerId = cust.UserId, programId = b.ProgramId, quantity = 1, note = "x" }, b.CashierToken), "cashier adjust", 1002);
        var other = await _w.Person();
        Refused(await Http.Call(HttpMethod.Get, $"/api/cards/{cardB}", token: other.Token), "other customer card", 1001);
        var anon = await Http.Call(HttpMethod.Get, "/api/me/cards");
        Assert.Equal(401, anon.Status);
    }

    [Fact]
    public async Task Support_staff_cannot_block_admins_or_suspend_businesses()
    {
        var support = await _w.Support();
        var adminId = await _f.Db(db => db.Users.Where(u => u.Email == "admin@cardloyalty.local").Select(u => u.Id).FirstAsync());
        var shop = await _w.OpenShop();
        try
        {
            Refused(await Http.Call(HttpMethod.Post, $"/api/admin/customers/{adminId}/blocked", new { blocked = true }, support), "support blocks admin", 1002);
            Refused(await Http.Call(HttpMethod.Post, $"/api/admin/app/businesses/{shop.BusinessId}/status", new { status = "suspended", reason = "x" }, support), "support suspends", 1002);
            Assert.True(await _f.Db(db => db.Users.Where(u => u.Id == adminId).Select(u => u.IsActive).FirstAsync()));
            Assert.Equal(BusinessStatus.Active, await _f.Db(db => db.Businesses.Where(b => b.Id == shop.BusinessId).Select(b => b.Status).FirstAsync()));

            var customer = await _w.Person();
            Ok(await Http.Call(HttpMethod.Post, $"/api/admin/customers/{customer.UserId}/blocked", new { blocked = true }, support), "support blocks customer");
            Ok(await Http.Call(HttpMethod.Post, $"/api/admin/customers/{customer.UserId}/blocked", new { blocked = false }, support), "support unblocks customer");
        }
        finally
        {
            // Keep the shared admin usable for the other tests even if the check above failed.
            await _f.Db(async db =>
            {
                await db.Users.Where(u => u.Id == adminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, true));
                return 0;
            });
        }
    }

    [Fact]
    public async Task Blocked_or_demoted_users_lose_access_immediately()
    {
        var admin = await _w.Admin();
        var shop = await _w.OpenShop();
        var c = await _w.Person();
        var card = await _w.Scan(shop, c.Token);

        Ok(await Http.Call(HttpMethod.Post, $"/api/admin/users/{shop.CashierId}/active", new { isActive = false }, admin), "block cashier");
        Refused(await Http.Call(HttpMethod.Get, "/api/me", token: shop.CashierToken), "blocked cashier /me");
        Refused(await _w.Stamp(card, shop.CashierToken), "blocked cashier stamps");
        Assert.Equal(0, await _w.CardStamps(card));

        var person = await _w.Person();
        var email = $"sup{Guid.NewGuid():N}"[..10] + "@test.local";
        Ok(await Http.Call(HttpMethod.Post, $"/api/admin/users/{person.UserId}/platform-role", new { role = "support", email, password = "Support-12345" }, admin), "grant");
        var (_, login) = await Http.Call(HttpMethod.Post, "/api/auth/admin/login", new { email, password = "Support-12345" });
        var supportToken = login.Content.Token();
        Ok(await Http.Call(HttpMethod.Get, "/api/admin/stats", token: supportToken), "support works");
        Ok(await Http.Call(HttpMethod.Post, $"/api/admin/users/{person.UserId}/platform-role", new { role = "none" }, admin), "revoke");
        Refused(await Http.Call(HttpMethod.Get, "/api/admin/stats", token: supportToken), "demoted support");
    }

    [Fact]
    public async Task Extra_fields_in_requests_cannot_raise_privileges()
    {
        var p = await _w.Person();
        await Http.Call(HttpMethod.Put, "/api/me", new { fullName = "Me", platformRole = "admin", isActive = false, phoneNumber = "770000000", id = 1, passwordHash = "x" }, p.Token);
        var u = await _f.Db(db => db.Users.AsNoTracking().FirstAsync(x => x.Id == p.UserId));
        Assert.Equal(PlatformRole.None, u.PlatformRole);
        Assert.True(u.IsActive);
        Assert.Equal(p.Phone, u.PhoneNumber[^9..]);
        Assert.Null(u.PasswordHash);

        var (_, reg) = await Http.Call(HttpMethod.Post, "/api/businesses", new
        {
            name = "Sneaky", category = "cafe", cityId = await _w.CityId(), phone = p.Phone, status = "active", ownerUserId = 1, ownerId = 1, approvedAt = DateTime.UtcNow
        }, p.Token);
        var id = reg.Content.GetProperty("id").GetInt32();
        var b = await _f.Db(db => db.Businesses.AsNoTracking().FirstAsync(x => x.Id == id));
        Assert.Equal(BusinessStatus.PendingApproval, b.Status);
        Assert.Equal(p.UserId, b.OwnerUserId);
        Assert.Null(b.ApprovedAt);
        await NoViolations();
    }

    [Fact]
    public async Task Sql_injection_in_search_and_filters_is_inert()
    {
        _f.CreateClient();
        var admin = await _w.Admin();
        var users = await _f.Db(db => db.Users.CountAsync());
        var before = await _f.Snapshot();
        foreach (var payload in new[] { "' OR 1=1 --", "'; DROP TABLE Users; --", "%' UNION SELECT * FROM Users --", "\u0000", new string('%', 300) })
        {
            var q = Uri.EscapeDataString(payload);
            var r1 = await Http.Call(HttpMethod.Get, $"/api/catalog/businesses?search={q}");
            Assert.NotEqual(500, r1.Status);
            // Real injection strings must match nothing ("\0" and "%%%" are plain "show all" searches on the public list).
            if (r1.Body.Code == 0 && payload.Contains('\''))
                Assert.Equal(0, r1.Body.Content.GetProperty("items").GetArrayLength());
            foreach (var path in new[] { "/api/admin/customers?search=", "/api/admin/app/businesses?search=", "/api/admin/programs?search=", "/api/admin/users?search=", "/api/admin/businesses?search=" })
            {
                var r = await Http.Call(HttpMethod.Get, path + q, token: admin);
                Assert.NotEqual(500, r.Status);
            }
        }
        before.Diff(await _f.Snapshot()).Empty();
        Assert.Equal(users, await _f.Db(db => db.Users.CountAsync()));
    }

    [Fact]
    public async Task Marking_someone_elses_notification_read_changes_nothing()
    {
        var shop = await _w.OpenShop();
        var a = await _w.Person();
        var card = await _w.Scan(shop, a.Token);
        Ok(await _w.Stamp(card, shop.CashierToken), "stamp");
        var noteId = await _f.Db(db => db.Notifications.Where(n => n.UserId == a.UserId).Select(n => n.Id).FirstAsync());
        var b = await _w.Person();
        var before = await _f.Snapshot();
        var (_, r) = await Http.Call(HttpMethod.Post, $"/api/me/notifications/{noteId}/read", token: b.Token);
        Assert.Equal(0, r.Content.GetInt32());
        before.Diff(await _f.Snapshot()).Empty();
    }

    // ═════════════════════════ Validation and unknown ids ═════════════════════════

    [Fact]
    public async Task Invalid_input_is_rejected_and_writes_nothing()
    {
        var shop = await _w.OpenShop();
        var c = await _w.Person();
        var card = await _w.Scan(shop, c.Token);
        var before = await _f.Snapshot();
        var bad = new (HttpMethod M, string Path, object Body, string Token)[]
        {
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/programs", World.Program("x", 2, [2]), shop.OwnerToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/programs", World.Program("x", 31, [31]), shop.OwnerToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/programs", World.Program("x", 6, [3, 3, 6]), shop.OwnerToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/programs", World.Program("x", 6, [3]), shop.OwnerToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/programs", World.Program("", 6, [6]), shop.OwnerToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/programs", World.Program("x", 6, [6], perVisit: 9), shop.OwnerToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/programs", new { name = "x", stampsRequired = 6 }, shop.OwnerToken),
            (HttpMethod.Put, $"/api/programs/{shop.ProgramId}", World.Program("x", 6, [0, 6]), shop.OwnerToken),
            (HttpMethod.Post, $"/api/cards/{card}/stamps", new { count = 0 }, shop.CashierToken),
            (HttpMethod.Post, $"/api/cards/{card}/stamps", new { count = 6 }, shop.CashierToken),
            (HttpMethod.Post, $"/api/cards/{card}/stamps", new { count = 2 }, shop.CashierToken),
            (HttpMethod.Post, $"/api/cards/{card}/redemptions", new { stageStampCount = 3 }, shop.CashierToken),
            (HttpMethod.Post, $"/api/cards/{card}/redemptions", new { stageStampCount = -1 }, shop.CashierToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/adjust", new { customerId = c.UserId, programId = shop.ProgramId, quantity = 31, note = "x" }, shop.OwnerToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/adjust", new { customerId = c.UserId, programId = shop.ProgramId, quantity = 0, note = "x" }, shop.OwnerToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/adjust", new { customerId = c.UserId, programId = shop.ProgramId, quantity = 1, note = "" }, shop.OwnerToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/staff", new { name = "x", phone = "12" }, shop.OwnerToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/staff", new { name = "", phone = World.NewPhone() }, shop.OwnerToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/staff", new { name = "x", phone = World.NewPhone(), role = "owner" }, shop.OwnerToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/branches", new { name = "", address = "x" }, shop.OwnerToken),
            (HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/branches", new { name = "x", address = "x", latitude = 91 }, shop.OwnerToken),
            (HttpMethod.Put, $"/api/businesses/{shop.BusinessId}", new { name = "", category = "cafe", cityId = 1, phone = "771234567" }, shop.OwnerToken),
            (HttpMethod.Put, $"/api/businesses/{shop.BusinessId}", new { name = "x", category = "nope", cityId = 1, phone = "771234567" }, shop.OwnerToken),
            (HttpMethod.Put, $"/api/businesses/{shop.BusinessId}", new { name = "x", category = "cafe", cityId = 99999, phone = "771234567" }, shop.OwnerToken),
            (HttpMethod.Put, "/api/me", new { fullName = "", email = "x" }, c.Token),
            (HttpMethod.Put, "/api/me", new { fullName = "ok", email = "not-an-email" }, c.Token),
            (HttpMethod.Put, "/api/me", new { fullName = "ok", preferredLanguage = "fr" }, c.Token),
            (HttpMethod.Put, "/api/me", new { fullName = new string('x', 101) }, c.Token),
            (HttpMethod.Post, $"/api/staff/{shop.CashierMemberId}/branch", new { branchId = 999999 }, shop.OwnerToken),
        };
        foreach (var (m, path, body, token) in bad)
            Refused(await Http.Call(m, path, body, token), $"{m} {path} {JsonSerializer.Serialize(body)}");
        before.Diff(await _f.Snapshot()).Empty();
    }

    [Fact]
    public async Task Unknown_ids_answer_not_found_and_never_crash()
    {
        var shop = await _w.OpenShop();
        var admin = await _w.Admin();
        const int x = 987654;
        var calls = new (HttpMethod M, string Path, object? Body, string? Token)[]
        {
            (HttpMethod.Get, $"/api/cards/{x}", null, shop.OwnerToken),
            (HttpMethod.Get, $"/api/cards/{x}/history", null, shop.OwnerToken),
            (HttpMethod.Post, $"/api/cards/{x}/stamps", new { count = 1 }, shop.CashierToken),
            (HttpMethod.Post, $"/api/transactions/{x}/undo", null, shop.CashierToken),
            (HttpMethod.Put, $"/api/programs/{x}", World.Program("x", 6, [6]), shop.OwnerToken),
            (HttpMethod.Post, $"/api/programs/{x}/status", new { status = "active" }, shop.OwnerToken),
            (HttpMethod.Delete, $"/api/staff/{x}", null, shop.OwnerToken),
            (HttpMethod.Post, $"/api/staff/{x}/active", new { isActive = true }, shop.OwnerToken),
            (HttpMethod.Get, $"/api/businesses/{x}/staff", null, shop.OwnerToken),
            (HttpMethod.Put, $"/api/businesses/{x}", new { name = "x", category = "cafe", cityId = 1, phone = "771234567" }, shop.OwnerToken),
            (HttpMethod.Get, $"/api/catalog/businesses/{x}", null, null),
            (HttpMethod.Get, $"/api/catalog/programs/{x}", null, null),
            (HttpMethod.Post, "/api/me/cards", new { programId = x }, shop.OwnerToken),
            (HttpMethod.Get, $"/api/admin/customers/{x}", null, admin),
            (HttpMethod.Get, $"/api/admin/businesses/{x}", null, admin),
            (HttpMethod.Post, $"/api/admin/businesses/{x}/approve", null, admin),
            (HttpMethod.Post, $"/api/admin/users/{x}/active", new { isActive = false }, admin),
            (HttpMethod.Post, $"/api/admin/programs/{x}/status", new { status = "paused" }, admin),
            (HttpMethod.Post, $"/api/admin/businesses/{shop.BusinessId}/subscriptions/{x}/cancel", null, admin),
        };
        var before = await _f.Snapshot();
        foreach (var (m, path, body, token) in calls)
        {
            var (status, env) = await Http.Call(m, path, body, token);
            Assert.True(status is 404 or 403 or 400, $"{m} {path}: got {status} code {env?.Code}");
        }
        Assert.Equal(404, (int)(await Http.GetAsync($"/api/files/{x}")).StatusCode);
        before.Diff(await _f.Snapshot()).Empty();
    }
}
