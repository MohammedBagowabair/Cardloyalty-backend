using CardLoyalty.Application.Common.Abstractions;
using CardLoyalty.Domain.Entities;
using CardLoyalty.Domain.Enums;
using CardLoyalty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CardLoyalty.Infrastructure.Seeding;

/// <summary>
/// Development data for testing every screen without SMS, push or hosting: a support account, seven
/// businesses (five active, one pending, one suspended), staff, eleven customers and two weeks of stamps
/// and rewards, including a few the fraud flags pick up. Accounts are listed in docs/TEST_ACCOUNTS.md.
/// Deterministic (fixed random seed) and only run on an empty database.
/// </summary>
internal sealed class DemoDataSeeder
{
    private readonly AppDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly DateTime _now;
    private readonly Random _random = new(42);
    private readonly List<(StampTransaction Reversal, StampTransaction Original)> _reversals = new();

    public DemoDataSeeder(AppDbContext db, IPasswordHasher hasher, DateTime nowUtc)
    {
        _db = db;
        _hasher = hasher;
        _now = nowUtc;
    }

    private sealed record Shop(Business Business, LoyaltyProgram Program, List<User> Staff, List<Branch> Branches);

    public async Task SeedAsync(CancellationToken ct)
    {
        var categories = await _db.Categories.ToDictionaryAsync(c => c.Code, ct);
        var mukalla = await _db.Cities.OrderBy(c => c.SortOrder).FirstAsync(ct);
        var admin = await _db.Users.FirstOrDefaultAsync(u => u.PlatformRole == PlatformRole.Admin, ct);
        var adminId = admin?.Id ?? 0;

        // ── Platform support account (email login and phone login) ──────────
        var support = await UserAsync("+967770000009", "دعم المنصة", ct);
        support.Email = "support@cardloyalty.local";
        support.PasswordHash = _hasher.Hash("Support@12345");
        support.PlatformRole = PlatformRole.Support;

        // ── Businesses ─────────────────────────────────────────────────────
        var shops = new List<Shop>
        {
            await ShopAsync("مقهى الكورنيش", "قهوة مختصة على البحر", categories["cafe"], mukalla.Id,
                ("+967770000001", "سالم باوزير"), [("+967770000002", "أحمد الكاشير"), ("+967770000004", "خالد الكاشير")],
                ["الكورنيش", "فوة"], "بطاقة القهوة", 10, [(5, "كوكيز مجاناً"), (10, "قهوة مجانية")], 3, 1, ct),
            await ShopAsync("عصائر الريان", "عصائر طازجة وحلويات", categories["juiceDessert"], mukalla.Id,
                ("+967770000011", "عمر الريان"), [("+967770000012", "يوسف الكاشير")],
                ["الشرج"], "بطاقة العصير", 8, [(4, "إضافة آيس كريم"), (8, "عصير كبير مجاناً")], 2, 30, ct),
            await ShopAsync("برجر البحر", "برجر ووجبات سريعة", categories["fastFood"], mukalla.Id,
                ("+967770000021", "فهد البحري"), [("+967770000022", "ماجد الكاشير")],
                ["المكلا القديمة"], "بطاقة البرجر", 6, [(6, "وجبة برجر مجانية")], 1, 60, ct),
            await ShopAsync("صالون الأناقة", "حلاقة وعناية للرجال", categories["barberSalon"], mukalla.Id,
                ("+967770000031", "ناصر الحلاق"), [],
                ["الديس"], "بطاقة الحلاقة", 5, [(5, "حلاقة مجانية")], 1, 120, ct),
            await ShopAsync("مغسلة النظافة", "غسيل سيارات بالبخار", categories["carService"], mukalla.Id,
                ("+967770000041", "علي النظيف"), [("+967770000042", "سعيد العامل")],
                ["خلف"], "بطاقة الغسيل", 10, [(5, "تلميع مجاني"), (10, "غسلة كاملة مجاناً")], 4, 30, ct),
        };

        // A draft program to try activating, and a paused one.
        var cafe = shops[0];
        var cake = new LoyaltyProgram
        {
            Business = cafe.Business, Name = "بطاقة الكيك", Description = "6 قطع كيك = قطعة مجانية",
            StampsRequired = 6, MaxStampsPerVisit = 1, CooldownMinutes = 30, Status = ProgramStatus.Draft
        };
        cake.Rewards.Add(new ProgramReward { StampThreshold = 6, Title = "قطعة كيك مجانية" });
        _db.LoyaltyPrograms.Add(cake);

        var pending = await ShopAsync("حلويات السعادة", "حلويات شرقية", categories["juiceDessert"], mukalla.Id,
            ("+967770000051", "مريم السعيدة"), [], ["فوة"], "بطاقة الحلا", 8, [(8, "علبة حلا مجانية")], 1, 30, ct,
            approve: false);
        var suspended = await ShopAsync("كافيه القمر", "كافيه ليلي", categories["cafe"], mukalla.Id,
            ("+967770000061", "هاني القمري"), [], ["الشرج"], "بطاقة القمر", 10, [(10, "مشروب مجاني")], 2, 30, ct);
        suspended.Business.Suspend(adminId, "لم يتم دفع الاشتراك", _now);

        await _db.SaveChangesAsync(ct);

        // ── Customers ──────────────────────────────────────────────────────
        string[] names =
        [
            "عميل تجريبي", "محمد باعباد", "فاطمة الكثيري", "عبدالله بن طالب", "نورة الجابري", "سامي باحميد",
            "ليلى العمودي", "حسن بارشيد", "رنا الحضرمي", "طارق بازرعة", "هدى باسلامة"
        ];
        var customers = new List<User>();
        for (var i = 0; i < names.Length; i++)
            customers.Add(await UserAsync(i == 0 ? "+967770000003" : $"+9677701001{i:00}", names[i], ct));
        await _db.SaveChangesAsync(ct);

        // ── Two weeks of visits ────────────────────────────────────────────
        var active = shops.ToList();
        // Customers 1-7 visit at random; 8-10 are kept for the fraud examples below.
        foreach (var customer in customers.Skip(1).Take(7))
            foreach (var shop in active.Where(_ => _random.NextDouble() < 0.6))
                Visits(shop, customer, visits: _random.Next(2, 9), lastVisitDaysAgo: _random.Next(0, 7));

        // The main test customer: a few stamps at the cafe (well past the cooldown) and a juice card ready
        // for its first reward, so both "stamp" and "redeem" can be tried straight away.
        Visits(cafe, customers[0], visits: 1, fixedCount: 3, lastVisitDaysAgo: 2);
        Visits(shops[1], customers[0], visits: 2, fixedCount: 2, lastVisitDaysAgo: 1, redeemMiddle: false);

        // Fraud examples for the admin transactions screen.
        Visits(shops[4], customers[8], visits: 1, fixedCount: 4, lastVisitDaysAgo: 1);            // large visit
        FrequentVisits(shops[1], customers[9], perDay: 3, daysAgo: 1);                             // frequent visits
        ReversedStamp(shops[2], customers[10], daysAgo: 3);                                         // undone stamp

        // In-app inbox for the main customer.
        _db.Notifications.AddRange(
            new Notification { UserId = customers[0].Id, Type = NotificationType.StampEarned, Title = "ختم جديد",
                Body = "حصلت على 3 أختام في مقهى الكورنيش", CreatedAt = _now.AddDays(-2) },
            new Notification { UserId = customers[0].Id, Type = NotificationType.RewardUnlocked, Title = "مكافأة جاهزة",
                Body = "إضافة آيس كريم في عصائر الريان بانتظارك", CreatedAt = _now.AddDays(-1) });

        // A pending business also needs its trial ending for the "ending soon" list.
        _db.BusinessSubscriptions.Add(new BusinessSubscription
        {
            Business = pending.Business, Status = SubscriptionStatus.Trial, StartsAt = _now, EndsAt = _now.AddDays(5),
            Notes = "Demo data"
        });

        await _db.SaveChangesAsync(ct);

        foreach (var (reversal, original) in _reversals)
            reversal.ReversedTransactionId = original.Id;
        await _db.SaveChangesAsync(ct);
    }

