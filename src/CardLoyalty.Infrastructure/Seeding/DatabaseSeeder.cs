using CardLoyalty.Application.Common.Abstractions;
using CardLoyalty.Application.Common.Options;
using CardLoyalty.Domain.Common;
using CardLoyalty.Domain.Entities;
using CardLoyalty.Domain.Enums;
using CardLoyalty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Infrastructure.Seeding;

public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    public AdminSeed Admin { get; set; } = new();
    /// <summary>Development only: creates a demo business, cashier and customer.</summary>
    public bool DemoData { get; set; }

    public sealed class AdminSeed
    {
        public string FullName { get; set; } = "Platform Admin";
        public string Email { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string PhoneNumber { get; set; } = string.Empty;
    }
}

public interface IDatabaseSeeder
{
    Task SeedAsync(CancellationToken ct = default);
}

/// <summary>Idempotent: safe to run on every start.</summary>
public sealed class DatabaseSeeder : IDatabaseSeeder
{
    private readonly AppDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly IHostEnvironment _env;
    private readonly TimeProvider _time;
    private readonly SeedOptions _options;
    private readonly SubscriptionOptions _subscriptions;
    private readonly ILogger<DatabaseSeeder> _logger;

    public DatabaseSeeder(AppDbContext db, IPasswordHasher hasher, IHostEnvironment env, TimeProvider time,
        IOptions<SeedOptions> options, IOptions<SubscriptionOptions> subscriptions, ILogger<DatabaseSeeder> logger)
    {
        _db = db;
        _hasher = hasher;
        _env = env;
        _time = time;
        _options = options.Value;
        _subscriptions = subscriptions.Value;
        _logger = logger;
    }

    public async Task SeedAsync(CancellationToken ct = default)
    {
        await SeedCategoriesAsync(ct);
        await SeedCitiesAsync(ct);
        await SeedPlansAsync(ct);
        await SeedAdminAsync(ct);

        if (_env.IsDevelopment() && _options.DemoData)
            await SeedDemoAsync(ct);
    }

    private async Task SeedCategoriesAsync(CancellationToken ct)
    {
        if (await _db.Categories.AnyAsync(ct))
            return;

        _db.Categories.AddRange(
            new Category { NameAr = "مقاهي وكافيهات", NameEn = "Cafes & coffee shops", Code = "cafe", SortOrder = 1 },
            new Category { NameAr = "عصائر وحلويات", NameEn = "Juice & desserts", Code = "juiceDessert", SortOrder = 2 },
            new Category { NameAr = "وجبات سريعة", NameEn = "Fast food", Code = "fastFood", SortOrder = 3 },
            new Category { NameAr = "صالونات وحلاقة", NameEn = "Barbershops & salons", Code = "barberSalon", SortOrder = 4 },
            new Category { NameAr = "مغاسل سيارات وملابس", NameEn = "Car washes & laundries", Code = "carService", SortOrder = 5 });
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Seeded categories");
    }

    private async Task SeedCitiesAsync(CancellationToken ct)
    {
        if (await _db.Cities.AnyAsync(ct))
            return;

        // Pilot city is active; the rest are ready to switch on from the admin panel.
        _db.Cities.AddRange(
            new City { NameAr = "المكلا", NameEn = "Mukalla", SortOrder = 1, IsActive = true },
            new City { NameAr = "الشحر", NameEn = "Al Shihr", SortOrder = 2, IsActive = false },
            new City { NameAr = "سيئون", NameEn = "Seiyun", SortOrder = 3, IsActive = false },
            new City { NameAr = "عدن", NameEn = "Aden", SortOrder = 4, IsActive = false },
            new City { NameAr = "صنعاء", NameEn = "Sana'a", SortOrder = 5, IsActive = false },
            new City { NameAr = "تعز", NameEn = "Taiz", SortOrder = 6, IsActive = false });
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Seeded cities");
    }

    private async Task SeedPlansAsync(CancellationToken ct)
    {
        if (await _db.SubscriptionPlans.AnyAsync(ct))
            return;

        // Placeholder prices — edit from the admin panel before launch.
        _db.SubscriptionPlans.AddRange(
            new SubscriptionPlan { NameAr = "الباقة الأساسية", NameEn = "Basic", PriceYer = 0, DurationDays = 30, MaxPrograms = 2, MaxStaff = 3, SortOrder = 1 },
            new SubscriptionPlan { NameAr = "الباقة الاحترافية", NameEn = "Pro", PriceYer = 0, DurationDays = 30, MaxPrograms = 5, MaxStaff = 10, SortOrder = 2 });
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Seeded subscription plans (prices are placeholders)");
    }

