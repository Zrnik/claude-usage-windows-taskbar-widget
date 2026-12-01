using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace ClaudeUsageWidgetProvider;

internal sealed class NotificationService
{
    public static readonly NotificationService Instance = new();

    private static readonly double[] Thresholds = [75, 90];

    // key = "{accountKey}:{limitLabel}" → set of thresholds already notified
    private readonly Dictionary<string, HashSet<double>> _notified = new();

    // key = "{accountKey}:{limitLabel}" → last known ResetsAt value
    private readonly Dictionary<string, DateTimeOffset> _lastResetAt = new();

    // key = "{accountKey}:{limitLabel}" → last known utilization value
    private readonly Dictionary<string, double> _lastUtilization = new();

    private NotificationService() { }

    public void CheckAndNotify(string? accountKey, UsageData usage)
    {
        if (string.IsNullOrEmpty(accountKey)) return;
        var settings = SettingsStore.Instance;

        foreach (var limit in usage.Limits)
        {
            bool isHidden = settings.IsLimitHidden(limit.Label);
            var key = $"{accountKey}:{limit.Label}";
            _notified.TryGetValue(key, out var notifiedSet);
            notifiedSet ??= new HashSet<double>();
            _notified[key] = notifiedSet;

            // Detect reset: ResetsAt jumped forward or cleared after a valid active window → clear notified + optionally toast
            _lastUtilization.TryGetValue(key, out var prevUtil);
            bool resetDetected = _lastResetAt.TryGetValue(key, out var prevReset) &&
                                 RateLimitEntry.HasValidReset(prevReset) &&
                                 (!RateLimitEntry.HasValidReset(limit.ResetsAt) ||
                                  limit.ResetsAt - prevReset > TimeSpan.FromMinutes(1));
            if (resetDetected)
            {
                notifiedSet.Clear();
                if (!isHidden && settings.NotificationsEnabled && settings.NotifyOnReset &&
                    limit.Utilization < prevUtil && limit.Utilization < 10 && prevUtil > 0)
                    ShowToast($"Limit reset: {FormatLabel(limit.Label)}", "Usage has been reset.");
            }
            _lastResetAt[key] = limit.ResetsAt;
            _lastUtilization[key] = limit.Utilization;

            // Remove thresholds if utilization dropped below them
            foreach (var threshold in Thresholds)
            {
                if (limit.Utilization < threshold)
                    notifiedSet.Remove(threshold);
            }

            // Notify if utilization crossed a threshold
            if (!settings.NotificationsEnabled || isHidden) continue;
            foreach (var threshold in Thresholds)
            {
                if (limit.Utilization >= threshold && notifiedSet.Add(threshold))
                {
                    var severity = threshold >= 90 ? "Critical" : "Warning";
                    ShowToast(
                        $"{severity}: {FormatLabel(limit.Label)} at {limit.Utilization:0}%",
                        RateLimitEntry.HasValidReset(limit.ResetsAt)
                            ? $"Reset {TimeFormatter.FormatResetTime(limit.ResetsAt)}"
                            : "Rate limit warning");
                }
            }
        }
    }

    private static void ShowToast(string title, string body)
    {
        try
        {
            var xml = new XmlDocument();
            xml.LoadXml($"""
                <toast>
                  <visual>
                    <binding template="ToastGeneric">
                      <text>{EscapeXml(title)}</text>
                      <text>{EscapeXml(body)}</text>
                    </binding>
                  </visual>
                </toast>
                """);

            var toast = new ToastNotification(xml);
            ToastNotificationManager.CreateToastNotifier("ClaudeUsageWidget").Show(toast);
        }
        catch { }
    }

    private static string EscapeXml(string s) =>
        s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string FormatLabel(string apiLabel) =>
        RateLimitEntry.FormatDisplayLabel(apiLabel);
}
