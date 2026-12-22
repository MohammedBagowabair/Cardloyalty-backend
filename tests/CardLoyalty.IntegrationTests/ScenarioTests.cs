using System.Text.Json;

namespace CardLoyalty.IntegrationTests;

/// <summary>
/// The pilot scenarios from docs/TEST_ACCOUNTS.md, run against the seeded demo data: everything a person
/// would check by hand on two phones and the admin web app, without SMS, push or hosting.
/// </summary>
[Collection(ApiCollection.Name)]
public class ScenarioTests
{
    private readonly ApiFactory _factory;
    private readonly HttpClient _client;

    public ScenarioTests(ApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<string> Token(string phone) => (await _factory.SessionFor(phone)).Token();

    private async Task<string> AdminLogin(string email, string password)
    {
        var (_, login) = await _client.Call(HttpMethod.Post, "/api/auth/admin/login", new { email, password });
        Assert.Equal(0, login.Code);
        return login.Content.Token();
    }

    private async Task<int> BusinessOf(string token)
    {
        var (_, m) = await _client.Call(HttpMethod.Get, "/api/me/memberships", token: token);
        return m.Content[0].GetProperty("businessId").GetInt32();
    }

    [Fact]
    public async Task Discover_lists_the_five_active_businesses_only()
    {
        var (_, page) = await _client.Call(HttpMethod.Get, "/api/catalog/businesses");
        var names = page.Content.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("name").GetString()).ToList();
        Assert.Contains("مقهى الكورنيش", names);
        Assert.Contains("مغسلة النظافة", names);
        Assert.DoesNotContain("كافيه القمر", names); // suspended
        foreach (var category in new[] { "cafe", "juiceDessert", "fastFood", "barberSalon", "carService" })
        {
            var (_, filtered) = await _client.Call(HttpMethod.Get, $"/api/catalog/businesses?category={category}");
            Assert.True(filtered.Content.GetProperty("total").GetInt32() >= 1, category);
        }
    }

    [Fact]
    public async Task Customer_wallet_and_inbox_have_history()
    {
        var customer = await Token("+967770000003");
        var (_, cards) = await _client.Call(HttpMethod.Get, "/api/me/cards", token: customer);
        Assert.True(cards.Content.GetArrayLength() >= 2);
        var (_, history) = await _client.Call(HttpMethod.Get, "/api/me/transactions", token: customer);
        Assert.True(history.Content.GetProperty("total").GetInt32() >= 3);
        var (_, inbox) = await _client.Call(HttpMethod.Get, "/api/me/notifications/unread-count", token: customer);
        Assert.True(inbox.Content.GetInt32() >= 2);
    }

    [Fact]
    public async Task Juice_cashier_hands_over_the_waiting_reward()
    {
        var customer = await Token("+967770000003");
        var cashier = await Token("+967770000012");
        var businessId = await BusinessOf(cashier);

        var (_, qr) = await _client.Call(HttpMethod.Get, "/api/me/qr-token", token: customer);
        var (_, scan) = await _client.Call(HttpMethod.Post, $"/api/businesses/{businessId}/scan",
            new { qrToken = qr.Content.GetProperty("token").GetString() }, cashier);
        Assert.Equal(0, scan.Code);
        var card = scan.Content.GetProperty("cards")[0].GetProperty("card");
        Assert.Equal(4, card.GetProperty("stamps").GetInt32());

        var (_, redeemed) = await _client.Call(HttpMethod.Post, $"/api/cards/{card.GetProperty("id").GetInt32()}/redemptions",
            new { stageStampCount = 4 }, cashier);
        Assert.Equal(0, redeemed.Code);
        Assert.Equal("إضافة آيس كريم", redeemed.Content.GetProperty("transaction").GetProperty("rewardTitle").GetString());
    }

    [Fact]
    public async Task Owner_dashboard_and_report_have_two_weeks_of_data()
    {
        var owner = await Token("+967770000001");
        var businessId = await BusinessOf(owner);
        var (_, stats) = await _client.Call(HttpMethod.Get, $"/api/businesses/{businessId}/stats", token: owner);
        Assert.True(stats.Content.GetProperty("totalCustomers").GetInt32() >= 3);
        var stamped = stats.Content.GetProperty("dailyStamps").EnumerateArray().Sum(d => d.GetProperty("count").GetInt32());
        Assert.True(stamped > 0);

        var (_, report) = await _client.Call(HttpMethod.Get, $"/api/businesses/{businessId}/report?days=14", token: owner);
        Assert.True(report.Content.GetProperty("topCustomers").GetArrayLength() >= 1);
        var (_, staff) = await _client.Call(HttpMethod.Get, $"/api/businesses/{businessId}/staff", token: owner);
        Assert.True(staff.Content.GetArrayLength() >= 3); // owner + two cashiers
    }

