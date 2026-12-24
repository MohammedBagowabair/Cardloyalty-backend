using CardLoyalty.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CardLoyalty.Infrastructure.Persistence;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> b)
    {
        b.Property(x => x.FullName).HasMaxLength(100).IsRequired();
        b.Property(x => x.PhoneNumber).HasMaxLength(20).IsRequired();
        b.Property(x => x.Email).HasMaxLength(200);
        b.Property(x => x.PasswordHash).HasMaxLength(200);
        b.Property(x => x.PreferredLanguage).HasMaxLength(5).IsRequired();

        b.HasIndex(x => x.PhoneNumber).IsUnique();
        b.HasIndex(x => x.Email).IsUnique().HasFilter("[Email] IS NOT NULL");

        b.HasOne(x => x.City).WithMany().HasForeignKey(x => x.CityId);
    }
}

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.ReplacedByTokenHash).HasMaxLength(64);
        b.Property(x => x.CreatedByIp).HasMaxLength(64);
        b.Property(x => x.DeviceName).HasMaxLength(100);

        b.HasIndex(x => x.TokenHash).IsUnique();
        b.HasIndex(x => new { x.UserId, x.RevokedAt });

        b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
    }
}

internal sealed class OtpCodeConfiguration : IEntityTypeConfiguration<OtpCode>
{
    public void Configure(EntityTypeBuilder<OtpCode> b)
    {
        b.Property(x => x.PhoneNumber).HasMaxLength(20).IsRequired();
        b.Property(x => x.CodeHash).HasMaxLength(100).IsRequired();
        b.Property(x => x.RequestIp).HasMaxLength(64);
        b.HasIndex(x => new { x.PhoneNumber, x.Purpose, x.CreatedAt });
    }
}

internal sealed class DeviceTokenConfiguration : IEntityTypeConfiguration<DeviceToken>
{
    public void Configure(EntityTypeBuilder<DeviceToken> b)
    {
        b.Property(x => x.Token).HasMaxLength(500).IsRequired();
        b.HasIndex(x => x.Token).IsUnique();
        b.HasIndex(x => x.UserId);
        b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
    }
}

internal sealed class CityConfiguration : IEntityTypeConfiguration<City>
{
    public void Configure(EntityTypeBuilder<City> b)
    {
        b.Property(x => x.NameAr).HasMaxLength(100).IsRequired();
        b.Property(x => x.NameEn).HasMaxLength(100).IsRequired();
    }
}

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> b)
    {
        b.Property(x => x.NameAr).HasMaxLength(100).IsRequired();
        b.Property(x => x.NameEn).HasMaxLength(100).IsRequired();
        b.Property(x => x.Code).HasMaxLength(50).IsRequired();
        b.HasIndex(x => x.Code).IsUnique();
    }
}

internal sealed class MediaFileConfiguration : IEntityTypeConfiguration<MediaFile>
{
    public void Configure(EntityTypeBuilder<MediaFile> b)
    {
        b.Property(x => x.OriginalName).HasMaxLength(255).IsRequired();
        b.Property(x => x.StoragePath).HasMaxLength(300).IsRequired();
        b.Property(x => x.ContentType).HasMaxLength(100).IsRequired();
        b.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
    }
}

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Body).HasMaxLength(1000).IsRequired();
        b.Property(x => x.DataJson).HasMaxLength(1000);
        b.HasIndex(x => new { x.UserId, x.IsRead, x.CreatedAt });
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
    }
}

internal sealed class SupportTicketConfiguration : IEntityTypeConfiguration<SupportTicket>
{
    public void Configure(EntityTypeBuilder<SupportTicket> b)
    {
        b.Property(x => x.Subject).HasMaxLength(150).IsRequired();
        b.HasIndex(x => new { x.RequesterUserId, x.UpdatedAt });
        b.HasIndex(x => new { x.Status, x.UpdatedAt });
        b.HasOne(x => x.Requester).WithMany().HasForeignKey(x => x.RequesterUserId);
        b.HasOne<Business>().WithMany().HasForeignKey(x => x.BusinessId);
        b.HasMany(x => x.Messages).WithOne().HasForeignKey(x => x.TicketId);
    }
}

