using System.Text.Json;
using ClaudeUsageWidget.Mobile;
using ClaudeUsageWidgetProvider;
using Xunit;

namespace ClaudeUsageWidget.Tests;

public sealed class MobileTogglProjectionTests
{
    [Fact]
    public void Details_CountsTodayAfterWorkingHoursAndIncludesItInThePlan()
    {
        var usage = new TogglUsageData
        {
            EarnedCzk = 8800,
            TargetCzk = 9200,
            MonthStart = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            MonthResetsAt = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };
        var now = new DateTimeOffset(2026, 12, 31, 19, 45, 0, TimeSpan.Zero);

        var details = MobileTogglProjection.GetDetails(usage, now);

        Assert.NotNull(details);
        Assert.Equal(1, details.RemainingWorkdays);
        Assert.Equal(1, details.RemainingCalendarDays);
        Assert.Equal(9200, details.ExpectedCzk);
        Assert.Equal(-1, details.DeltaDays);
        Assert.Equal(8, details.RequiredWorkdayHours);
        Assert.Equal(8, details.RequiredCalendarHours);
    }

    [Theory]
    [InlineData(8000, 8400, 8400.0, -1.0, null, 4.0)]
    [InlineData(8800, 8400, 8400.0, 1.0, 0.0, 0.0)]
    [InlineData(8000, 0, null, null, null, null)]
    public void Details_DistinguishesUnavailableWeekendPaceFromReachedAndUnsetGoals(
        double earned, double target, double? expected, double? delta,
        double? requiredWorkdayHours, double? requiredCalendarHours)
    {
        var usage = new TogglUsageData
        {
            EarnedCzk = earned,
            TargetCzk = target,
            MonthStart = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
            MonthResetsAt = new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero)
        };
        var now = new DateTimeOffset(2027, 1, 30, 19, 45, 0, TimeSpan.Zero);

        var details = MobileTogglProjection.GetDetails(usage, now);

        Assert.NotNull(details);
        Assert.Equal(0, details.RemainingWorkdays);
        Assert.Equal(2, details.RemainingCalendarDays);
        Assert.Equal(expected, details.ExpectedCzk);
        Assert.Equal(delta, details.DeltaDays);
        Assert.Equal(requiredWorkdayHours, details.RequiredWorkdayHours);
        Assert.Equal(requiredCalendarHours, details.RequiredCalendarHours);
    }

    [Fact]
    public void Details_ExportsOnlyDisplayableProjectInformationAndIsOptionalInJson()
    {
        var now = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var usage = new TogglUsageData
        {
            MonthStart = now.AddHours(-12),
            MonthResetsAt = now.AddHours(-12).AddMonths(1),
            Breakdown =
            [
                new ProjectEarnings { ProjectId = 34, ProjectName = "Design", ClientName = "Studio", Hours = 1.5, RateCzk = 950, Earned = 1425 },
                new ProjectEarnings { ProjectId = 12, ProjectName = "#12", Hours = 3 },
                new ProjectEarnings { ProjectId = 29, ProjectName = "Invalid", Hours = double.NaN }
            ]
        };
        var legacy = new MobileTogglUsage(0, 0, usage.MonthStart, [], 0, null);
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var legacyJson = JsonSerializer.SerializeToElement(legacy, jsonOptions);
        Assert.Null(legacyJson.Deserialize<MobileTogglUsage>(jsonOptions)?.Details);
        Assert.False(legacyJson.TryGetProperty("details", out _));

        var mobile = legacy with { Details = MobileTogglProjection.GetDetails(usage, now) };
        var projects = JsonSerializer.SerializeToElement(mobile, jsonOptions)
            .GetProperty("details").GetProperty("projects").EnumerateArray().ToArray();

        Assert.Equal(2, projects.Length);
        Assert.Equal("Design", projects[0].GetProperty("name").GetString());
        Assert.Equal("Studio", projects[0].GetProperty("clientName").GetString());
        Assert.Equal(1.5, projects[0].GetProperty("hours").GetDouble());
        Assert.Equal(3, projects[0].EnumerateObject().Count());
        Assert.Equal("(unknown project)", projects[1].GetProperty("name").GetString());
    }
}
