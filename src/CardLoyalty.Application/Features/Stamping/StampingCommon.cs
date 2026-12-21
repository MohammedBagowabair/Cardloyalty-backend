using CardLoyalty.Application.Common.Options;
using CardLoyalty.Domain.Common;

namespace CardLoyalty.Application.Features.Stamping;

public sealed record CustomerInfoDto(int Id, string FullName, string MaskedPhoneNumber);

public sealed record UnlockedRewardDto(int RewardId, string Title, int StampThreshold, int CycleNumber, DateTime? ExpiresAt);

public sealed record StampResultDto(
    int TransactionId,
    bool WasReplay,
    CustomerInfoDto Customer,
    int CardId,
    int ProgramId,
    string ProgramName,
    int StampsAdded,
    int CurrentStamps,
    int StampsRequired,
    int CompletedCycles,
    IReadOnlyList<UnlockedRewardDto> UnlockedRewards);

public static class LocalClock
{
    /// <summary>UTC instant of the most recent local midnight for the configured offset.</summary>
    public static DateTime StartOfLocalDayUtc(DateTime nowUtc, int utcOffsetHours)
    {
        var offset = TimeSpan.FromHours(utcOffsetHours);
        var local = nowUtc + offset;
        return DateTime.SpecifyKind(local.Date - offset, DateTimeKind.Utc);
    }

    public static DateOnly LocalDate(DateTime utc, int utcOffsetHours) =>
        DateOnly.FromDateTime(utc + TimeSpan.FromHours(utcOffsetHours));
}

/// <summary>Anti-fraud rules shared by the scan preview and the actual stamp command.</summary>
public static class StampRules
{
    public sealed record Verdict(bool Allowed, AppError? Error, DateTime? NextAllowedAt, int RemainingToday);

    public static Verdict Evaluate(LoyaltyProgram program, LoyaltyCard? card, int stampsToday, int quantity, DateTime nowUtc,
        int utcOffsetHours)
    {
        var remainingToday = program.MaxStampsPerDay == 0 ? int.MaxValue : Math.Max(0, program.MaxStampsPerDay - stampsToday);

        if (card?.LastStampAt is { } last && program.MinMinutesBetweenStamps > 0)
        {
            var next = last.AddMinutes(program.MinMinutesBetweenStamps);
            if (next > nowUtc)
                return new Verdict(false, Errors.StampCooldown, next, remainingToday);
        }

        if (program.MaxStampsPerDay > 0 && stampsToday + quantity > program.MaxStampsPerDay)
        {
            var tomorrow = LocalClock.StartOfLocalDayUtc(nowUtc, utcOffsetHours).AddDays(1);
            return new Verdict(false, Errors.DailyStampLimit, tomorrow, remainingToday);
        }

        return new Verdict(true, null, null, remainingToday);
    }
}

internal static class StampQueries
{
    public static async Task<int> StampsTodayAsync(IAppDbContext db, int cardId, DateTime nowUtc, LoyaltyOptions options,
        CancellationToken ct)
    {
        var dayStart = LocalClock.StartOfLocalDayUtc(nowUtc, options.UtcOffsetHours);
        return await db.StampTransactions
            .Where(t => t.CardId == cardId && t.Type == StampTransactionType.Earn && !t.IsRevoked && t.CreatedAt >= dayStart)
            .SumAsync(t => (int?)t.Quantity, ct) ?? 0;
    }

    public static CustomerInfoDto ToCustomerInfo(User u) => new(u.Id, u.FullName, PhoneNumber.Mask(u.PhoneNumber));

    /// <summary>Creates CustomerReward rows for every stage crossed and queues notifications.</summary>
    public static List<CustomerReward> CreateRewards(IAppDbContext db, INotificationService notifications,
        LoyaltyCard card, LoyaltyProgram program, StampTransaction tx, IReadOnlyList<UnlockedStage> unlocked,
        string businessName, DateTime nowUtc)
    {
        var rewards = new List<CustomerReward>();
        foreach (var stage in unlocked)
        {
            var reward = new CustomerReward
            {
                Card = card,
                ProgramRewardId = stage.Reward.Id,
                BusinessId = card.BusinessId,
                CustomerId = card.CustomerId,
                SourceTransaction = tx,
                Title = stage.Reward.Title,
                StampThreshold = stage.Reward.StampThreshold,
                CycleNumber = stage.CycleNumber,
                UnlockedAt = nowUtc,
                ExpiresAt = program.RewardValidityDays is { } days ? nowUtc.AddDays(days) : null
            };
            db.CustomerRewards.Add(reward);
            rewards.Add(reward);

            notifications.Add(card.CustomerId, NotificationType.RewardUnlocked,
                "🎁 مكافأة جديدة!",
                $"حصلت على \"{stage.Reward.Title}\" من {businessName}. اعرض رمزك للكاشير لاستلامها.",
                new { businessId = card.BusinessId, programId = card.ProgramId });
        }
        return rewards;
    }
}
