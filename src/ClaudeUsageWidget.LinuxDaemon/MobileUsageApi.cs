using System.Security.Cryptography;
using ClaudeUsageWidget.Mobile;

internal static class MobileUsageApi
{
    private const int Port = 43196;

    public static async Task<WebApplication?> TryStartAsync(IMobileUsageSource usageSource, string? mobileToken)
    {
        if (mobileToken is null)
            return null;

        var token = Convert.FromHexString(mobileToken);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{Port}");
        var app = builder.Build();

        app.MapGet("/v1/usage", async (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (MobileRequest.ReadBearerToken(context.Request) is not { } suppliedToken ||
                !CryptographicOperations.FixedTimeEquals(suppliedToken, token))
                return Results.Unauthorized();

            return Results.Json(await usageSource.GetUsageAsync(token, context.RequestAborted));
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
}
