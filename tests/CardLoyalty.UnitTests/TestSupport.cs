using CardLoyalty.Application.Common.Abstractions;
using CardLoyalty.Application.Common.Options;
using CardLoyalty.Application.Common.Security;
using CardLoyalty.Domain.Entities;
using CardLoyalty.Domain.Enums;
using CardLoyalty.Domain.Exceptions;
using CardLoyalty.Infrastructure.Persistence;
using CardLoyalty.Infrastructure.Security;
using CardLoyalty.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CardLoyalty.UnitTests;

public sealed class FixedTimeProvider : TimeProvider
{
    private DateTimeOffset _now;
    public FixedTimeProvider(DateTimeOffset now) => _now = now;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now = _now.Add(by);
}

public sealed class FakeCurrentUser : ICurrentUser
{
    public int? UserId { get; set; }
    public bool IsAuthenticated => UserId is not null;
    public PlatformRole PlatformRole { get; set; }
    public string? IpAddress => "127.0.0.1";
    public string Language => "ar";
    public int RequireUserId() => UserId ?? throw new AppException(Errors.Unauthorized);
}

/// <summary>In-memory database + real services, with a demo business already set up.</summary>
public sealed class TestHarness : IDisposable
{
    public FixedTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
    public FakeCurrentUser CurrentUser { get; } = new();
    public AppDbContext Db { get; }
    public QrTokenService Qr { get; }
    public LoyaltyOptions Loyalty { get; } = new();

    public User Owner { get; private set; } = null!;
    public User Cashier { get; private set; } = null!;
    public User Customer { get; private set; } = null!;
    public Business Business { get; private set; } = null!;
    public LoyaltyProgram Program { get; private set; } = null!;

    public TestHarness()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditingInterceptor(CurrentUser, Time))
            .Options;
        Db = new AppDbContext(options);
        Qr = new QrTokenService(Options.Create(new QrOptions { Secret = new string('q', 48), LifetimeSeconds = 90 }), Time);
        Seed();
    }

    private void Seed()
    {
        var now = Time.GetUtcNow().UtcDateTime;
        var category = new Category { NameAr = "مقاهي", NameEn = "Cafes", Code = "cafe" };
        var city = new City { NameAr = "المكلا", NameEn = "Mukalla" };
        Owner = new User { FullName = "Owner", PhoneNumber = "+967770000001" };
        Cashier = new User { FullName = "Cashier", PhoneNumber = "+967770000002" };
        Customer = new User { FullName = "Customer", PhoneNumber = "+967770000003" };
        Db.AddRange(category, city, Owner, Cashier, Customer);
        Db.SaveChanges();

        Business = new Business { Name = "Cafe", Category = category, City = city, OwnerUserId = Owner.Id };
        Business.Members.Add(new BusinessMember { UserId = Owner.Id, Role = BusinessRole.Owner });
        Business.Members.Add(new BusinessMember { UserId = Cashier.Id, Role = BusinessRole.Cashier });
        Business.Branches.Add(new Branch { Name = "Main", Address = "Corniche" });
        Business.Approve(Owner.Id, now);
        Db.Businesses.Add(Business);

        Program = new LoyaltyProgram
        {
            Business = Business,
            Name = "Coffee card",
            StampsRequired = 10,
            MaxStampsPerVisit = 3,
            CooldownMinutes = 5,
            Status = ProgramStatus.Active
        };
        Program.Rewards.Add(new ProgramReward { StampThreshold = 5, Title = "Free cookie" });
        Program.Rewards.Add(new ProgramReward { StampThreshold = 10, Title = "Free coffee" });
        Db.LoyaltyPrograms.Add(Program);

        Db.BusinessSubscriptions.Add(new BusinessSubscription
        {
            Business = Business,
            Status = SubscriptionStatus.Trial,
            StartsAt = now.AddDays(-1),
            EndsAt = now.AddDays(30)
        });
        Db.SaveChanges();
    }

    public IBusinessAccessService Access =>
        new BusinessAccessService(Db, CurrentUser, Time, Options.Create(new SubscriptionOptions { Enforce = true }));

    public NotificationService Notifications =>
        new(Db, new NullPushSender(), Time, NullLogger<NotificationService>.Instance);

    public IOptions<LoyaltyOptions> LoyaltyOptions => Options.Create(Loyalty);

    public void ActAs(User user) => CurrentUser.UserId = user.Id;

    public string CustomerQr() => Qr.Issue(Customer.Id).Token;

    public void Dispose() => Db.Dispose();
}
