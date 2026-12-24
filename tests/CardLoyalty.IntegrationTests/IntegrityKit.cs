using System.Data;
using System.Text;
using System.Text.Json;
using CardLoyalty.Infrastructure.BackgroundJobs;
using CardLoyalty.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CardLoyalty.IntegrationTests;

/// <summary>
/// The real API on its own throwaway LocalDB database (CardLoyalty_ITG_*), dropped afterwards.
/// The hourly clean-up job is switched off so before/after snapshots are never disturbed;
/// tests run it on purpose instead. Never points at the dev or production database.
/// </summary>
public sealed class IntegrityFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public string ConnectionString { get; } =
        $"Server=(localdb)\\{Environment.GetEnvironmentVariable("CARDLOYALTY_TEST_LOCALDB") ?? "MSSQLLocalDB"};Database=CardLoyalty_ITG_{Guid.NewGuid():N};Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Safety rule: refuse to run anywhere but a throwaway LocalDB database.
        if (!ConnectionString.Contains("(localdb)") || !ConnectionString.Contains("CardLoyalty_ITG_"))
            throw new InvalidOperationException("Integrity tests only run against a throwaway LocalDB database.");

        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = ConnectionString,
            ["Serilog:MinimumLevel:Default"] = "Warning",
            ["RateLimiting:Enabled"] = "false"
        }));
        builder.ConfigureTestServices(services =>
        {
            var job = services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(MaintenanceService)).ToList();
            foreach (var d in job) services.Remove(d);
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;

    async Task IAsyncLifetime.DisposeAsync()
    {
        using (var scope = Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeletedAsync();
        await base.DisposeAsync();
    }

    public MaintenanceService NewMaintenanceJob() => ActivatorUtilities.CreateInstance<MaintenanceService>(Services);

    public async Task<T> Db<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public Task<DbSnapshot> Snapshot() => DbSnapshot.TakeAsync(this);

    public async Task<List<string>> IntegrityViolations() => await IntegrityChecks.RunAsync(ConnectionString);
}

[CollectionDefinition(Name)]
public sealed class IntegrityCollection : ICollectionFixture<IntegrityFactory>
{
    public const string Name = "integrity";
}

/// <summary>Every row of every table, keyed by primary key, as "column=value" text.</summary>
public sealed class DbSnapshot
{
    public Dictionary<string, Dictionary<string, Dictionary<string, string>>> Tables { get; } = new();

    public static async Task<DbSnapshot> TakeAsync(IntegrityFactory factory)
    {
        var tables = await factory.Db(db => Task.FromResult(db.Model.GetEntityTypes()
            .Where(e => e.GetTableName() is not null && e.FindPrimaryKey() is not null)
            .Select(e => (Table: e.GetTableName()!, Key: e.FindPrimaryKey()!.Properties.Select(p => p.GetColumnName()).ToList()))
            .DistinctBy(t => t.Table)
            .ToList()));

        var snap = new DbSnapshot();
        await using var conn = new SqlConnection(factory.ConnectionString);
        await conn.OpenAsync();
        foreach (var (table, key) in tables)
        {
            var rows = new Dictionary<string, Dictionary<string, string>>();
            await using var cmd = new SqlCommand($"SELECT * FROM [dbo].[{table}]", conn);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var row = new Dictionary<string, string>();
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    var v = reader.IsDBNull(i) ? "NULL" : reader.GetValue(i) switch
                    {
                        byte[] b => Convert.ToHexString(b),
                        DateTime d => d.ToString("O"),
                        var o => Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture) ?? ""
                    };
                    row[reader.GetName(i)] = v;
                }
                rows[string.Join("|", key.Select(k => row[k]))] = row;
            }
            snap.Tables[table] = rows;
        }
        return snap;
    }

    public SnapshotDiff Diff(DbSnapshot after)
    {
        var diff = new SnapshotDiff();
        foreach (var (table, before) in Tables)
        {
            var now = after.Tables.GetValueOrDefault(table) ?? new();
            foreach (var k in now.Keys.Except(before.Keys)) diff.Add(table, "added", k, null);
            foreach (var k in before.Keys.Except(now.Keys)) diff.Add(table, "removed", k, null);
            foreach (var k in before.Keys.Intersect(now.Keys))
            {
                var cols = before[k].Where(c => now[k].GetValueOrDefault(c.Key) != c.Value).Select(c => c.Key).ToList();
                if (cols.Count > 0) diff.Add(table, "modified", k, cols);
            }
        }
        return diff;
    }
}

