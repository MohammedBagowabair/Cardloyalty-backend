using CardLoyalty.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CardLoyalty.IntegrationTests;

/// <summary>Help requests: the full conversation, privacy, shop requests and limits, on a real database.</summary>
[Collection(IntegrityCollection.Name)]
public class SupportTests
{
    private readonly IntegrityFactory _f;
    private readonly World _w;
    private HttpClient Http => _w.Http;

    public SupportTests(IntegrityFactory factory)
    {
        _f = factory;
        _w = new World(factory);
    }

    private static void Ok((int Status, Envelope Body) r, string what) =>
        Assert.True(r.Body.Code == 0, $"{what}: expected success, got {r.Status} code {r.Body.Code} {r.Body.Message}");

    private static void Refused((int Status, Envelope Body) r, string what, params int[] codes)
    {
        Assert.True(r.Status != 500, $"{what}: server error 500 ({r.Body.Message})");
        Assert.True(r.Body.Code != 0, $"{what}: expected a refusal but it succeeded");
        if (codes.Length > 0)
            Assert.True(codes.Contains(r.Body.Code), $"{what}: expected code {string.Join("/", codes)}, got {r.Body.Code}");
    }

    private static string Status(Envelope e) => e.Content.GetProperty("status").GetString()!;

    [Fact]
    public async Task Customer_and_team_hold_a_conversation_and_nothing_is_lost()
    {
        var customer = await _w.Person("Huda");
        var admin = await _w.Admin();
        var support = await _w.Support();
        var before = await _f.Snapshot();

        var (_, opened) = await Http.Call(HttpMethod.Post, "/api/support/tickets",
            new { subject = "My stamp is missing", message = "I visited yesterday but got no stamp." }, customer.Token);
        Assert.Equal(0, opened.Code);
        var id = opened.Content.GetProperty("id").GetInt32();
        Assert.Equal("open", Status(opened));
        Assert.Equal("customer", opened.Content.GetProperty("requesterRole").GetString());
        Assert.Equal("Huda", opened.Content.GetProperty("requesterName").GetString());

        var (_, mine) = await Http.Call(HttpMethod.Get, "/api/support/tickets", token: customer.Token);
        Assert.Contains(mine.Content.EnumerateArray(), t => t.GetProperty("id").GetInt32() == id);
        var (_, queue) = await Http.Call(HttpMethod.Get, "/api/admin/support/tickets?status=open", token: support);
        Assert.Contains(queue.Content.GetProperty("items").EnumerateArray(), t => t.GetProperty("id").GetInt32() == id);

        var (_, replied) = await Http.Call(HttpMethod.Post, $"/api/admin/support/tickets/{id}/replies", new { body = "We added it. Sorry!" }, support);
        Assert.Equal(0, replied.Code);
        Assert.Equal("waiting", Status(replied));
        Assert.True(replied.Content.GetProperty("messages")[1].GetProperty("fromTeam").GetBoolean());
        Assert.True(await _f.Db(db => db.Notifications.AnyAsync(n => n.UserId == customer.UserId && n.Title == "رد من فريق الدعم")));

        var (_, answered) = await Http.Call(HttpMethod.Post, $"/api/support/tickets/{id}/messages", new { body = "Thank you!" }, customer.Token);
        Assert.Equal("open", Status(answered));
        var (_, resolved) = await Http.Call(HttpMethod.Post, $"/api/admin/support/tickets/{id}/status", new { status = "resolved" }, admin);
        Assert.Equal("resolved", Status(resolved));
        var (_, reopened) = await Http.Call(HttpMethod.Post, $"/api/support/tickets/{id}/messages", new { body = "One more question" }, customer.Token);
        Assert.Equal("open", Status(reopened));
        Assert.Equal(4, reopened.Content.GetProperty("messages").GetArrayLength());

        var diff = before.Diff(await _f.Snapshot());
        diff.NothingRemoved().OnlyTables("SupportTickets", "SupportTicketMessages", "Notifications", "AdminAuditEntries");
        Assert.Single(diff.Keys("SupportTickets", "added"));
        Assert.Equal(4, diff.Keys("SupportTicketMessages", "added").Count);
        Assert.Empty(await _f.IntegrityViolations());
    }

