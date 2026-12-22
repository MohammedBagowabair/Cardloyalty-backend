using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CardLoyalty.Application.Common.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CardLoyalty.Infrastructure.Services;

// ════════════════════════════════════════════════════════════════════════════
// OTP delivery — chosen by OtpDelivery:Provider = Log | WhatsApp | HttpSms
// ════════════════════════════════════════════════════════════════════════════

public sealed class OtpDeliveryOptions
{
    public const string SectionName = "OtpDelivery";

    /// <summary>Log (development), WhatsApp (Meta Cloud API) or HttpSms (any HTTP SMS gateway).</summary>
    public string Provider { get; set; } = "Log";

    public WhatsAppOtpOptions WhatsApp { get; set; } = new();
    public HttpSmsOtpOptions HttpSms { get; set; } = new();
}

public sealed class WhatsAppOtpOptions
{
    public string ApiVersion { get; set; } = "v21.0";
    public string PhoneNumberId { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;

    /// <summary>An approved "authentication" template with one code parameter and a copy-code button.</summary>
    public string TemplateName { get; set; } = string.Empty;
    public string LanguageCode { get; set; } = "ar";
}

public sealed class HttpSmsOtpOptions
{
    public string Url { get; set; } = string.Empty;

    /// <summary>Header that carries <see cref="ApiKey"/> (e.g. "Authorization" or "X-API-Key"); empty = none.</summary>
    public string ApiKeyHeader { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>JSON body with {phone}, {phoneLocal} and {message} placeholders (values are JSON-escaped).</summary>
    public string BodyTemplate { get; set; } = "{\"to\":\"{phone}\",\"message\":\"{message}\"}";

    /// <summary>SMS text; {code} is replaced with the one-time code.</summary>
    public string MessageTemplate { get; set; } = "رمز التحقق الخاص بك: {code}\nYour code: {code}";
}

/// <summary>Sends the code as a WhatsApp authentication-template message (Meta Cloud API).</summary>
public sealed class WhatsAppOtpSender : IOtpSender
{
    public const string HttpClientName = "whatsapp";

    private readonly IHttpClientFactory _http;
    private readonly WhatsAppOtpOptions _options;

    public WhatsAppOtpSender(IHttpClientFactory http, IOptions<OtpDeliveryOptions> options)
    {
        _http = http;
        _options = options.Value.WhatsApp;
    }

    public async Task SendAsync(string phoneNumber, string code, CancellationToken ct)
    {
        var client = _http.CreateClient(HttpClientName);
        var url = $"https://graph.facebook.com/{_options.ApiVersion}/{_options.PhoneNumberId}/messages";
        var payload = new
        {
            messaging_product = "whatsapp",
            to = phoneNumber.TrimStart('+'),
            type = "template",
            template = new
            {
                name = _options.TemplateName,
                language = new { code = _options.LanguageCode },
                components = new object[]
                {
                    new { type = "body", parameters = new[] { new { type = "text", text = code } } },
                    new
                    {
                        type = "button", sub_type = "url", index = "0",
                        parameters = new[] { new { type = "text", text = code } }
                    }
                }
            }
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AccessToken);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"WhatsApp returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
    }
}

/// <summary>Sends the code through a configurable HTTP SMS gateway.</summary>
public sealed class HttpSmsOtpSender : IOtpSender
{
    public const string HttpClientName = "sms";

    private readonly IHttpClientFactory _http;
    private readonly HttpSmsOtpOptions _options;

    public HttpSmsOtpSender(IHttpClientFactory http, IOptions<OtpDeliveryOptions> options)
    {
        _http = http;
        _options = options.Value.HttpSms;
    }

    public async Task SendAsync(string phoneNumber, string code, CancellationToken ct)
    {
        var message = _options.MessageTemplate.Replace("{code}", code);
        var local = phoneNumber.StartsWith("+967") ? "0" + phoneNumber[4..] : phoneNumber;
        var body = _options.BodyTemplate
            .Replace("{phone}", Escape(phoneNumber))
            .Replace("{phoneLocal}", Escape(local))
            .Replace("{message}", Escape(message));

        using var request = new HttpRequestMessage(HttpMethod.Post, _options.Url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(_options.ApiKeyHeader))
            request.Headers.TryAddWithoutValidation(_options.ApiKeyHeader, _options.ApiKey);

        var client = _http.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"SMS gateway returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
    }

    /// <summary>JSON string escaping without the surrounding quotes.</summary>
    private static string Escape(string value) => JsonSerializer.Serialize(value)[1..^1];
}

// ════════════════════════════════════════════════════════════════════════════
// Push — Firebase Cloud Messaging HTTP v1 with a service account
// ════════════════════════════════════════════════════════════════════════════

public sealed class FirebaseOptions
{
    public const string SectionName = "Firebase";

