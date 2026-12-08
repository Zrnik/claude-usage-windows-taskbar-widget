using System.Net;
using ClaudeUsageWidgetProvider;
using Xunit;

namespace ClaudeUsageWidget.Tests;

public sealed class TogglQuotaResetParserTests
{
    private static readonly DateTimeOffset BaseUtc =
        new(2026, 12, 7, 8, 30, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("0", 0)]
    [InlineData("1", 1)]
    [InlineData("1842", 1842)]
    [InlineData("3600", 3600)]
    [InlineData(" 900 ", 900)]
    public void TryParseQuotaResetsAt_Http402WithValidSeconds_ReturnsUtcDeadline(string headerValue, int expectedSeconds)
    {
        using var response = new HttpResponseMessage((HttpStatusCode)402);
        response.Headers.TryAddWithoutValidation("X-Toggl-Quota-Resets-In", headerValue);

        var resetsAt = TogglApiClient.TryParseQuotaResetsAt(response, BaseUtc);

        Assert.Equal(BaseUtc.AddSeconds(expectedSeconds), resetsAt);
    }

    [Fact]
    public void TryParseQuotaResetsAt_MatchesHeaderNameCaseInsensitively()
    {
        using var response = new HttpResponseMessage((HttpStatusCode)402);
        response.Headers.TryAddWithoutValidation("x-toggl-quota-resets-in", "600");

        var resetsAt = TogglApiClient.TryParseQuotaResetsAt(response, BaseUtc);

        Assert.Equal(BaseUtc.AddSeconds(600), resetsAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-1")]
    [InlineData("-3600")]
    [InlineData("+60")]
    [InlineData("12.5")]
    [InlineData("1e3")]
    [InlineData("abc")]
    [InlineData("120s")]
    [InlineData("9223372036854775807")]
    public void TryParseQuotaResetsAt_InvalidOrNegativeHeader_ReturnsNull(string headerValue)
    {
        using var response = new HttpResponseMessage((HttpStatusCode)402);
        response.Headers.TryAddWithoutValidation("X-Toggl-Quota-Resets-In", headerValue);

        Assert.Null(TogglApiClient.TryParseQuotaResetsAt(response, BaseUtc));
    }

    [Fact]
    public void TryParseQuotaResetsAt_MissingOrAmbiguousMultipleHeaders_ReturnsNull()
    {
        using var missing = new HttpResponseMessage((HttpStatusCode)402);
        Assert.Null(TogglApiClient.TryParseQuotaResetsAt(missing, BaseUtc));

        using var duplicate = new HttpResponseMessage((HttpStatusCode)402);
        duplicate.Headers.TryAddWithoutValidation("X-Toggl-Quota-Resets-In", ["300", "600"]);
        Assert.Null(TogglApiClient.TryParseQuotaResetsAt(duplicate, BaseUtc));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public void TryParseQuotaResetsAt_Non402ResponseWithHeader_ReturnsNull(HttpStatusCode statusCode)
    {
        using var response = new HttpResponseMessage(statusCode);
        response.Headers.TryAddWithoutValidation("X-Toggl-Quota-Resets-In", "1800");

        Assert.Null(TogglApiClient.TryParseQuotaResetsAt(response, BaseUtc));
    }
}
