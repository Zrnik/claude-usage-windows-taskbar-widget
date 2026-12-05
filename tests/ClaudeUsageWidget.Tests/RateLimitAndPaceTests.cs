using System.Globalization;
using ClaudeUsageWidgetProvider;
using Xunit;

namespace ClaudeUsageWidget.Tests;

public sealed class RateLimitAndPaceTests
{
    [Theory]
    [InlineData("gemini-5h", "GEMINI 5H")]
    [InlineData("gemini-weekly", "GEMINI 7D")]
    [InlineData("3p-5h", "CLAUDE/GPT 5H")]
    [InlineData("3p-weekly", "CLAUDE/GPT 7D")]
    [InlineData("unified-5h", "5H")]
    [InlineData("session-7d", "7D")]
    public void FormatDisplayLabel_MapsKnownAndGenericLabels(string apiLabel, string expectedDisplay)
    {
        Assert.Equal(expectedDisplay, RateLimitEntry.FormatDisplayLabel(apiLabel));
    }

    [Fact]
    public void HasValidReset_DistinguishesUnixEpochFromRealTimestamp()
    {
        Assert.False(RateLimitEntry.HasValidReset(DateTimeOffset.UnixEpoch));
        Assert.True(RateLimitEntry.HasValidReset(
            DateTimeOffset.Parse("2026-12-01T19:40:02Z", CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void CountWorkingDays_CountsWeekdaysInclusivelyAndHandlesWeekends()
    {
        // Dec 1, 2026 is Tuesday; Dec 7, 2026 is Monday -> 5 weekdays (Tue..Fri + Mon)
        var from = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 12, 7, 16, 0, 0, TimeSpan.Zero);
        Assert.Equal(5, Pace.CountWorkingDays(from, to));

        // Full month Dec 2026 has 23 weekdays
        var monthStart = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var monthEnd = new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero);
        Assert.Equal(23, Pace.CountWorkingDays(monthStart, monthEnd));

        // Weekend only (Sat Dec 5 .. Sun Dec 6) -> 0 weekdays
        var sat = new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);
        var sun = new DateTimeOffset(2026, 12, 6, 18, 0, 0, TimeSpan.Zero);
        Assert.Equal(0, Pace.CountWorkingDays(sat, sun));

        // Reversed range -> 0
        Assert.Equal(0, Pace.CountWorkingDays(to, from));
    }

    [Theory]
    [InlineData(8400, 2, 8.0)]
    [InlineData(8400, 0.5, 32.0)]
    [InlineData(9200, 1, 0.0)]
    [InlineData(8400, 0, null)]
    public void RequiredTogglHoursPerDay_UsesRemainingWorkdayCapacity(
        double earnedCzk, double remainingWorkdays, double? expected)
    {
        var usage = new TogglUsageData
        {
            EarnedCzk = earnedCzk,
            TargetCzk = 9200,
            MonthStart = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            MonthResetsAt = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };

        Assert.Equal(expected, Pace.RequiredTogglHoursPerDay(usage, remainingWorkdays));
    }

    [Fact]
    public void WorkingDaysRemainingFractional_AccountsForWorkdayFractionAndFutureWeekdays()
    {
        var settings = SettingsStore.Instance;
        var origStart = settings.WorkdayStartHour;
        var origEnd = settings.WorkdayEndHour;
        try
        {
            settings.WorkdayStartHour = 9.0;
            settings.WorkdayEndHour = 17.0;

            var endExclusive = new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

            // Tue Dec 1 13:00 -> 0.5 today + 4 full weekdays (Wed, Thu, Fri, Mon) = 4.5
            var midDay = new DateTimeOffset(2026, 12, 1, 13, 0, 0, TimeSpan.Zero);
            Assert.Equal(4.5, Pace.WorkingDaysRemainingFractional(midDay, endExclusive), precision: 6);

            // Tue Dec 1 08:00 -> 1.0 today + 4 full weekdays = 5.0
            var beforeWork = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
            Assert.Equal(5.0, Pace.WorkingDaysRemainingFractional(beforeWork, endExclusive), precision: 6);

            // Tue Dec 1 18:00 -> 0.0 today + 4 full weekdays = 4.0
            var afterWork = new DateTimeOffset(2026, 12, 1, 18, 0, 0, TimeSpan.Zero);
            Assert.Equal(4.0, Pace.WorkingDaysRemainingFractional(afterWork, endExclusive), precision: 6);

            // Sat Dec 5 12:00 -> 0.0 today + 1 full weekday (Mon Dec 7) = 1.0
            var weekend = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
            Assert.Equal(1.0, Pace.WorkingDaysRemainingFractional(weekend, endExclusive), precision: 6);
        }
        finally
        {
            settings.WorkdayStartHour = origStart;
            settings.WorkdayEndHour = origEnd;
        }
    }
}
