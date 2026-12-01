using ClaudeUsageWidgetProvider;
using Xunit;

namespace ClaudeUsageWidget.Tests;

public sealed class AntigravityCliRunnerTests
{
    [Fact]
    public void ParseUsageJson_OrdersBucketsWithinGroupAndComputesUtilization()
    {
        const string json = """
        {
          "status": "SUCCESS",
          "command": {
            "data": {
              "groups": [
                {
                  "name": "Gemini",
                  "buckets": [
                    {
                      "id": "gemini-weekly",
                      "window": "weekly",
                      "remaining_fraction": 0.25,
                      "reset_time": "2026-12-08T00:00:00Z"
                    },
                    {
                      "id": "gemini-5h",
                      "window": "5h",
                      "remaining_fraction": 0.6,
                      "reset_time": "2026-12-01T19:40:02Z"
                    }
                  ]
                },
                {
                  "name": "3P",
                  "buckets": [
                    {
                      "id": "3p-weekly",
                      "window": "weekly",
                      "remaining_fraction": 0.8,
                      "reset_time": "2026-12-08T00:00:00Z"
                    },
                    {
                      "id": "3p-5h",
                      "window": "5h",
                      "remaining_fraction": 0.1,
                      "reset_time": "2026-12-01T20:00:00Z"
                    }
                  ]
                }
              ]
            }
          }
        }
        """;

        var (data, error) = AntigravityCliRunner.ParseUsageJson(json, null);

        Assert.Null(error);
        Assert.NotNull(data);
        Assert.Equal(["gemini-5h", "gemini-weekly", "3p-5h", "3p-weekly"], data.Limits.Select(l => l.Label));
        Assert.Equal(40.0, data.Limits[0].Utilization, precision: 6);
        Assert.Equal(75.0, data.Limits[1].Utilization, precision: 6);
        Assert.Equal(90.0, data.Limits[2].Utilization, precision: 6);
        Assert.Equal(20.0, data.Limits[3].Utilization, precision: 6);
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T19:40:02Z"), data.Limits[0].ResetsAt);
    }

    [Fact]
    public void ParseUsageJson_PreservesUnixEpochForUntouchedBuckets()
    {
        const string json = """
        {
          "status": "SUCCESS",
          "command": {
            "data": {
              "groups": [
                {
                  "name": "Gemini",
                  "buckets": [
                    {
                      "id": "gemini-5h",
                      "window": "5h",
                      "remaining_fraction": 1.0
                    },
                    {
                      "id": "gemini-weekly",
                      "window": "weekly",
                      "remaining_fraction": 1.0,
                      "reset_time": "1970-01-01T00:00:00Z"
                    }
                  ]
                }
              ]
            }
          }
        }
        """;

        var (data, error) = AntigravityCliRunner.ParseUsageJson(json, null);

        Assert.Null(error);
        Assert.NotNull(data);
        Assert.Equal(2, data.Limits.Count);
        Assert.All(data.Limits, limit =>
        {
            Assert.Equal(DateTimeOffset.UnixEpoch, limit.ResetsAt);
            Assert.False(RateLimitEntry.HasValidReset(limit.ResetsAt));
        });
    }

    [Fact]
    public void ParseUsageJson_HandlesErrorStatusWithStringOrObjectError()
    {
        const string stringErrorJson = """
        {
          "status": "ERROR",
          "error": "auth required"
        }
        """;
        const string objectErrorJson = """
        {
          "status": "ERROR",
          "error": {
            "message": "token expired"
          }
        }
        """;

        var (data1, error1) = AntigravityCliRunner.ParseUsageJson(stringErrorJson, null);
        var (data2, error2) = AntigravityCliRunner.ParseUsageJson(objectErrorJson, null);

        Assert.Null(data1);
        Assert.Equal("auth required", error1);
        Assert.Null(data2);
        Assert.Equal("token expired", error2);
    }