internal sealed class SupportTicketMessageConfiguration : IEntityTypeConfiguration<SupportTicketMessage>
{
    public void Configure(EntityTypeBuilder<SupportTicketMessage> b)
    {
        b.Property(x => x.Body).HasMaxLength(2000).IsRequired();
        b.HasIndex(x => new { x.TicketId, x.CreatedAt });
        b.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorUserId);
    }
}

internal sealed class BusinessConfiguration : IEntityTypeConfiguration<Business>
{
    public void Configure(EntityTypeBuilder<Business> b)
    {
        b.Property(x => x.Name).HasMaxLength(120).IsRequired();
        b.Property(x => x.Description).HasMaxLength(1000);
        b.Property(x => x.Address).HasMaxLength(300);
        b.Property(x => x.PhoneNumber).HasMaxLength(30);
        b.Property(x => x.StatusReason).HasMaxLength(500);

        b.HasIndex(x => x.Status);
        b.HasIndex(x => new { x.CityId, x.CategoryId, x.Status });
        b.HasIndex(x => x.OwnerUserId);

        b.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId);
        b.HasOne(x => x.City).WithMany().HasForeignKey(x => x.CityId);
        b.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerUserId);
        b.HasOne(x => x.LogoFile).WithMany().HasForeignKey(x => x.LogoFileId);
        b.HasOne(x => x.CoverFile).WithMany().HasForeignKey(x => x.CoverFileId);
    }
}

internal sealed class BusinessMemberConfiguration : IEntityTypeConfiguration<BusinessMember>
{
    public void Configure(EntityTypeBuilder<BusinessMember> b)
    {
        b.HasIndex(x => new { x.BusinessId, x.UserId }).IsUnique();
        b.HasIndex(x => x.UserId);
        b.HasOne(x => x.Business).WithMany(x => x.Members).HasForeignKey(x => x.BusinessId);
        b.HasOne(x => x.User).WithMany(x => x.Memberships).HasForeignKey(x => x.UserId);
        b.HasOne(x => x.Branch).WithMany().HasForeignKey(x => x.BranchId);
    }
}

internal sealed class BranchConfiguration : IEntityTypeConfiguration<Branch>
{
    public void Configure(EntityTypeBuilder<Branch> b)
    {
        b.Property(x => x.Name).HasMaxLength(120).IsRequired();
        b.Property(x => x.Address).HasMaxLength(300).IsRequired();
        b.HasIndex(x => new { x.BusinessId, x.IsActive });
        b.HasOne(x => x.Business).WithMany(x => x.Branches).HasForeignKey(x => x.BusinessId);
    }
}

internal sealed class VisitSessionConfiguration : IEntityTypeConfiguration<VisitSession>
{
    public void Configure(EntityTypeBuilder<VisitSession> b)
    {
        b.Property(x => x.QrNonce).HasMaxLength(64).IsRequired();
        // The anti-replay guarantee: one customer QR opens at most one visit per business.
        b.HasIndex(x => new { x.BusinessId, x.QrNonce }).IsUnique();
        b.HasIndex(x => new { x.BusinessId, x.StaffUserId, x.CustomerId, x.ExpiresAt });
        b.HasOne<Business>().WithMany().HasForeignKey(x => x.BusinessId);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.StaffUserId);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.CustomerId);
    }
}

internal sealed class SubscriptionPlanConfiguration : IEntityTypeConfiguration<SubscriptionPlan>
{
    public void Configure(EntityTypeBuilder<SubscriptionPlan> b)
    {
        b.Property(x => x.NameAr).HasMaxLength(100).IsRequired();
        b.Property(x => x.NameEn).HasMaxLength(100).IsRequired();
        b.Property(x => x.PriceYer).HasPrecision(18, 2);
    }
}

internal sealed class BusinessSubscriptionConfiguration : IEntityTypeConfiguration<BusinessSubscription>
{
    public void Configure(EntityTypeBuilder<BusinessSubscription> b)
    {
        b.Property(x => x.AmountPaidYer).HasPrecision(18, 2);
        b.Property(x => x.PaymentReference).HasMaxLength(100);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.HasIndex(x => new { x.BusinessId, x.EndsAt });
        b.HasOne(x => x.Business).WithMany(x => x.Subscriptions).HasForeignKey(x => x.BusinessId);
        b.HasOne(x => x.Plan).WithMany().HasForeignKey(x => x.PlanId);
    }
}