    [Fact]
    public async Task Requests_are_private_and_team_tools_need_the_team()
    {
        var owner = await _w.Person();
        var other = await _w.Person();
        var (_, opened) = await Http.Call(HttpMethod.Post, "/api/support/tickets", new { subject = "Private", message = "Only me" }, owner.Token);
        var id = opened.Content.GetProperty("id").GetInt32();
        var admin = await _w.Admin();
        var before = await _f.Snapshot();

        Refused(await Http.Call(HttpMethod.Get, $"/api/support/tickets/{id}", token: other.Token), "read other's", 1001);
        Refused(await Http.Call(HttpMethod.Post, $"/api/support/tickets/{id}/messages", new { body = "hi" }, other.Token), "write other's", 1001);
        var (_, list) = await Http.Call(HttpMethod.Get, "/api/support/tickets", token: other.Token);
        Assert.DoesNotContain(list.Content.EnumerateArray(), t => t.GetProperty("id").GetInt32() == id);
        Refused(await Http.Call(HttpMethod.Get, "/api/admin/support/tickets", token: other.Token), "customer lists queue", 1002);
        Refused(await Http.Call(HttpMethod.Post, $"/api/admin/support/tickets/{id}/replies", new { body = "x" }, owner.Token), "customer replies as team", 1002);
        Refused(await Http.Call(HttpMethod.Post, $"/api/admin/support/tickets/{id}/status", new { status = "resolved" }, owner.Token), "customer resolves", 1002);
        Assert.Equal(401, (await Http.Call(HttpMethod.Get, "/api/support/tickets")).Status);
        Refused(await Http.Call(HttpMethod.Get, "/api/admin/support/tickets/987654", token: admin), "unknown ticket", 1001);
        before.Diff(await _f.Snapshot()).Empty();
    }

    [Fact]
    public async Task Shop_requests_carry_the_role_and_need_membership()
    {
        var shop = await _w.OpenShop();
        var stranger = await _w.Person();

        var (_, fromOwner) = await Http.Call(HttpMethod.Post, "/api/support/tickets",
            new { subject = "Plan question", message = "How do I upgrade?", businessId = shop.BusinessId }, shop.OwnerToken);
        Assert.Equal(0, fromOwner.Code);
        Assert.Equal("owner", fromOwner.Content.GetProperty("requesterRole").GetString());
        Assert.Equal(shop.BusinessId, fromOwner.Content.GetProperty("businessId").GetInt32());

        var (_, fromCashier) = await Http.Call(HttpMethod.Post, "/api/support/tickets",
            new { subject = "Scanner", message = "Camera does not open", businessId = shop.BusinessId }, shop.CashierToken);
        Assert.Equal("cashier", fromCashier.Content.GetProperty("requesterRole").GetString());

        var before = await _f.Snapshot();
        Refused(await Http.Call(HttpMethod.Post, "/api/support/tickets",
            new { subject = "x", message = "y", businessId = shop.BusinessId }, stranger.Token), "stranger for shop", 3004);
        before.Diff(await _f.Snapshot()).Empty();
    }

    [Fact]
    public async Task Invalid_requests_and_too_many_open_ones_are_refused()
    {
        var c = await _w.Person();
        var before = await _f.Snapshot();
        Refused(await Http.Call(HttpMethod.Post, "/api/support/tickets", new { subject = "", message = "x" }, c.Token), "empty subject", 1000);
        Refused(await Http.Call(HttpMethod.Post, "/api/support/tickets", new { subject = new string('s', 151), message = "x" }, c.Token), "long subject", 1000);
        Refused(await Http.Call(HttpMethod.Post, "/api/support/tickets", new { subject = "ok", message = new string('m', 2001) }, c.Token), "long message", 1000);
        Refused(await Http.Call(HttpMethod.Post, "/api/support/tickets", new { subject = "ok", message = "" }, c.Token), "empty message", 1000);
        before.Diff(await _f.Snapshot()).Empty();

        for (var i = 0; i < 5; i++)
            Ok(await Http.Call(HttpMethod.Post, "/api/support/tickets", new { subject = $"Q{i}", message = "help" }, c.Token), $"open {i}");
        Refused(await Http.Call(HttpMethod.Post, "/api/support/tickets", new { subject = "Q6", message = "help" }, c.Token), "sixth open", 1000);
        Assert.Equal(5, await _f.Db(db => db.SupportTickets.CountAsync(t => t.RequesterUserId == c.UserId)));

        // Once one is resolved, a new request is allowed again.
        var firstId = await _f.Db(db => db.SupportTickets.Where(t => t.RequesterUserId == c.UserId).OrderBy(t => t.Id).Select(t => t.Id).FirstAsync());
        Ok(await Http.Call(HttpMethod.Post, $"/api/admin/support/tickets/{firstId}/status", new { status = "resolved" }, await _w.Admin()), "resolve");
        Ok(await Http.Call(HttpMethod.Post, "/api/support/tickets", new { subject = "Q6", message = "help" }, c.Token), "after resolve");
        Assert.Equal(1, await _f.Db(db => db.SupportTickets.CountAsync(t => t.RequesterUserId == c.UserId && t.Status == TicketStatus.Resolved)));
    }
}
