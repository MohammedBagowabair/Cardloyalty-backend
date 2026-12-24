using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CardLoyalty.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CardLoyalty.IntegrationTests;

/// <summary>
/// The real API (Development settings, fixed OTP 123456, demo data) on a fresh LocalDB database
/// that is dropped when the tests finish. Set CARDLOYALTY_TEST_DB to use another SQL Server.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _connectionString =
        Environment.GetEnvironmentVariable("CARDLOYALTY_TEST_DB") ??
        $"Server=(localdb)\\{Environment.GetEnvironmentVariable("CARDLOYALTY_TEST_LOCALDB") ?? "MSSQLLocalDB"};Database=CardLoyalty_IT_{Guid.NewGuid():N};Trusted_Connection=True;TrustServerCertificate=True";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = _connectionString,
            ["Serilog:MinimumLevel:Default"] = "Warning",
            // Tests sign in many times from one address.
            ["RateLimiting:Enabled"] = "false"
        }));
    }

    private readonly Dictionary<string, JsonElement> _sessions = new();
    private readonly SemaphoreSlim _signInLock = new(1, 1);

    /// <summary>Signs a phone in once per test run (the OTP resend cooldown is 60 s).</summary>
    public async Task<JsonElement> SessionFor(string phone)
    {
        await _signInLock.WaitAsync();
        try
        {
            if (!_sessions.TryGetValue(phone, out var session))
                _sessions[phone] = session = await CreateClient().SignIn(phone);
            return session;
        }
        finally
        {
            _signInLock.Release();
        }
    }

    public Task InitializeAsync() => Task.CompletedTask;

    async Task IAsyncLifetime.DisposeAsync()
    {
        using (var scope = Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeletedAsync();
        await base.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}

/// <summary>The API envelope as the app reads it.</summary>
public sealed record Envelope(int Code, string Message, JsonElement Content, JsonElement Error);

public static class ApiClientExtensions
{
    public static async Task<(int Status, Envelope Body)> Call(this HttpClient client, HttpMethod method, string path,
        object? body = null, string? token = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.AcceptLanguage.ParseAdd("en");
        using var response = await client.SendAsync(request);
        var envelope = await response.Content.ReadFromJsonAsync<Envelope>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return ((int)response.StatusCode, envelope!);
    }

    public static async Task<JsonElement> SignIn(this HttpClient client, string phone)
    {
        var (_, request) = await client.Call(HttpMethod.Post, "/api/auth/otp/request", new { phoneNumber = phone });
        Assert.Equal(0, request.Code);
        var (_, verify) = await client.Call(HttpMethod.Post, "/api/auth/otp/verify", new { phoneNumber = phone, code = "123456" });
        Assert.Equal(0, verify.Code);
        return verify.Content;
    }

    public static string Token(this JsonElement session) => session.GetProperty("accessToken").GetString()!;
}