    [Fact]
    public async Task Suspended_business_cannot_stamp()
    {
        var owner = await Token("+967770000061");
        var customer = await Token("+967770000003");
        var businessId = await BusinessOf(owner);
        var (_, qr) = await _client.Call(HttpMethod.Get, "/api/me/qr-token", token: customer);
        var (status, scan) = await _client.Call(HttpMethod.Post, $"/api/businesses/{businessId}/scan",
            new { qrToken = qr.Content.GetProperty("token").GetString() }, owner);
        Assert.Equal(403, status);
        Assert.Equal(3002, scan.Code);
    }

    [Fact]
    public async Task Pending_business_is_approved_then_goes_live()
    {
        var admin = await AdminLogin("admin@cardloyalty.local", "Admin@12345");
        var (_, pending) = await _client.Call(HttpMethod.Get, "/api/admin/app/businesses?status=pendingApproval", token: admin);
        var business = pending.Content.GetProperty("items").EnumerateArray()
            .First(b => b.GetProperty("name").GetString() == "حلويات السعادة");
        var businessId = business.GetProperty("id").GetInt32();

        var (_, approved) = await _client.Call(HttpMethod.Post, $"/api/admin/app/businesses/{businessId}/status",
            new { status = "active" }, admin);
        Assert.Equal("active", approved.Content.GetProperty("status").GetString());

        var owner = await Token("+967770000051");
        var (_, programs) = await _client.Call(HttpMethod.Get, $"/api/catalog/businesses/{businessId}/programs", token: owner);
        var programId = programs.Content[0].GetProperty("id").GetInt32();
        var (_, activated) = await _client.Call(HttpMethod.Post, $"/api/programs/{programId}/status", new { status = "active" }, owner);
        Assert.Equal(0, activated.Code);

        var (_, live) = await _client.Call(HttpMethod.Get, $"/api/catalog/businesses/{businessId}/programs");
        Assert.Equal("active", live.Content[0].GetProperty("status").GetString());

        var (_, audit) = await _client.Call(HttpMethod.Get, "/api/admin/audit?action=ChangeBusinessStatus", token: admin);
        Assert.Contains(audit.Content.GetProperty("items").EnumerateArray(),
            e => e.GetProperty("targetName").GetString() == "حلويات السعادة");
    }

    [Fact]
    public async Task Admin_sees_the_fraud_examples()
    {
        var admin = await AdminLogin("admin@cardloyalty.local", "Admin@12345");
        var (_, flagged) = await _client.Call(HttpMethod.Get, "/api/admin/transactions?flaggedOnly=true&limit=200", token: admin);
        var flags = flagged.Content.GetProperty("items").EnumerateArray()
            .SelectMany(t => t.GetProperty("flags").EnumerateArray().Select(f => f.GetString()))
            .ToHashSet();
        Assert.Contains("largeVisit", flags);
        Assert.Contains("frequentVisits", flags);
        Assert.Contains("reversed", flags);
    }

    [Fact]
    public async Task Support_can_read_but_not_moderate_programs()
    {
        var support = await AdminLogin("support@cardloyalty.local", "Support@12345");
        var (_, stats) = await _client.Call(HttpMethod.Get, "/api/admin/stats", token: support);
        Assert.Equal(0, stats.Code);
        // 11 seeded customers (+ sign-ups from other tests); the 12 owners and cashiers are not counted.
        Assert.InRange(stats.Content.GetProperty("customersTotal").GetInt32(), 11, 14);

        var (_, programs) = await _client.Call(HttpMethod.Get, "/api/admin/programs", token: support);
        var programId = programs.Content.GetProperty("items")[0].GetProperty("program").GetProperty("id").GetInt32();
        var (status, _) = await _client.Call(HttpMethod.Post, $"/api/admin/programs/{programId}/status",
            new { status = "paused" }, support);
        Assert.Equal(403, status);

        var (_, team) = await _client.Call(HttpMethod.Get, "/api/admin/team", token: support);
        Assert.Equal(2, team.Content.GetArrayLength());
    }

    [Fact]
    public async Task Barber_owner_stamps_without_cashiers()
    {
        var owner = await Token("+967770000031");
        var customer = await Token("+967770000003");
        var businessId = await BusinessOf(owner);
        var (_, qr) = await _client.Call(HttpMethod.Get, "/api/me/qr-token", token: customer);
        var (_, scan) = await _client.Call(HttpMethod.Post, $"/api/businesses/{businessId}/scan",
            new { qrToken = qr.Content.GetProperty("token").GetString() }, owner);
        var cardId = scan.Content.GetProperty("cards")[0].GetProperty("card").GetProperty("id").GetInt32();
        var (_, stamp) = await _client.Call(HttpMethod.Post, $"/api/cards/{cardId}/stamps", new { count = 1 }, owner);
        Assert.True(stamp.Code is 0 or 5005, $"code {stamp.Code}");
    }
}
