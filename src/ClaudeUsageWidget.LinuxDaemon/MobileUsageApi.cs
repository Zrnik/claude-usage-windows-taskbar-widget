using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

internal sealed record MobileUsageSnapshot(IReadOnlyList<MobileAccount> Accounts, MobileTogglUsage? Toggl);

internal sealed record MobileTogglUsage(double EarnedCzk, double TargetCzk, DateTimeOffset MonthStart,
    IReadOnlyList<MobileDayEarnings> DailyBreakdown);

internal sealed record MobileDayEarnings(DateTimeOffset Date, double EarnedCzk);

internal sealed record MobileAccount(string Id, string Service, bool HasError, IReadOnlyList<MobileLimit> Limits,
    IReadOnlyList<MobileHistoryRecord> History);

internal sealed record MobileLimit(string Label, string DisplayLabel, double Utilization, DateTimeOffset ResetsAt);

internal sealed record MobileHistoryRecord(DateTime Timestamp, IReadOnlyDictionary<string, double> Limits);

internal static class MobileUsageApi
{
    private const int Port = 43196;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static bool IsValidToken(string token) => token.Length == 64 && token.All(Uri.IsHexDigit);

    public static async Task<WebApplication?> TryStartAsync(DaemonRuntime runtime, string? mobileToken)
    {
        if (mobileToken is null)
            return null;

        var token = Convert.FromHexString(mobileToken);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{Port}");
        var app = builder.Build();

        app.MapGet("/v1/usage", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!IsAuthorized(context.Request, token))
                return Results.Unauthorized();

            return Results.Json(runtime.GetMobileUsage(token), JsonOptions);
        });

        try
        {
            await app.StartAsync();
            return app;
        }
        catch (Exception ex) when (DaemonRuntime.IsAddressInUse(ex))
        {
            await app.DisposeAsync();
            Console.Error.WriteLine($"Mobile usage API disabled: port {Port} is already in use.");
            return null;
        }
    }

    private static bool IsAuthorized(HttpRequest request, byte[] token) =>
        AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var authorization)
        && authorization.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
        && authorization.Parameter is { } parameter
        && IsValidToken(parameter)
        && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(parameter), token);
}
