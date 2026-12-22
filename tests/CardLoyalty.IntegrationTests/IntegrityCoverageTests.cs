using System.Net.Http.Headers;
using System.Text.Json;
using CardLoyalty.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CardLoyalty.IntegrationTests;

/// <summary>
/// Lifecycle checks for the endpoints the other suites do not reach: admin catalog, the classic
/// moderation routes, logout, image upload, device tokens and the "my …" lists.
/// </summary>
[Collection(IntegrityCollection.Name)]
public class IntegrityCoverageTests
{
    private readonly IntegrityFactory _f;
    private readonly World _w;
    private HttpClient Http => _w.Http;

    public IntegrityCoverageTests(IntegrityFactory factory)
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

    private static JsonElement Items(JsonElement content) =>
        content.ValueKind == JsonValueKind.Array ? content : content.GetProperty("items");

    [Fact]
    public async Task Admin_categories_cities_and_plans_create_update_without_side_effects()
    {
        var admin = await _w.Admin();
        var support = await _w.Support();
        var code = "t" + Guid.NewGuid().ToString("N")[..8];

        var (_, cat) = await Http.Call(HttpMethod.Post, "/api/admin/categories",
            new { nameAr = "تجربة", nameEn = "Test", code, sortOrder = 90, isActive = true }, admin);
        Assert.Equal(0, cat.Code);
        var catId = cat.Content.GetProperty("id").GetInt32();
        var (_, cats) = await Http.Call(HttpMethod.Get, "/api/admin/categories", token: admin);
        Assert.Contains(cats.Content.EnumerateArray(), c => c.GetProperty("id").GetInt32() == catId);

        var before = await _f.Snapshot();
        Ok(await Http.Call(HttpMethod.Put, $"/api/admin/categories/{catId}",
            new { nameAr = "تجربة ٢", nameEn = "Test 2", code, sortOrder = 91, isActive = false }, admin), "update category");
        var diff = before.Diff(await _f.Snapshot());
        diff.NothingRemoved().OnlyTables("Categories", "AdminAuditEntries").OnlyModified("Categories", catId);
        var (_, publicCats) = await Http.Call(HttpMethod.Get, "/api/catalog/categories");
        Assert.DoesNotContain(publicCats.Content.EnumerateArray(), c => c.GetProperty("code").GetString() == code);

        Refused(await Http.Call(HttpMethod.Post, "/api/admin/categories",
            new { nameAr = "x", nameEn = "x", code, sortOrder = 1, isActive = true }, admin), "duplicate category code");
        Refused(await Http.Call(HttpMethod.Post, "/api/admin/categories",
            new { nameAr = "x", nameEn = "x", code = "s" + code, sortOrder = 1, isActive = true }, support), "support creates category", 1002);
        Refused(await Http.Call(HttpMethod.Put, "/api/admin/categories/987654",
            new { nameAr = "x", nameEn = "x", code = "z" + code, sortOrder = 1, isActive = true }, admin), "unknown category", 1001);

        var (_, city) = await Http.Call(HttpMethod.Post, "/api/admin/cities", new { nameAr = "مدينة", nameEn = "Town", sortOrder = 50, isActive = true }, admin);
        Assert.Equal(0, city.Code);
        var cityId = city.Content.GetProperty("id").GetInt32();
        before = await _f.Snapshot();
        Ok(await Http.Call(HttpMethod.Put, $"/api/admin/cities/{cityId}", new { nameAr = "مدينة", nameEn = "Town 2", sortOrder = 51, isActive = true }, admin), "update city");
        before.Diff(await _f.Snapshot()).NothingRemoved().OnlyTables("Cities", "AdminAuditEntries").OnlyModified("Cities", cityId);
        var (_, cities) = await Http.Call(HttpMethod.Get, "/api/admin/cities", token: admin);
        Assert.Contains(cities.Content.EnumerateArray(), c => c.GetProperty("id").GetInt32() == cityId);
        Refused(await Http.Call(HttpMethod.Post, "/api/admin/cities", new { nameAr = "x", nameEn = "x", sortOrder = 1, isActive = true }, support), "support creates city", 1002);

        // Changing a plan must not rewrite subscriptions already sold on it.
        var shop = await _w.OpenShop();
        var (_, plan) = await Http.Call(HttpMethod.Post, "/api/admin/plans",
            new { nameAr = "خطة", nameEn = "Plan T", priceYer = 1000m, durationDays = 30, maxPrograms = 3, maxStaff = 5, sortOrder = 9, isActive = true }, admin);
        var planId = plan.Content.GetProperty("id").GetInt32();
        Ok(await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{shop.BusinessId}/subscriptions",
            new { planId, periods = 1, amountPaidYer = 1000m, paymentReference = "P-" + Guid.NewGuid().ToString("N")[..6] }, admin), "sell plan");
        before = await _f.Snapshot();
        Ok(await Http.Call(HttpMethod.Put, $"/api/admin/plans/{planId}",
            new { nameAr = "خطة", nameEn = "Plan T", priceYer = 2000m, durationDays = 60, maxPrograms = 4, maxStaff = 6, sortOrder = 9, isActive = true }, admin), "update plan");
        before.Diff(await _f.Snapshot()).NothingRemoved().OnlyTables("SubscriptionPlans", "AdminAuditEntries").OnlyModified("SubscriptionPlans", planId);
        Refused(await Http.Call(HttpMethod.Put, $"/api/admin/plans/{planId}",
            new { nameAr = "x", nameEn = "x", priceYer = 1m, durationDays = 1, maxPrograms = 1, maxStaff = 1, sortOrder = 1, isActive = true }, support), "support edits plan", 1002);
    }

    [Fact]
    public async Task Classic_moderation_routes_follow_the_status_rules_and_roles()
    {
        var admin = await _w.Admin();
        var support = await _w.Support();
        var owner = await _w.Person("Owner");
        var (_, reg) = await Http.Call(HttpMethod.Post, "/api/businesses",
            new { name = "Mod " + owner.Phone, category = "cafe", cityId = await _w.CityId(), phone = owner.Phone }, owner.Token);
        var id = reg.Content.GetProperty("id").GetInt32();
        BusinessStatus Status() => _f.Db(db => db.Businesses.Where(b => b.Id == id).Select(b => b.Status).FirstAsync()).Result;

        var before = await _f.Snapshot();
        Ok(await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{id}/reject", new { reason = "Missing photos" }, support), "support rejects");
        before.Diff(await _f.Snapshot()).NothingRemoved().OnlyTables("Businesses", "Notifications", "AdminAuditEntries").OnlyModified("Businesses", id);
        Assert.Equal(BusinessStatus.Rejected, Status());
        Refused(await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{id}/reject", new { reason = "again" }, admin), "reject twice", 3003);

        Ok(await Http.Call(HttpMethod.Post, $"/api/businesses/{id}/resubmit", token: owner.Token), "resubmit");
        Ok(await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{id}/approve", token: support), "approve");
        Refused(await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{id}/suspend", new { reason = "x" }, support), "support suspends", 1002);
        Refused(await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{id}/reactivate", token: admin), "reactivate active", 3003);
        Ok(await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{id}/suspend", new { reason = "Complaints" }, admin), "admin suspends");
        Assert.Equal(BusinessStatus.Suspended, Status());
        Refused(await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{id}/reactivate", token: support), "support reactivates", 1002);
        Ok(await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{id}/reactivate", token: admin), "admin reactivates");
        Assert.Equal(BusinessStatus.Active, Status());
        Assert.Equal(1, await _f.Db(db => db.BusinessSubscriptions.CountAsync(s => s.BusinessId == id)));
        Assert.Empty(await _f.IntegrityViolations());
    }

    [Fact]
    public async Task Logout_revokes_the_session_but_keeps_its_record()
    {
        var phone = World.NewPhone();
        await Http.Call(HttpMethod.Post, "/api/auth/otp/request", new { phoneNumber = phone });
        var (_, v) = await Http.Call(HttpMethod.Post, "/api/auth/otp/verify", new { phoneNumber = phone, code = "123456" });
        var refresh = v.Content.GetProperty("refreshToken").GetString();
        var before = await _f.Snapshot();

        Ok(await Http.Call(HttpMethod.Post, "/api/auth/logout", new { refreshToken = refresh }), "logout");
        var diff = before.Diff(await _f.Snapshot());
        diff.NothingRemoved().OnlyTables("RefreshTokens");
        Assert.Single(diff.Keys("RefreshTokens", "modified"));
        Refused(await Http.Call(HttpMethod.Post, "/api/auth/refresh", new { refreshToken = refresh }), "refresh after logout", 2009);
        var (s, _) = await Http.Call(HttpMethod.Post, "/api/auth/logout", new { refreshToken = "not-a-token" });
        Assert.NotEqual(500, s);
    }

    private async Task<(int Status, Envelope Body)> Upload(int businessId, string token, byte[] bytes, string name)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", name);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/businesses/{businessId}/images/logo") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.AcceptLanguage.ParseAdd("en");
        using var response = await Http.SendAsync(request);
        var env = JsonSerializer.Deserialize<Envelope>(await response.Content.ReadAsStringAsync(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        return ((int)response.StatusCode, env);
    }

    [Fact]
    public async Task Logo_upload_replaces_the_link_keeps_old_files_and_rejects_fakes()
    {
        var shop = await _w.OpenShop();
        var other = await _w.OpenShop();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5, 6, 7, 8];

        var first = await Upload(shop.BusinessId, shop.OwnerToken, png, "logo.png");
        Ok(first, "upload");
        var url = first.Body.Content.GetString()!;
        var path = Uri.TryCreate(url, UriKind.Absolute, out var abs) ? abs.PathAndQuery : url;
        Assert.Equal(200, (int)(await Http.GetAsync(path)).StatusCode);
        var firstFile = await _f.Db(db => db.Businesses.Where(b => b.Id == shop.BusinessId).Select(b => b.LogoFileId).FirstAsync());

        var before = await _f.Snapshot();
        Ok(await Upload(shop.BusinessId, shop.OwnerToken, png, "logo2.png"), "replace");
        var diff = before.Diff(await _f.Snapshot());
        diff.NothingRemoved().OnlyTables("MediaFiles", "Businesses").OnlyModified("Businesses", shop.BusinessId);
        Assert.Single(diff.Keys("MediaFiles", "added"));
        Assert.True(await _f.Db(db => db.MediaFiles.AnyAsync(m => m.Id == firstFile)));

        before = await _f.Snapshot();
        Refused(await Upload(shop.BusinessId, shop.OwnerToken, "MZ\u0090fake-exe"u8.ToArray(), "evil.png"), "fake png", 7003);
        Refused(await Upload(shop.BusinessId, shop.OwnerToken, png, "logo.exe"), "exe extension", 7003);
        Refused(await Upload(shop.BusinessId, other.OwnerToken, png, "x.png"), "other shop's owner", 3004);
        Refused(await Upload(shop.BusinessId, shop.CashierToken, png, "x.png"), "cashier", 1002);
        before.Diff(await _f.Snapshot()).Empty();
    }

    [Fact]
    public async Task Device_token_is_stored_once_and_follows_the_last_sign_in()
    {
        var a = await _w.Person();
        var b = await _w.Person();
        var token = "fcm-" + Guid.NewGuid().ToString("N");
        Ok(await Http.Call(HttpMethod.Post, "/api/me/devices", new { token, platform = "android" }, a.Token), "register");
        Ok(await Http.Call(HttpMethod.Post, "/api/me/devices", new { token, platform = "android" }, a.Token), "register again");
        Assert.Equal(1, await _f.Db(db => db.DeviceTokens.CountAsync(d => d.Token == token)));

        var before = await _f.Snapshot();
        Ok(await Http.Call(HttpMethod.Post, "/api/me/devices", new { token, platform = "android" }, b.Token), "same phone, new user");
        before.Diff(await _f.Snapshot()).NothingRemoved().OnlyTables("DeviceTokens");
        Assert.Equal(b.UserId, await _f.Db(db => db.DeviceTokens.Where(d => d.Token == token).Select(d => d.UserId).FirstAsync()));
        Refused(await Http.Call(HttpMethod.Post, "/api/me/devices", new { token = "", platform = "android" }, a.Token), "empty token", 1000);
    }

    [Fact]
    public async Task My_businesses_activity_and_notifications_only_show_my_rows()
    {
        var shop = await _w.OpenShop();
        var customer = await _w.Person();
        var other = await _w.Person();
        var card = await _w.Scan(shop, customer.Token);
        var otherCard = await _w.Scan(shop, other.Token);
        var stamp = await _w.Stamp(card, shop.CashierToken);
        Ok(stamp, "stamp");
        Ok(await _w.Stamp(otherCard, shop.CashierToken), "stamp other");
        var txId = stamp.Body.Content.GetProperty("transaction").GetProperty("id").GetInt32();

        var (_, mine) = await Http.Call(HttpMethod.Get, "/api/me/businesses", token: shop.OwnerToken);
        Assert.Single(mine.Content.EnumerateArray());
        Assert.Equal(shop.BusinessId, mine.Content[0].GetProperty("id").GetInt32());
        var (_, none) = await Http.Call(HttpMethod.Get, "/api/me/businesses", token: customer.Token);
        Assert.Equal(0, none.Content.GetArrayLength());

        var (_, today) = await Http.Call(HttpMethod.Get, "/api/me/activity/today", token: shop.CashierToken);
        Assert.Contains(today.Content.EnumerateArray(), e => e.GetProperty("transaction").GetProperty("id").GetInt32() == txId);

        var (_, notes) = await Http.Call(HttpMethod.Get, "/api/me/notifications", token: customer.Token);
        var items = Items(notes.Content);
        Assert.True(items.GetArrayLength() > 0);
        var mineIds = await _f.Db(db => db.Notifications.Where(n => n.UserId == customer.UserId).Select(n => n.Id).ToListAsync());
        Assert.All(items.EnumerateArray(), n => Assert.Contains(n.GetProperty("id").GetInt32(), mineIds));

        var before = await _f.Snapshot();
        Ok(await Http.Call(HttpMethod.Post, "/api/me/notifications/read-all", token: customer.Token), "read all");
        var after = await _f.Snapshot();
        var diff = before.Diff(after);
        diff.NothingRemoved().OnlyTables("Notifications");
        Assert.NotEmpty(diff.Keys("Notifications", "modified"));
        Assert.All(diff.Keys("Notifications", "modified"), k => Assert.Equal(customer.UserId.ToString(), after.Tables["Notifications"][k]["UserId"]));
        var (_, unread) = await Http.Call(HttpMethod.Get, "/api/me/notifications/unread-count", token: customer.Token);
        Assert.Equal(0, unread.Content.GetInt32());
        var (_, otherUnread) = await Http.Call(HttpMethod.Get, "/api/me/notifications/unread-count", token: other.Token);
        Assert.True(otherUnread.Content.GetInt32() > 0);
    }
}
