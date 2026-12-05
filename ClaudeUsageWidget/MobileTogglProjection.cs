using ClaudeUsageWidget.Mobile;

namespace ClaudeUsageWidgetProvider;

internal static class MobileTogglProjection
{
    public static MobileTogglDetails? GetDetails(TogglUsageData usage, DateTimeOffset now)
    {
        var monthEnd = usage.MonthResetsAt;
        if (monthEnd <= usage.MonthStart)
            return null;

        var lastDay = monthEnd.AddDays(-1);
        var todayStart = new DateTimeOffset(now.Date, monthEnd.Offset);
        var remainingWorkdays = Pace.CountWorkingDays(todayStart, lastDay);
        var remainingCalendarDays = (int)Math.Max(0, Math.Ceiling((monthEnd - now).TotalDays));
        var totalWorkdays = Pace.CountWorkingDays(usage.MonthStart, lastDay);

        double? expectedCzk = null;
        double? deltaDays = null;
        if (totalWorkdays > 0 && usage.TargetCzk > 0)
        {
            var perWorkday = usage.TargetCzk / totalWorkdays;
            var elapsedWorkdays = Pace.CountWorkingDays(usage.MonthStart, todayStart);
            var expected = perWorkday * elapsedWorkdays;
            var delta = (usage.EarnedCzk - expected) / perWorkday;
            expectedCzk = double.IsFinite(expected) ? expected : null;
            deltaDays = double.IsFinite(delta) ? delta : null;
        }

        var reachedTarget = usage.TargetCzk > 0 && usage.EarnedCzk >= usage.TargetCzk;
        var projects = usage.Breakdown?
            .Where(project => project != null && !string.IsNullOrWhiteSpace(project.ProjectName) &&
                double.IsFinite(project.Hours) && project.Hours >= 0)
            .Select(project => new MobileTogglProject(
                project.ProjectName == $"#{project.ProjectId}" ? "(unknown project)" : project.ProjectName,
                project.ClientName, project.Hours))
            .ToArray() ?? [];

        return new MobileTogglDetails(remainingWorkdays, remainingCalendarDays, expectedCzk, deltaDays,
            reachedTarget ? 0 : Pace.RequiredTogglHoursPerDay(usage, remainingWorkdays),
            reachedTarget ? 0 : Pace.RequiredTogglHoursPerDay(usage, remainingCalendarDays),
            projects);
    }
}