    [Theory]
    [InlineData("{not-valid-json")]
    [InlineData("[]")]
    [InlineData("")]
    [InlineData(null)]
    public void ParseUsageJson_InvalidOrEmptyJson_ReturnsErrorWithoutThrowing(string? raw)
    {
        var (data, error) = AntigravityCliRunner.ParseUsageJson(raw, null);

        Assert.Null(data);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void ParseUsageJson_NonFiniteOrOutOfRangeNumbers_ClampsSafelyWithoutThrowing()
    {
        const string json = """
        {
          "status": "SUCCESS",
          "command": {
            "data": {
              "groups": [
                {
                  "name": "Gemini",
                  "buckets": [
                    {
                      "id": "overflow-num",
                      "window": "5h",
                      "remaining_fraction": 1e309
                    },
                    {
                      "id": "string-nan",
                      "window": "5h",
                      "remaining_fraction": "NaN"
                    },
                    {
                      "id": "negative-num",
                      "window": "weekly",
                      "remaining_fraction": -0.5
                    },
                    {
                      "id": "above-one",
                      "window": "weekly",
                      "remaining_fraction": 1.5
                    }
                  ]
                }
              ]
            }
          }
        }
        """;

        var (data, error) = AntigravityCliRunner.ParseUsageJson(json, null);

        Assert.Null(error);
        Assert.NotNull(data);
        Assert.Equal(4, data.Limits.Count);
        Assert.All(data.Limits, l => Assert.True(double.IsFinite(l.Utilization) && l.Utilization is >= 0.0 and <= 100.0));
        Assert.Equal(0.0, data.Limits[0].Utilization);
        Assert.Equal(0.0, data.Limits[1].Utilization);
        Assert.Equal(100.0, data.Limits[2].Utilization);
        Assert.Equal(0.0, data.Limits[3].Utilization);
    }

    [Fact]
    public void ParseUsageJson_DeduplicatesCollidingBucketIds()
    {
        const string json = """
        {
          "status": "SUCCESS",
          "command": {
            "data": {
              "groups": [
                {
                  "name": "GroupA",
                  "buckets": [
                    { "id": "gemini-5h", "window": "5h", "remaining_fraction": 0.9 },
                    { "id": "gemini-5h", "window": "5h", "remaining_fraction": 0.5 }
                  ]
                },
                {
                  "name": "GroupB",
                  "buckets": [
                    { "id": "gemini-5h", "window": "5h", "remaining_fraction": 0.2 }
                  ]
                }
              ]
            }
          }
        }
        """;

        var (data, error) = AntigravityCliRunner.ParseUsageJson(json, null);

        Assert.Null(error);
        Assert.NotNull(data);
        Assert.Equal(["gemini-5h", "gemini-5h-2", "gemini-5h-3"], data.Limits.Select(l => l.Label));
    }

    [Theory]
    [InlineData("""{"status":"SUCCESS","command":{"data":{"remaining_credits":42.5}}}""", 42.5)]
    [InlineData("""{"status":"SUCCESS","command":{"data":{"remaining_credits":0}}}""", 0.0)]
    public void ParseCreditsJson_ValidValues_ReturnsCredits(string json, double expected)
    {
        var credits = AntigravityCliRunner.ParseCreditsJson(json);

        Assert.NotNull(credits);
        Assert.Equal(expected, credits.Value, precision: 6);
    }

    [Theory]
    [InlineData("""{"status":"ERROR","error":"auth required"}""")]
    [InlineData("""{"status":"SUCCESS","command":{"data":{"remaining_credits":1e309}}}""")]
    [InlineData("{not-valid-json")]
    [InlineData("")]
    [InlineData(null)]
    public void ParseCreditsJson_ErrorOrInvalidJson_ReturnsNull(string? raw)
    {
        var credits = AntigravityCliRunner.ParseCreditsJson(raw);

        Assert.Null(credits);
    }

    [Theory]
    [InlineData("wsl:Ubuntu:/home/alice/.local/bin/agy", "Ubuntu", "/home/alice/.local/bin/agy")]
    [InlineData("wsl::/home/alice/.local/bin/agy", null, "/home/alice/.local/bin/agy")]
    [InlineData("wsl:~/.local/bin/agy", null, "~/.local/bin/agy")]
    public void ParseWslSource_SplitsDistroAndBinaryPath(string sourcePath, string? expectedDistro, string expectedPath)
    {
        var (distro, binaryPath) = AntigravityCliRunner.ParseWslSource(sourcePath);

        Assert.Equal(expectedDistro, distro);
        Assert.Equal(expectedPath, binaryPath);
    }
}