    private async Task<Shop> ShopAsync(string name, string description, Category category, int cityId,
        (string Phone, string Name) owner, (string Phone, string Name)[] cashiers, string[] branches,
        string programName, int stamps, (int At, string Title)[] stages, int perVisit, int cooldown,
        CancellationToken ct, bool approve = true)
    {
        var ownerUser = await UserAsync(owner.Phone, owner.Name, ct);
        var business = new Business
        {
            Name = name, Description = description, CategoryId = category.Id, Category = category, CityId = cityId,
            Address = $"المكلا - {branches[0]}", PhoneNumber = owner.Phone, OwnerUserId = ownerUser.Id
        };
        var branchList = branches.Select(b => new Branch { Name = $"{name} - {b}", Address = $"المكلا - {b}" }).ToList();
        foreach (var b in branchList) business.Branches.Add(b);
        business.Members.Add(new BusinessMember { UserId = ownerUser.Id, Role = BusinessRole.Owner });
        var staff = new List<User> { ownerUser };
        foreach (var c in cashiers)
        {
            var user = await UserAsync(c.Phone, c.Name, ct);
            business.Members.Add(new BusinessMember { UserId = user.Id, Role = BusinessRole.Cashier });
            staff.Add(user);
        }
        if (approve)
            business.Approve(ownerUser.Id, _now.AddDays(-20));

        var program = new LoyaltyProgram
        {
            Business = business, Name = programName, Description = $"اجمع {stamps} أختام",
            StampsRequired = stamps, MaxStampsPerVisit = perVisit, CooldownMinutes = cooldown,
            Status = approve ? ProgramStatus.Active : ProgramStatus.Draft
        };
        foreach (var (at, title) in stages)
            program.Rewards.Add(new ProgramReward { StampThreshold = at, Title = title });

        _db.Businesses.Add(business);
        _db.LoyaltyPrograms.Add(program);
        if (approve)
            _db.BusinessSubscriptions.Add(new BusinessSubscription
            {
                Business = business, Status = SubscriptionStatus.Trial, StartsAt = _now.AddDays(-20),
                EndsAt = _now.AddDays(345), Notes = "Demo data"
            });
        await _db.SaveChangesAsync(ct);
        return new Shop(business, program, staff, branchList);
    }

