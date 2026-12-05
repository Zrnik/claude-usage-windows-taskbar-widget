namespace ClaudeUsageWidget.Mobile;

public sealed record MobileUsageSnapshot(IReadOnlyList<MobileAccount> Accounts, MobileTogglUsage? Toggl);

public sealed record MobileTogglUsage(double EarnedCzk, double TargetCzk, DateTimeOffset MonthStart,
    IReadOnlyList<MobileDayEarnings> DailyBreakdown, double? TodayHours, double? DailyTargetHours);

public sealed record MobileDayEarnings(DateTimeOffset Date, double EarnedCzk);

public sealed record MobileAccount(string Id, string Service, bool HasError, IReadOnlyList<MobileLimit> Limits,
    IReadOnlyList<MobileHistoryRecord> History);

public sealed record MobileLimit(string Label, string DisplayLabel, double Utilization, DateTimeOffset ResetsAt);

public sealed record MobileHistoryRecord(DateTime Timestamp, IReadOnlyDictionary<string, double> Limits);
