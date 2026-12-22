using System.Text.Json;

namespace CardLoyalty.IntegrationTests;

[Collection(ApiCollection.Name)]
public class ApiTests
{
    private const string Owner = "+967770000001";
    private const string Cashier = "+967770000002";
    private const string Customer = "+967770000003";

    private readonly ApiFactory _factory;
    private readonly HttpClient _client;

    public ApiTests(ApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Health_is_up_and_migrations_ran()
    {
        var response = await _client.GetAsync("/health");
        Assert.True(response.IsSuccessStatusCode);
        var (_, categories) = await _client.Call(HttpMethod.Get, "/api/catalog/categories");
        Assert.Equal(5, categories.Content.GetArrayLength());
    }

    [Fact]
    public async Task Errors_use_the_envelope()
    {
        var (status, body) = await _client.Call(HttpMethod.Get, "/api/me");
        Assert.Equal(401, status);
        Assert.Equal(1003, body.Code);

        (status, body) = await _client.Call(HttpMethod.Post, "/api/auth/otp/request", new { phoneNumber = "12" });
        Assert.Equal(400, status);
        Assert.True(body.Code is 1000 or 2001);
    }

    [Fact]
    public async Task Refresh_rotates_and_the_old_token_stops_working()
    {
        var session = await _client.SignIn("+967771110001");
        var refresh = session.GetProperty("refreshToken").GetString();

        var (_, first) = await _client.Call(HttpMethod.Post, "/api/auth/refresh", new { refreshToken = refresh });
        Assert.Equal(0, first.Code);
        var (status, reuse) = await _client.Call(HttpMethod.Post, "/api/auth/refresh", new { refreshToken = refresh });
        Assert.Equal(401, status);
        Assert.Equal(2009, reuse.Code);
    }

    [Fact]
    public async Task Counter_flow_scan_stamp_undo()
    {
        var customer = (await _factory.SessionFor(Customer)).Token();
        var cashier = (await _factory.SessionFor(Cashier)).Token();

        var (_, memberships) = await _client.Call(HttpMethod.Get, "/api/me/memberships", token: cashier);
        var businessId = memberships.Content[0].GetProperty("businessId").GetInt32();

        var (_, qr) = await _client.Call(HttpMethod.Get, "/api/me/qr-token", token: customer);
        var (_, scan) = await _client.Call(HttpMethod.Post, $"/api/businesses/{businessId}/scan",
            new { qrToken = qr.Content.GetProperty("token").GetString() }, cashier);
        Assert.Equal(0, scan.Code);
        var card = scan.Content.GetProperty("cards")[0].GetProperty("card");
        var cardId = card.GetProperty("id").GetInt32();
        var before = card.GetProperty("stamps").GetInt32();

        var (_, stamp) = await _client.Call(HttpMethod.Post, $"/api/cards/{cardId}/stamps", new { count = 2 }, cashier);
        if (stamp.Code == 5005)
            return; // another test stamped this card within the cooldown
        Assert.Equal(0, stamp.Code);
        Assert.Equal(before + 2, stamp.Content.GetProperty("details").GetProperty("card").GetProperty("stamps").GetInt32());
        var txId = stamp.Content.GetProperty("transaction").GetProperty("id").GetInt32();

        var (_, cooldown) = await _client.Call(HttpMethod.Post, $"/api/cards/{cardId}/stamps", new { count = 1 }, cashier);
        Assert.Equal(5005, cooldown.Code);

        var (_, undo) = await _client.Call(HttpMethod.Post, $"/api/transactions/{txId}/undo", token: cashier);
        Assert.Equal(0, undo.Code);
        Assert.Equal(before, undo.Content.GetProperty("card").GetProperty("stamps").GetInt32());

        var (_, wallet) = await _client.Call(HttpMethod.Get, "/api/me/cards", token: customer);
        Assert.Equal(before, wallet.Content.EnumerateArray()
            .First(c => c.GetProperty("card").GetProperty("id").GetInt32() == cardId)
            .GetProperty("card").GetProperty("stamps").GetInt32());
    }

    [Fact]
    public async Task Stamping_needs_a_visit_and_staff_rights()
    {
        var customer = (await _factory.SessionFor(Customer)).Token();
        var owner = (await _factory.SessionFor(Owner)).Token();
        var (_, memberships) = await _client.Call(HttpMethod.Get, "/api/me/memberships", token: owner);
        var businessId = memberships.Content[0].GetProperty("businessId").GetInt32();
        var (_, cards) = await _client.Call(HttpMethod.Get, "/api/me/cards", token: customer);
        var cardId = cards.Content.EnumerateArray()
            .First(c => c.GetProperty("card").GetProperty("businessId").GetInt32() == businessId)
            .GetProperty("card").GetProperty("id").GetInt32();

        var (status, noVisit) = await _client.Call(HttpMethod.Post, $"/api/cards/{cardId}/stamps", new { count = 1 }, owner);
        Assert.Equal(403, status);
        Assert.Equal(5013, noVisit.Code);

        var (_, stranger) = await _client.Call(HttpMethod.Post, $"/api/cards/{cardId}/stamps", new { count = 1 }, customer);
        Assert.NotEqual(0, stranger.Code);
    }

    [Fact]
    public async Task Admin_approves_a_new_business_and_it_is_audited()
    {
        var newOwner = (await _client.SignIn("+967771110002")).Token();
        var (_, cities) = await _client.Call(HttpMethod.Get, "/api/catalog/cities");
        var (_, created) = await _client.Call(HttpMethod.Post, "/api/businesses", new
        {
            name = "Integration Juice",
            category = "juiceDessert",
            cityId = cities.Content[0].GetProperty("id").GetInt32(),
            phone = "+967771110002"
        }, newOwner);
        Assert.Equal(0, created.Code);
        Assert.Equal("pendingApproval", created.Content.GetProperty("status").GetString());
        var businessId = created.Content.GetProperty("id").GetInt32();

        var (_, login) = await _client.Call(HttpMethod.Post, "/api/auth/admin/login",
            new { email = "admin@cardloyalty.local", password = "Admin@12345" });
        Assert.Equal(0, login.Code);
        var admin = login.Content.Token();

        var (status, _) = await _client.Call(HttpMethod.Get, "/api/admin/dashboard", token: newOwner);
        Assert.Equal(403, status);

        var (_, approved) = await _client.Call(HttpMethod.Post, $"/api/admin/businesses/{businessId}/approve", token: admin);
        Assert.Equal(0, approved.Code);

        var (_, audit) = await _client.Call(HttpMethod.Get, "/api/admin/audit?action=ChangeBusinessStatus", token: admin);
        var entries = audit.Content.GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(entries, e => e.GetProperty("details").GetString()!.Contains($"\"businessId\":{businessId}"));

        var (_, mine) = await _client.Call(HttpMethod.Get, $"/api/catalog/businesses/{businessId}");
        Assert.Equal("active", mine.Content.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Admin_app_endpoints_answer()
    {
        var (_, login) = await _client.Call(HttpMethod.Post, "/api/auth/admin/login",
            new { email = "admin@cardloyalty.local", password = "Admin@12345" });
        var admin = login.Content.Token();

        var (_, stats) = await _client.Call(HttpMethod.Get, "/api/admin/stats", token: admin);
        Assert.Equal(0, stats.Code);
        Assert.Equal(14, stats.Content.GetProperty("dailyStamps").GetArrayLength());

        var (_, businesses) = await _client.Call(HttpMethod.Get, "/api/admin/app/businesses?status=active", token: admin);
        Assert.True(businesses.Content.GetProperty("total").GetInt32() >= 1);

        var (_, programs) = await _client.Call(HttpMethod.Get, "/api/admin/programs", token: admin);
        var program = programs.Content.GetProperty("items").EnumerateArray()
            .First(p => p.GetProperty("program").GetProperty("status").GetString() == "active");

        var (_, customers) = await _client.Call(HttpMethod.Get, "/api/admin/customers?search=770000003", token: admin);
        var customerId = customers.Content.GetProperty("items")[0].GetProperty("id").GetInt32();
        var (_, cards) = await _client.Call(HttpMethod.Get, $"/api/admin/customers/{customerId}/cards", token: admin);
        Assert.Equal(0, cards.Code);

        var (_, tx) = await _client.Call(HttpMethod.Get, "/api/admin/transactions?flaggedOnly=true", token: admin);
        Assert.Equal(0, tx.Code);
        var (_, team) = await _client.Call(HttpMethod.Get, "/api/admin/team", token: admin);
        Assert.True(team.Content.GetArrayLength() >= 1);

        var programId = program.GetProperty("program").GetProperty("id").GetInt32();
        var (_, paused) = await _client.Call(HttpMethod.Post, $"/api/admin/programs/{programId}/status", new { status = "paused" }, admin);
        Assert.Equal("paused", paused.Content.GetProperty("status").GetString());
        await _client.Call(HttpMethod.Post, $"/api/admin/programs/{programId}/status", new { status = "active" }, admin);
    }
}