    private async Task<User> UserAsync(string phone, string name, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.PhoneNumber == phone, ct);
        if (user is null)
        {
            user = new User { PhoneNumber = phone, FullName = name, PhoneVerifiedAt = _now };
            _db.Users.Add(user);
            await _db.SaveChangesAsync(ct);
        }
        else if (string.IsNullOrWhiteSpace(user.FullName))
        {
            user.FullName = name;
        }
        return user;
    }

    private LoyaltyCard Card(Shop shop, User customer, DateTime createdAt)
    {
        var card = _db.LoyaltyCards.Local.FirstOrDefault(c => c.ProgramId == shop.Program.Id && c.CustomerId == customer.Id);
        if (card is not null) return card;
        card = new LoyaltyCard
        {
            ProgramId = shop.Program.Id, BusinessId = shop.Business.Id, CustomerId = customer.Id, CreatedAt = createdAt
        };
        _db.LoyaltyCards.Add(card);
        return card;
    }

    /// <summary>Visits spread over the last two weeks, oldest first; rewards are handed over as they are reached.</summary>
    private void Visits(Shop shop, User customer, int visits, int? fixedCount = null, int lastVisitDaysAgo = 0,
        bool redeemMiddle = true)
    {
        var start = _now.AddDays(-14).AddHours(_random.Next(0, 12));
        var end = _now.AddDays(-lastVisitDaysAgo).AddHours(-2);
        var step = visits <= 1 ? TimeSpan.Zero : (end - start) / (visits - 1);
        var card = Card(shop, customer, start.AddMinutes(-5));
        for (var i = 0; i < visits; i++)
        {
            var at = visits <= 1 ? end : start + step * i;
            if (card.IsFull(shop.Program))
                Redeem(shop, card, shop.Program.StampsRequired, at.AddMinutes(-1));
            var count = Math.Min(fixedCount ?? _random.Next(1, shop.Program.MaxStampsPerVisit + 1),
                shop.Program.MaxStampsPerVisit);
            var (added, reached) = card.AddStamps(count, shop.Program, at);
            Record(shop, card, StampTransactionType.Stamp, added, at);
            foreach (var stage in reached.Where(r => r.StampThreshold < shop.Program.StampsRequired))
                if (redeemMiddle && _random.NextDouble() < 0.7)
                    Redeem(shop, card, stage.StampThreshold, at.AddMinutes(1));
        }
    }

    private void FrequentVisits(Shop shop, User customer, int perDay, int daysAgo)
    {
        var card = Card(shop, customer, _now.AddDays(-daysAgo - 1));
        var day = _now.Date.AddDays(-daysAgo).AddHours(6); // 09:00 Yemen time
        for (var i = 0; i < perDay; i++)
        {
            var at = day.AddMinutes((shop.Program.CooldownMinutes + 5) * i);
            if (card.IsFull(shop.Program)) Redeem(shop, card, shop.Program.StampsRequired, at.AddMinutes(-1));
            var (added, _) = card.AddStamps(1, shop.Program, at);
            Record(shop, card, StampTransactionType.Stamp, added, at);
        }
    }

    private void ReversedStamp(Shop shop, User customer, int daysAgo)
    {
        var at = _now.AddDays(-daysAgo);
        var card = Card(shop, customer, at.AddDays(-1));
        if (card.IsFull(shop.Program)) Redeem(shop, card, shop.Program.StampsRequired, at.AddMinutes(-1));
        var (added, _) = card.AddStamps(1, shop.Program, at);
        var stamp = Record(shop, card, StampTransactionType.Stamp, added, at);
        card.UndoStamps(added);
        stamp.IsReversed = true;
        var reversal = Record(shop, card, StampTransactionType.Reversal, added, at.AddMinutes(2));
        _reversals.Add((reversal, stamp));
    }

    private void Redeem(Shop shop, LoyaltyCard card, int stage, DateTime at)
    {
        var reward = card.Redeem(stage, shop.Program);
        var tx = Record(shop, card, StampTransactionType.Redemption, 0, at);
        tx.StageStampCount = stage;
        tx.RewardTitle = reward.Title;
    }

    private StampTransaction Record(Shop shop, LoyaltyCard card, StampTransactionType type, int count, DateTime at)
    {
        var tx = new StampTransaction
        {
            Card = card, BusinessId = shop.Business.Id, ProgramId = shop.Program.Id, CustomerId = card.CustomerId,
            PerformedByUserId = shop.Staff[_random.Next(shop.Staff.Count)].Id,
            BranchId = shop.Branches[_random.Next(shop.Branches.Count)].Id,
            Type = type, Count = count, StampsAfter = card.CurrentStamps, CyclesAfter = card.CompletedCycles,
            CreatedAt = at
        };
        _db.StampTransactions.Add(tx);
        return tx;
    }
}