public sealed record RowChange(string Table, string Kind, string Key, IReadOnlyList<string>? Columns);

public sealed class SnapshotDiff
{
    public List<RowChange> Changes { get; } = new();

    public void Add(string table, string kind, string key, List<string>? cols) => Changes.Add(new RowChange(table, kind, key, cols));

    public IEnumerable<RowChange> In(string table) => Changes.Where(c => c.Table == table);
    public List<string> Keys(string table, string kind) => In(table).Where(c => c.Kind == kind).Select(c => c.Key).ToList();

    /// <summary>No row was removed anywhere.</summary>
    public SnapshotDiff NothingRemoved()
    {
        var removed = Changes.Where(c => c.Kind == "removed").ToList();
        Assert.True(removed.Count == 0, "Rows were deleted: " + Describe(removed));
        return this;
    }

    /// <summary>Only the listed tables changed at all.</summary>
    public SnapshotDiff OnlyTables(params string[] tables)
    {
        var other = Changes.Where(c => !tables.Contains(c.Table)).ToList();
        Assert.True(other.Count == 0, "Unexpected changes: " + Describe(other));
        return this;
    }

    /// <summary>In <paramref name="table"/>, only the rows with these keys were modified.</summary>
    public SnapshotDiff OnlyModified(string table, params int[] ids)
    {
        var other = In(table).Where(c => c.Kind == "modified" && !ids.Select(i => i.ToString()).Contains(c.Key)).ToList();
        Assert.True(other.Count == 0, $"Unrelated {table} rows were modified: " + Describe(other));
        return this;
    }

    public SnapshotDiff Empty()
    {
        Assert.True(Changes.Count == 0, "The database changed: " + Describe(Changes));
        return this;
    }

    public static string Describe(IEnumerable<RowChange> c) =>
        string.Join("; ", c.Take(20).Select(x => $"{x.Table}#{x.Key} {x.Kind}{(x.Columns is null ? "" : " [" + string.Join(",", x.Columns) + "]")}"));
}

/// <summary>Relational and business-rule checks run straight against SQL Server.</summary>
public static class IntegrityChecks
{
    private static readonly (string Name, string Sql)[] Checks =
    [
        ("Disabled or untrusted foreign keys",
            "SELECT name FROM sys.foreign_keys WHERE is_disabled = 1 OR is_not_trusted = 1"),
        ("Foreign keys that cascade or set null on delete",
            "SELECT name FROM sys.foreign_keys WHERE delete_referential_action <> 0 OR update_referential_action <> 0"),
        ("Card belongs to a different business than its program",
            "SELECT c.Id FROM LoyaltyCards c JOIN LoyaltyPrograms p ON p.Id = c.ProgramId WHERE p.BusinessId <> c.BusinessId"),
        ("Card stamps outside 0..StampsRequired",
            "SELECT c.Id FROM LoyaltyCards c JOIN LoyaltyPrograms p ON p.Id = c.ProgramId WHERE c.CurrentStamps < 0 OR c.CurrentStamps > p.StampsRequired"),
        ("Transaction does not match its card (business, program or customer)",
            "SELECT t.Id FROM StampTransactions t JOIN LoyaltyCards c ON c.Id = t.CardId WHERE t.BusinessId <> c.BusinessId OR t.ProgramId <> c.ProgramId OR t.CustomerId <> c.CustomerId"),
        ("Transaction recorded at a branch of another business",
            "SELECT t.Id FROM StampTransactions t JOIN Branches b ON b.Id = t.BranchId WHERE b.BusinessId <> t.BusinessId"),
        ("Reversal that does not point at a reversed stamp of the same card",
            "SELECT r.Id FROM StampTransactions r LEFT JOIN StampTransactions o ON o.Id = r.ReversedTransactionId WHERE r.Type = 3 AND (o.Id IS NULL OR o.IsReversed = 0 OR o.CardId <> r.CardId)"),
        ("Stamp marked reversed without exactly one reversal",
            "SELECT o.Id FROM StampTransactions o WHERE o.IsReversed = 1 AND (SELECT COUNT(*) FROM StampTransactions r WHERE r.ReversedTransactionId = o.Id) <> 1"),
        ("Card balance differs from its latest ledger entry",
            "SELECT c.Id FROM LoyaltyCards c CROSS APPLY (SELECT TOP 1 * FROM StampTransactions t WHERE t.CardId = c.Id ORDER BY t.Id DESC) last WHERE last.StampsAfter <> c.CurrentStamps OR last.CyclesAfter <> c.CompletedCycles"),
        ("Business without exactly one active owner membership matching OwnerUserId",
            "SELECT b.Id FROM Businesses b WHERE (SELECT COUNT(*) FROM BusinessMembers m WHERE m.BusinessId = b.Id AND m.Role = 1 AND m.IsActive = 1 AND m.UserId = b.OwnerUserId) <> 1 OR (SELECT COUNT(*) FROM BusinessMembers m WHERE m.BusinessId = b.Id AND m.Role = 1) <> 1"),
        ("Staff member assigned to a branch of another business or a removed branch",
            "SELECT m.Id FROM BusinessMembers m JOIN Branches b ON b.Id = m.BranchId WHERE b.BusinessId <> m.BusinessId OR b.IsActive = 0"),
        ("Program reward threshold above the card size",
            "SELECT r.Id FROM ProgramRewards r JOIN LoyaltyPrograms p ON p.Id = r.ProgramId WHERE r.StampThreshold < 1 OR r.StampThreshold > p.StampsRequired"),
        ("Program whose final reward is not at the card size",
            "SELECT p.Id FROM LoyaltyPrograms p WHERE (SELECT MAX(StampThreshold) FROM ProgramRewards r WHERE r.ProgramId = p.Id) IS NULL OR (SELECT MAX(StampThreshold) FROM ProgramRewards r WHERE r.ProgramId = p.Id) <> p.StampsRequired"),
        ("Visit session for a staff member who was never part of the business",
            "SELECT v.Id FROM VisitSessions v WHERE NOT EXISTS (SELECT 1 FROM BusinessMembers m WHERE m.BusinessId = v.BusinessId AND m.UserId = v.StaffUserId) AND EXISTS (SELECT 1 FROM BusinessMembers m2 WHERE m2.UserId = v.StaffUserId)"),
        ("Two active refresh tokens replacing the same token",
            "SELECT ReplacedByTokenHash FROM RefreshTokens WHERE ReplacedByTokenHash IS NOT NULL GROUP BY ReplacedByTokenHash HAVING COUNT(*) > 1")
    ];

