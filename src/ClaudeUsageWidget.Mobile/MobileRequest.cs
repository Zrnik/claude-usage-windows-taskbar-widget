using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace ClaudeUsageWidget.Mobile;

internal static class MobileRequest
{
    public const int MaxBodyBytes = 4096;

    public static bool IsValidToken(string token) => token.Length == 64 && token.All(Uri.IsHexDigit);

    public static byte[]? ReadBearerToken(HttpRequest request) =>
        AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var authorization)
        && authorization.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
        && authorization.Parameter is { } parameter
        && IsValidToken(parameter)
            ? Convert.FromHexString(parameter)
            : null;

    public static async Task<(T? Value, IResult? Error)> ReadJsonAsync<T>(HttpContext context) where T : class
    {
        var request = context.Request;
        if (!request.HasJsonContentType())
            return (null, Error("Content-Type must be application/json.", 415));
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            size.MaxRequestBodySize = MaxBodyBytes;

        try
        {
            var value = await request.ReadFromJsonAsync<T>(context.RequestAborted);
            return value is null ? (null, Error("Expected a JSON object.", 400)) : (value, null);
        }
        catch (JsonException)
        {
            return (null, Error("Expected a JSON object.", 400));
        }
        catch (BadHttpRequestException ex)
        {
            return (null, Error("Could not read the request body.", ex.StatusCode));
        }
        catch (InvalidOperationException)
        {
            return (null, Error("Expected UTF-8 encoded JSON.", 400));
        }
    }

    public static IResult Error(string error, int statusCode) => Results.Json(new { error }, statusCode: statusCode);
}