    /// <summary>Push is on when a service account is configured.</summary>
    public bool Enabled => !string.IsNullOrWhiteSpace(ServiceAccountJson) || !string.IsNullOrWhiteSpace(ServiceAccountPath);

    /// <summary>Path to the service-account JSON file (keep it outside the repo).</summary>
    public string ServiceAccountPath { get; set; } = string.Empty;

    /// <summary>Or the JSON itself (e.g. from appsettings.*.Local.json).</summary>
    public string ServiceAccountJson { get; set; } = string.Empty;
}

public sealed class FcmPushSender : IPushSender
{
    public const string HttpClientName = "fcm";
    private const string Scope = "https://www.googleapis.com/auth/firebase.messaging";

    private readonly IHttpClientFactory _http;
    private readonly TimeProvider _time;
    private readonly ILogger<FcmPushSender> _logger;
    private readonly Lazy<ServiceAccount> _account;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _accessToken;
    private DateTimeOffset _accessTokenExpires;

    public FcmPushSender(IHttpClientFactory http, IOptions<FirebaseOptions> options, TimeProvider time,
        ILogger<FcmPushSender> logger)
    {
        _http = http;
        _time = time;
        _logger = logger;
        var o = options.Value;
        _account = new Lazy<ServiceAccount>(() =>
        {
            var json = !string.IsNullOrWhiteSpace(o.ServiceAccountJson) ? o.ServiceAccountJson : File.ReadAllText(o.ServiceAccountPath);
            return JsonSerializer.Deserialize<ServiceAccount>(json)
                   ?? throw new InvalidOperationException("Firebase service account JSON is empty.");
        });
    }

    public async Task<IReadOnlyCollection<string>> SendAsync(IReadOnlyCollection<string> deviceTokens, string title,
        string body, IReadOnlyDictionary<string, string>? data, CancellationToken ct)
    {
        var invalid = new ConcurrentBag<string>();
        if (deviceTokens.Count == 0)
            return [];

        var account = _account.Value;
        var accessToken = await GetAccessTokenAsync(account, ct);
        var client = _http.CreateClient(HttpClientName);
        var url = $"https://fcm.googleapis.com/v1/projects/{account.ProjectId}/messages:send";

        foreach (var token in deviceTokens)
        {
            var payload = new
            {
                message = new
                {
                    token,
                    notification = new { title, body },
                    data,
                    android = new { priority = "high", notification = new { sound = "default" } }
                }
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await client.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                continue;

            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode == HttpStatusCode.NotFound || text.Contains("UNREGISTERED") ||
                (response.StatusCode == HttpStatusCode.BadRequest && text.Contains("registration token")))
                invalid.Add(token);
            else
                _logger.LogWarning("FCM returned {Status}: {Body}", (int)response.StatusCode, text);
        }
        return invalid.ToArray();
    }

    private async Task<string> GetAccessTokenAsync(ServiceAccount account, CancellationToken ct)
    {
        await _tokenLock.WaitAsync(ct);
        try
        {
            var now = _time.GetUtcNow();
            if (_accessToken is not null && now < _accessTokenExpires.AddMinutes(-5))
                return _accessToken;

            using var rsa = RSA.Create();
            rsa.ImportFromPem(account.PrivateKey);
            var assertion = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = account.ClientEmail,
                Audience = account.TokenUri,
                IssuedAt = now.UtcDateTime,
                NotBefore = now.UtcDateTime,
                Expires = now.UtcDateTime.AddHours(1),
                Subject = new ClaimsIdentity([new Claim("scope", Scope)]),
                SigningCredentials = new SigningCredentials(
                    new RsaSecurityKey(rsa) { CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false } },
                    SecurityAlgorithms.RsaSha256)
            });

            var client = _http.CreateClient(HttpClientName);
            using var response = await client.PostAsync(account.TokenUri, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = assertion
            }), ct);
            response.EnsureSuccessStatusCode();
            var token = await response.Content.ReadFromJsonAsync<GoogleToken>(ct)
                        ?? throw new InvalidOperationException("Empty Google token response.");
            _accessToken = token.AccessToken;
            _accessTokenExpires = now.AddSeconds(token.ExpiresIn);
            return _accessToken;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private sealed class ServiceAccount
    {
        [JsonPropertyName("project_id")] public string ProjectId { get; set; } = string.Empty;
        [JsonPropertyName("client_email")] public string ClientEmail { get; set; } = string.Empty;
        [JsonPropertyName("private_key")] public string PrivateKey { get; set; } = string.Empty;
        [JsonPropertyName("token_uri")] public string TokenUri { get; set; } = "https://oauth2.googleapis.com/token";
    }

    private sealed class GoogleToken
    {
        [JsonPropertyName("access_token")] public string AccessToken { get; set; } = string.Empty;
        [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
    }
}