internal sealed class LoyaltyProgramConfiguration : IEntityTypeConfiguration<LoyaltyProgram>
{
    public void Configure(EntityTypeBuilder<LoyaltyProgram> b)
    {
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.Property(x => x.Description).HasMaxLength(500);
        b.Ignore(x => x.IsActive);
        b.HasIndex(x => new { x.BusinessId, x.Status });
        b.HasOne(x => x.Business).WithMany(x => x.Programs).HasForeignKey(x => x.BusinessId);
    }
}

internal sealed class ProgramRewardConfiguration : IEntityTypeConfiguration<ProgramReward>
{
    public void Configure(EntityTypeBuilder<ProgramReward> b)
    {
        b.Property(x => x.Title).HasMaxLength(100).IsRequired();
        b.Property(x => x.Description).HasMaxLength(300);
        b.HasIndex(x => new { x.ProgramId, x.StampThreshold }).IsUnique();
        b.HasOne(x => x.Program).WithMany(x => x.Rewards).HasForeignKey(x => x.ProgramId);
    }
}

internal sealed class LoyaltyCardConfiguration : IEntityTypeConfiguration<LoyaltyCard>
{
    public void Configure(EntityTypeBuilder<LoyaltyCard> b)
    {
        b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
        b.Property(x => x.RedeemedStagesCsv).HasMaxLength(200).IsRequired();
        b.Ignore(x => x.RedeemedStages);

        b.HasIndex(x => new { x.ProgramId, x.CustomerId }).IsUnique();
        b.HasIndex(x => new { x.CustomerId, x.LastStampAt });
        b.HasIndex(x => new { x.BusinessId, x.LastStampAt });

        b.HasOne(x => x.Program).WithMany().HasForeignKey(x => x.ProgramId);
        b.HasOne(x => x.Business).WithMany().HasForeignKey(x => x.BusinessId);
        b.HasOne(x => x.Customer).WithMany(x => x.Cards).HasForeignKey(x => x.CustomerId);
    }
}

internal sealed class StampTransactionConfiguration : IEntityTypeConfiguration<StampTransaction>
{
    public void Configure(EntityTypeBuilder<StampTransaction> b)
    {
        b.Property(x => x.RewardTitle).HasMaxLength(100);
        b.Property(x => x.Note).HasMaxLength(200);

        b.HasIndex(x => new { x.CardId, x.CreatedAt });
        b.HasIndex(x => new { x.BusinessId, x.CreatedAt });
        b.HasIndex(x => new { x.CustomerId, x.CreatedAt });
        b.HasIndex(x => new { x.PerformedByUserId, x.CreatedAt });

        b.HasOne(x => x.Card).WithMany().HasForeignKey(x => x.CardId);
        b.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId);
        b.HasOne(x => x.PerformedBy).WithMany().HasForeignKey(x => x.PerformedByUserId);
        b.HasOne<Business>().WithMany().HasForeignKey(x => x.BusinessId);
        b.HasOne<LoyaltyProgram>().WithMany().HasForeignKey(x => x.ProgramId);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId);
        b.HasOne<StampTransaction>().WithMany().HasForeignKey(x => x.ReversedTransactionId);
    }
}

internal sealed class AdminAuditEntryConfiguration : IEntityTypeConfiguration<AdminAuditEntry>
{
    public void Configure(EntityTypeBuilder<AdminAuditEntry> b)
    {
        b.Property(x => x.Action).HasMaxLength(80).IsRequired();
        b.Property(x => x.Details).HasMaxLength(4000).IsRequired();
        b.Property(x => x.IpAddress).HasMaxLength(64);
        b.HasIndex(x => x.CreatedAt);
        b.HasIndex(x => new { x.Action, x.CreatedAt });
        b.HasOne(x => x.Actor).WithMany().HasForeignKey(x => x.ActorUserId);
    }
}
