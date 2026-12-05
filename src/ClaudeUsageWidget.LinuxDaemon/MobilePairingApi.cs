using System.Net;
using ClaudeUsageWidget.Mobile;

internal static class MobilePairingApi
{
    public static void MapAdminRoutes(this MobilePairingService pairing, WebApplication app)
    {
        var routes = app.MapGroup("/mobile/pairing");
        routes.AddEndpointFilter((context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var host = http.Request.Host;
            if (http.Connection.LocalIpAddress is not { } local || !IPAddress.IsLoopback(local) ||
                http.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
                !(host.Host == "127.0.0.1" || host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) ||
                (host.Port is int port && port != http.Connection.LocalPort) ||
                http.Request.Headers.ContainsKey("Origin") || http.Request.Headers.ContainsKey("Referer"))
                return ValueTask.FromResult<object?>(MobileRequest.Error("Pairing administration requires a local client.", 403));

            return next(context);
        });
        routes.MapGet("", () => GetStatus(pairing));
        routes.MapPost("/invitations", (Delegate)((HttpContext context) => CreateInvitationAsync(pairing, context)));
        routes.MapDelete("/devices/{id}", (string id) => RevokeDevice(pairing, id));
    }

    private static IResult GetStatus(MobilePairingService pairing)
    {
        try
        {
            return Results.Json(pairing.GetStatus(), DaemonRuntime.JsonOptions);
        }
        catch (MobilePairingException ex)
        {
            return MobileRequest.Error(ex.Message, ex.HttpStatusCode);
        }
    }

    private static async Task<IResult> CreateInvitationAsync(MobilePairingService pairing, HttpContext context)
    {
        var (request, error) = await MobileRequest.ReadJsonAsync<InvitationRequest>(context);
        if (error is not null)
            return error;

        try
        {
            var invitation = await pairing.CreateInvitationAsync(request!.Mode ?? "", request.Address);
            return Results.Json(new
            {
                qrPngBase64 = Convert.ToBase64String(invitation.QrPng),
                invitation.Endpoint,
                invitation.ExpiresAt
            });
        }
        catch (MobilePairingException ex)
        {
            return MobileRequest.Error(ex.Message, ex.HttpStatusCode);
        }
    }

    private static IResult RevokeDevice(MobilePairingService pairing, string id)
    {
        try
        {
            pairing.RevokeDevice(id);
            return Results.Ok(new { ok = true });
        }
        catch (MobilePairingException ex)
        {
            return MobileRequest.Error(ex.Message, ex.HttpStatusCode);
        }
    }

    private sealed record InvitationRequest(string? Mode, string? Address);
}