    private async Task SeedAdminAsync(CancellationToken ct)
    {
        var a = _options.Admin;
        if (string.IsNullOrWhiteSpace(a.Email) || string.IsNullOrWhiteSpace(a.Password))
            return;

        if (a.Password.Length < 10)
        {
            _logger.LogWarning("Seed:Admin:Password is shorter than 10 characters — admin not seeded.");
            return;
        }

        var email = a.Email.Trim().ToLowerInvariant();
        if (await _db.Users.AnyAsync(u => u.Email == email, ct))
            return;

        if (!PhoneNumber.TryNormalize(a.PhoneNumber, out var phone))
        {
            _logger.LogWarning("Seed:Admin:PhoneNumber is missing or invalid — admin not seeded.");
            return;
        }

        var user = await _db.Users.FirstOrDefaultAsync(u => u.PhoneNumber == phone, ct);
        if (user is null)
        {
            user = new User { PhoneNumber = phone, FullName = a.FullName };
            _db.Users.Add(user);
        }

        user.Email = email;
        user.PasswordHash = _hasher.Hash(a.Password);
        user.PlatformRole = PlatformRole.Admin;
        user.IsActive = true;
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Seeded platform admin {Email}", email);
    }

    private async Task SeedDemoAsync(CancellationToken ct)
    {
        if (await _db.Businesses.AnyAsync(ct))
            return;

        var now = _time.GetUtcNow().UtcDateTime;
        var owner = await GetOrCreateUserAsync("+967770000001", "مالك تجريبي", ct);
        var cashier = await GetOrCreateUserAsync("+967770000002", "كاشير تجريبي", ct);
        await GetOrCreateUserAsync("+967770000003", "عميل تجريبي", ct);

        var category = await _db.Categories.OrderBy(c => c.SortOrder).FirstAsync(ct);
        var city = await _db.Cities.OrderBy(c => c.SortOrder).FirstAsync(ct);

        var business = new Business
        {
            Name = "مقهى الكورنيش",
            Description = "مقهى تجريبي لاختبار التطبيق",
            CategoryId = category.Id,
            CityId = city.Id,
            Address = "المكلا - الكورنيش",
            OwnerUserId = owner.Id
        };
        business.Members.Add(new BusinessMember { UserId = owner.Id, Role = BusinessRole.Owner });
        business.Members.Add(new BusinessMember { UserId = cashier.Id, Role = BusinessRole.Cashier });
        business.Branches.Add(new Branch { Name = "مقهى الكورنيش", Address = "المكلا - الكورنيش" });
        business.PhoneNumber = "+967770000001";
        business.Approve(owner.Id, now);

        var program = new LoyaltyProgram
        {
            Business = business,
            Name = "بطاقة القهوة",
            Description = "اجمع 10 أختام واحصل على قهوة مجانية",
            StampsRequired = 10,
            MaxStampsPerVisit = 3,
            CooldownMinutes = 1,
            Status = ProgramStatus.Active
        };
        program.Rewards.Add(new ProgramReward { StampThreshold = 5, Title = "كوكيز مجاناً" });
        program.Rewards.Add(new ProgramReward { StampThreshold = 10, Title = "قهوة مجانية" });

        _db.Businesses.Add(business);
        _db.LoyaltyPrograms.Add(program);
        _db.BusinessSubscriptions.Add(new BusinessSubscription
        {
            Business = business,
            Status = SubscriptionStatus.Trial,
            StartsAt = now,
            EndsAt = now.AddDays(Math.Max(_subscriptions.TrialDays, 365)),
            Notes = "Demo data"
        });

        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Seeded demo business (owner +967770000001, cashier +967770000002, customer +967770000003)");
    }

    private async Task<User> GetOrCreateUserAsync(string phone, string name, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.PhoneNumber == phone, ct);
        if (user is not null)
            return user;
        user = new User { PhoneNumber = phone, FullName = name };
        _db.Users.Add(user);
        await _db.SaveChangesAsync(ct);
        return user;
    }
}