    public static async Task<List<string>> RunAsync(string connectionString)
    {
        var problems = new List<string>();
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        foreach (var (name, sql) in Checks)
        {
            await using var cmd = new SqlCommand(sql, conn);
            await using var reader = await cmd.ExecuteReaderAsync();
            var ids = new List<string>();
            while (await reader.ReadAsync()) ids.Add(Convert.ToString(reader.GetValue(0))!);
            if (ids.Count > 0) problems.Add($"{name}: {string.Join(",", ids.Take(15))}{(ids.Count > 15 ? $" (+{ids.Count - 15})" : "")}");
        }
        return problems;
    }

    public static int CheckCount => Checks.Length;
}

/// <summary>Fresh people and shops built through the public API, so each test owns its data.</summary>
public sealed class World
{
    private static int _phone = 3_000_000 + Random.Shared.Next(0, 500_000);
    private readonly IntegrityFactory _f;
    public HttpClient Http { get; }

    public World(IntegrityFactory factory)
    {
        _f = factory;
        Http = factory.CreateClient();
    }

    public static string NewPhone() => "77" + Interlocked.Increment(ref _phone).ToString("D7");

    public async Task<(string Token, int UserId, string Phone)> Person(string? name = null)
    {
        var phone = NewPhone();
        var (_, r) = await Http.Call(HttpMethod.Post, "/api/auth/otp/request", new { phoneNumber = phone });
        Assert.Equal(0, r.Code);
        var (_, v) = await Http.Call(HttpMethod.Post, "/api/auth/otp/verify", new { phoneNumber = phone, code = "123456", fullName = name ?? "Test " + phone });
        Assert.Equal(0, v.Code);
        return (v.Content.Token(), v.Content.GetProperty("user").GetProperty("id").GetInt32(), phone);
    }

    public async Task<(string Token, int UserId)> SignInExisting(string phone)
    {
        var (_, r) = await Http.Call(HttpMethod.Post, "/api/auth/otp/request", new { phoneNumber = phone });
        Assert.Equal(0, r.Code);
        var (_, v) = await Http.Call(HttpMethod.Post, "/api/auth/otp/verify", new { phoneNumber = phone, code = "123456" });
        Assert.Equal(0, v.Code);
        return (v.Content.Token(), v.Content.GetProperty("user").GetProperty("id").GetInt32());
    }

