using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ClaudeUsageWidget.Mobile;

namespace ClaudeUsageWidgetProvider;

internal sealed class WindowsMobileUsageSource(Action devicePaired) : IMobileUsageSource
{
    private const int HistoryDays = 14;
    private const int MaxHistoryRecords = HistoryDays * 24 * 6 + 1;
    private volatile UsageSnapshot _snapshot = new([], null);

    public void OnDevicePaired() => devicePaired();

    public Task<MobileUsageSnapshot> GetUsageAsync(byte[] token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = _snapshot;
        var cutoff = DateTime.UtcNow.AddDays(-HistoryDays);
        var accounts = snapshot.Accounts.Select(account =>
        {
            var id = Convert.ToHexString(HMACSHA256.HashData(token, account.Identity));
            IReadOnlyList<MobileHistoryRecord> history = account.History;
            if (history.Count > 0 && history[0].Timestamp < cutoff)
                history = history.Where(record => record.Timestamp >= cutoff).ToArray();
            return new MobileAccount(id, account.Service, account.HasError, account.Limits, history);
        }).ToArray();
        var toggl = snapshot.Toggl is { } usage && IsCurrentMonth(usage.MonthStart) ? usage : null;
        return Task.FromResult(new MobileUsageSnapshot(accounts, toggl));
    }

    // Called only on the dispatcher. Copy the UI model and history before publishing to requests.
    internal void Publish(IEnumerable<(ClaudeApiClient Client, UsageData? Usage)> accounts, TogglUsageData? togglUsage)
    {
        var now = DateTime.UtcNow;
        var snapshot = accounts.Select(account =>
        {
            var (client, usage) = account;
            var service = client.AccountService.ToString().ToLowerInvariant();
            var identity = Encoding.UTF8.GetBytes($"{service}:{client.AccountKey}");
            var limits = usage?.Limits.Where(limit => double.IsFinite(limit.Utilization)).Select(limit =>
                new MobileLimit(limit.Label, RateLimitEntry.FormatDisplayLabel(limit.Label),
                    Math.Clamp(limit.Utilization, 0, 100), limit.ResetsAt)).ToArray() ?? [];
            return new AccountSnapshot(identity, service, client.LastError is not null, limits,
                ReadHistory(client.AccountKey, limits, now));
        }).ToArray();
        _snapshot = new UsageSnapshot(snapshot, ReadToggl(togglUsage));
    }

    private static IReadOnlyList<MobileHistoryRecord> ReadHistory(string? accountKey,
        IReadOnlyList<MobileLimit> limits, DateTime now)
    {
        if (string.IsNullOrEmpty(accountKey) || limits.Count == 0)
            return [];

        var labels = limits.Select(limit => limit.Label).ToHashSet(StringComparer.Ordinal);
        var cutoff = now.AddDays(-HistoryDays);
        var history = new List<MobileHistoryRecord>();
        foreach (var record in UsageHistoryStore.Instance.GetHistory(accountKey))
        {
            if (record?.Limits == null || !DateTime.TryParseExact(record.Timestamp, "yyyy-MM-dd'T'HH:mm:ss'Z'",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var timestamp) || timestamp < cutoff || timestamp > now)
                continue;

            var values = record.Limits.Where(limit => labels.Contains(limit.Key) && double.IsFinite(limit.Value))
                .ToDictionary(limit => limit.Key, limit => limit.Value, StringComparer.Ordinal);
            if (values.Count > 0)
                history.Add(new MobileHistoryRecord(timestamp, values));
        }

        return history.OrderBy(record => record.Timestamp).TakeLast(MaxHistoryRecords).ToArray();
    }

    private static MobileTogglUsage? ReadToggl(TogglUsageData? usage)
    {
        if (usage is null || !IsCurrentMonth(usage.MonthStart) || !double.IsFinite(usage.EarnedCzk) ||
            !double.IsFinite(usage.TargetCzk))
            return null;

        var monthStart = usage.MonthStart;
        var days = usage.DailyBreakdown?.Where(day => day != null && double.IsFinite(day.EarnedCzk) &&
                day.Date.Year == monthStart.Year && day.Date.Month == monthStart.Month)
            .OrderBy(day => day.Date)
            .Select(day => new MobileDayEarnings(day.Date, day.EarnedCzk))
            .ToArray() ?? [];

        var now = DateTimeOffset.Now;
        var today = usage.DailyBreakdown?.FirstOrDefault(day => day?.Date.Date == now.Date)?.Hours ?? 0;
        double? todayHours = double.IsFinite(today) && today >= 0 ? today : null;
        var remainingWorkdays = Pace.WorkingDaysRemainingFractional(now, usage.MonthResetsAt);
        var requiredHours = Pace.RequiredTogglHoursPerDay(usage, remainingWorkdays);
        var dailyTargetHours = requiredHours is > 0 ? requiredHours.Value : 8.0;
        return new MobileTogglUsage(usage.EarnedCzk, usage.TargetCzk, monthStart, days, todayHours, dailyTargetHours)
        {
            Details = MobileTogglProjection.GetDetails(usage, now)
        };
    }

    private static bool IsCurrentMonth(DateTimeOffset monthStart)
    {
        var now = DateTimeOffset.Now;
        return monthStart.Year == now.Year && monthStart.Month == now.Month;
    }

    private sealed record UsageSnapshot(IReadOnlyList<AccountSnapshot> Accounts, MobileTogglUsage? Toggl);

    private sealed record AccountSnapshot(byte[] Identity, string Service, bool HasError, IReadOnlyList<MobileLimit> Limits,
        IReadOnlyList<MobileHistoryRecord> History);
}
