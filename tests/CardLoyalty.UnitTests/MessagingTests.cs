using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using CardLoyalty.Domain.Entities;
using CardLoyalty.Domain.Enums;
using CardLoyalty.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CardLoyalty.UnitTests;

/// <summary>Records requests and answers them with a canned response.</summary>
public sealed class FakeHttp : HttpMessageHandler, IHttpClientFactory
{
    private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _respond;
    public List<(HttpRequestMessage Request, string Body)> Requests { get; } = new();

    public FakeHttp(Func<HttpRequestMessage, string, HttpResponseMessage> respond) => _respond = respond;

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request, body));
        return _respond(request, body);
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
}

public class OtpSenderTests
{
    [Fact]
    public async Task WhatsApp_sends_the_authentication_template()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Json(HttpStatusCode.OK, "{}"));
        var sender = new WhatsAppOtpSender(http, Options.Create(new OtpDeliveryOptions
        {
            WhatsApp = new WhatsAppOtpOptions { PhoneNumberId = "123", AccessToken = "tok", TemplateName = "otp_ar" }
        }));

        await sender.SendAsync("+967771234567", "654321", CancellationToken.None);

        var (request, body) = Assert.Single(http.Requests);
        Assert.Equal("https://graph.facebook.com/v21.0/123/messages", request.RequestUri!.ToString());
        Assert.Equal("Bearer tok", request.Headers.Authorization!.ToString());
        using var json = JsonDocument.Parse(body);
        Assert.Equal("967771234567", json.RootElement.GetProperty("to").GetString());
        Assert.Equal("otp_ar", json.RootElement.GetProperty("template").GetProperty("name").GetString());
        Assert.Contains("654321", body);
    }

    [Fact]
    public async Task WhatsApp_failure_throws_so_the_user_sees_send_failed()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Json(HttpStatusCode.BadRequest, "{\"error\":{}}"));
        var sender = new WhatsAppOtpSender(http, Options.Create(new OtpDeliveryOptions()));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            sender.SendAsync("+967771234567", "1", CancellationToken.None));
    }

    [Fact]
    public async Task Sms_gateway_fills_the_body_template_and_key()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Json(HttpStatusCode.OK, "{}"));
        var sender = new HttpSmsOtpSender(http, Options.Create(new OtpDeliveryOptions
        {
            HttpSms = new HttpSmsOtpOptions
            {
                Url = "https://sms.example/send",
                ApiKeyHeader = "X-API-Key",
                ApiKey = "k1",
                BodyTemplate = "{\"to\":\"{phoneLocal}\",\"text\":\"{message}\"}",
                MessageTemplate = "Code \"{code}\""
            }
        }));

        await sender.SendAsync("+967771234567", "111222", CancellationToken.None);

        var (request, body) = Assert.Single(http.Requests);
        Assert.Equal("k1", request.Headers.GetValues("X-API-Key").Single());
        using var json = JsonDocument.Parse(body);
        Assert.Equal("0771234567", json.RootElement.GetProperty("to").GetString());
        Assert.Equal("Code \"111222\"", json.RootElement.GetProperty("text").GetString());
    }
}

public class FcmPushSenderTests
{
    private static string ServiceAccountJson()
    {
        using var rsa = RSA.Create(2048);
        return JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["project_id"] = "loyalty-test",
            ["client_email"] = "push@loyalty-test.iam.gserviceaccount.com",
            ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(),
            ["token_uri"] = "https://oauth2.googleapis.com/token"
        });
    }

    [Fact]
    public async Task Sends_each_token_and_reports_unregistered_ones()
    {
        var http = new FakeHttp((request, _) =>
        {
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
                return FakeHttp.Json(HttpStatusCode.OK, "{\"access_token\":\"g1\",\"expires_in\":3600}");
            return request.Content!.ReadAsStringAsync().Result.Contains("\"dead\"")
                ? FakeHttp.Json(HttpStatusCode.NotFound, "{\"error\":{\"status\":\"NOT_FOUND\",\"details\":[{\"errorCode\":\"UNREGISTERED\"}]}}")
                : FakeHttp.Json(HttpStatusCode.OK, "{\"name\":\"m1\"}");
        });
        var sender = new FcmPushSender(http, Options.Create(new FirebaseOptions { ServiceAccountJson = ServiceAccountJson() }),
            TimeProvider.System, NullLogger<FcmPushSender>.Instance);

        var invalid = await sender.SendAsync(["live", "dead"], "Stamp", "+1", new Dictionary<string, string> { ["k"] = "v" },
            CancellationToken.None);

        Assert.Equal(["dead"], invalid);
        Assert.Equal(3, http.Requests.Count); // one token exchange, two sends
        var send = http.Requests[1];
        Assert.Equal("https://fcm.googleapis.com/v1/projects/loyalty-test/messages:send", send.Request.RequestUri!.ToString());
        Assert.Equal("Bearer g1", send.Request.Headers.Authorization!.ToString());
        Assert.Contains("urn:ietf:params:oauth:grant-type:jwt-bearer", http.Requests[0].Body.Replace("%3A", ":"));
    }

    [Fact]
    public async Task Invalid_tokens_are_deleted_after_a_push()
    {
        using var h = new TestHarness();
        h.Db.DeviceTokens.AddRange(
            new DeviceToken { UserId = h.Customer.Id, Token = "live", Platform = DevicePlatform.Android, UpdatedAt = DateTime.UtcNow },
            new DeviceToken { UserId = h.Customer.Id, Token = "dead", Platform = DevicePlatform.Android, UpdatedAt = DateTime.UtcNow });
        await h.Db.SaveChangesAsync();
        var notifications = new NotificationService(h.Db, new DeadTokenPush(), h.Time, NullLogger<NotificationService>.Instance);

        notifications.Add(h.Customer.Id, NotificationType.StampEarned, "t", "b");
        await h.Db.SaveChangesAsync();
        await notifications.PushPendingAsync(CancellationToken.None);

        Assert.Equal(["live"], await h.Db.DeviceTokens.Select(d => d.Token).ToListAsync());
    }

    private sealed class DeadTokenPush : CardLoyalty.Application.Common.Abstractions.IPushSender
    {
        public Task<IReadOnlyCollection<string>> SendAsync(IReadOnlyCollection<string> deviceTokens, string title, string body,
            IReadOnlyDictionary<string, string>? data, CancellationToken ct) =>
            Task.FromResult<IReadOnlyCollection<string>>(deviceTokens.Where(t => t == "dead").ToArray());
    }
}