    private string? _admin, _support;
    public async Task<string> Admin() => _admin ??= await Login("admin@cardloyalty.local", "Admin@12345");
    public async Task<string> Support() => _support ??= await Login("support@cardloyalty.local", "Support@12345");

    private async Task<string> Login(string email, string password)
    {
        var (_, login) = await Http.Call(HttpMethod.Post, "/api/auth/admin/login", new { email, password });
        Assert.Equal(0, login.Code);
        return login.Content.Token();
    }

    public async Task<int> CityId()
    {
        var (_, c) = await Http.Call(HttpMethod.Get, "/api/catalog/cities");
        return c.Content[0].GetProperty("id").GetInt32();
    }

    public static object Program(string name, int stamps, int[] stages, int cooldown = 0, int perVisit = 1, int perDay = 0) => new
    {
        name,
        stampsRequired = stamps,
        stages = stages.Select(s => new { stampCount = s, title = $"Reward at {s}", description = (string?)null }).ToArray(),
        description = "test program",
        maxStampsPerVisit = perVisit,
        cooldownMinutes = cooldown,
        maxStampsPerDay = perDay
    };

    /// <summary>An approved shop with one active program, a cashier and the owner's token.</summary>
    public async Task<Shop> OpenShop(int stamps = 6, int[]? stages = null, int cooldown = 0, int perVisit = 1)
    {
        var owner = await Person("Owner");
        var (_, reg) = await Http.Call(HttpMethod.Post, "/api/businesses", new
        {
            name = "Shop " + owner.Phone, category = "cafe", cityId = await CityId(), phone = owner.Phone,
            description = "Original description", address = "Original address"
        }, owner.Token);
        Assert.Equal(0, reg.Code);
        var businessId = reg.Content.GetProperty("id").GetInt32();
        var (_, ap) = await Http.Call(HttpMethod.Post, $"/api/admin/businesses/{businessId}/approve", token: await Admin());
        Assert.Equal(0, ap.Code);

        var (_, prog) = await Http.Call(HttpMethod.Post, $"/api/businesses/{businessId}/programs",
            Program("Card", stamps, stages ?? [3, stamps], cooldown, perVisit), owner.Token);
        Assert.Equal(0, prog.Code);
        var programId = prog.Content.GetProperty("id").GetInt32();
        var (_, act) = await Http.Call(HttpMethod.Post, $"/api/programs/{programId}/status", new { status = "active" }, owner.Token);
        Assert.Equal(0, act.Code);

        var cashierPhone = NewPhone();
        var (_, staff) = await Http.Call(HttpMethod.Post, $"/api/businesses/{businessId}/staff", new { name = "Cashier", phone = cashierPhone }, owner.Token);
        Assert.Equal(0, staff.Code);
        var cashier = await SignInExisting(cashierPhone);
        var branchId = reg.Content.GetProperty("branches")[0].GetProperty("id").GetInt32();
        return new Shop(businessId, programId, branchId, owner.Token, owner.UserId, cashier.Token, cashier.UserId,
            staff.Content.GetProperty("id").GetInt32());
    }

    /// <summary>The cashier scans the customer; returns the customer's card id in the shop's first program.</summary>
    public async Task<int> Scan(Shop shop, string customerToken, string? staffToken = null)
    {
        var (_, qr) = await Http.Call(HttpMethod.Get, "/api/me/qr-token", token: customerToken);
        Assert.Equal(0, qr.Code);
        var (_, scan) = await Http.Call(HttpMethod.Post, $"/api/businesses/{shop.BusinessId}/scan",
            new { qrToken = qr.Content.GetProperty("token").GetString() }, staffToken ?? shop.CashierToken);
        Assert.Equal(0, scan.Code);
        return scan.Content.GetProperty("cards").EnumerateArray()
            .First(c => c.GetProperty("program").GetProperty("id").GetInt32() == shop.ProgramId)
            .GetProperty("card").GetProperty("id").GetInt32();
    }

    public async Task<(int Status, Envelope Body)> Stamp(int cardId, string token, int count = 1) =>
        await Http.Call(HttpMethod.Post, $"/api/cards/{cardId}/stamps", new { count }, token);

    public async Task<int> CardStamps(int cardId) =>
        await _f.Db(db => db.LoyaltyCards.Where(c => c.Id == cardId).Select(c => c.CurrentStamps).FirstAsync());
}

public sealed record Shop(int BusinessId, int ProgramId, int BranchId, string OwnerToken, int OwnerId,
    string CashierToken, int CashierId, int CashierMemberId);
