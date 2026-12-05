using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using QRCoder;
using static ClaudeUsageWidget.Mobile.MobileRequest;

namespace ClaudeUsageWidget.Mobile;

public sealed class MobilePairingService : IAsyncDisposable
{
    private const int DefaultPort = 43197;
    private readonly IMobileUsageSource _usageSource;
    private readonly MobilePairingStore _store;
    private readonly Action<string>? _log;
    private readonly int _listenPort;
    private readonly SemaphoreSlim _listenerGate = new(1, 1);
    private readonly object _sync = new();
    private readonly Dictionary<string, Invitation> _invitations = new(StringComparer.Ordinal);
    private bool _storageLoaded;
    private bool _storageUnavailable;
    private bool _disposed;
    private volatile bool _hasActiveDevices;
    private WebApplication? _listener;
    private int _boundPort;

    public MobilePairingService(string storageDirectory, IMobileUsageSource usageSource, Action<string>? log = null,
        int listenPort = DefaultPort)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(listenPort);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(listenPort, IPEndPoint.MaxPort);
        _store = new MobilePairingStore(storageDirectory);
        _usageSource = usageSource;
        _log = log;
        _listenPort = listenPort;
    }

    public bool HasActiveDevices => _hasActiveDevices;

    public async Task StartExistingAsync()
    {
        lock (_sync)
        {
            EnsureStorageAvailable();
            if (_store.Devices.Count == 0)
                return;
        }

        await EnsureListenerAsync().ConfigureAwait(false);
    }

    public MobilePairingStatus GetStatus()
    {
        lock (_sync)
        {
            EnsureStorageAvailable();
            var directAddresses = NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.OperationalStatus is OperationalStatus.Up or OperationalStatus.Unknown &&
                    !nic.Name.StartsWith("docker", StringComparison.Ordinal) &&
                    !nic.Name.StartsWith("veth", StringComparison.Ordinal) &&
                    !nic.Name.StartsWith("br-", StringComparison.Ordinal))
                .Select(nic => nic.GetIPProperties())
                .OrderByDescending(properties => properties.GatewayAddresses.Any(
                    gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork))
                .SelectMany(properties => properties.UnicastAddresses)
                .Where(entry => IsDirectAddress(entry.Address))
                .Select(entry => entry.Address.ToString())
                .Distinct()
                .ToArray();

            var devices = _store.Devices
                .Select(device => new MobilePairingDevice(device.Id, device.Name, device.Mode, device.PairedAt)).ToArray();
            return new MobilePairingStatus(GetTailscaleAddress()?.ToString(), directAddresses, devices);
        }
    }

    public async Task<MobilePairingInvitation> CreateInvitationAsync(string mode, string? address)
    {
        lock (_sync)
            EnsureStorageAvailable();

        IPAddress? endpointAddress;
        switch (mode)
        {
            case "tailscale":
                endpointAddress = GetTailscaleAddress();
                if (endpointAddress is null)
                    throw new MobilePairingException("No Tailscale IPv4 address is available.", 409);
                break;
            case "direct":
                var input = address?.Trim();
                if (!IPAddress.TryParse(input, out endpointAddress) || !IsDirectAddress(endpointAddress) ||
                    endpointAddress.ToString() != input)
                    throw new MobilePairingException("Enter a usable direct IPv4 address.", 400);
                break;
            default:
                throw new MobilePairingException("Choose either tailscale or direct pairing.", 400);
        }

        await EnsureListenerAsync().ConfigureAwait(false);

        string certificateSha256;
        string endpoint;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            certificateSha256 = _store.Certificate!.GetCertHashString(HashAlgorithmName.SHA256);
            endpoint = $"https://{endpointAddress}:{_boundPort}";
        }

        var secret = RandomNumberGenerator.GetBytes(32);
        var expiresAt = DateTime.UtcNow.AddMinutes(5);
        var payload = JsonSerializer.Serialize(new
        {
            version = 1,
            mode,
            endpoint,
            certificateSha256,
            code = Convert.ToHexString(secret),
            expiresAt
        });
        using var qrData = QRCodeGenerator.GenerateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        using var qr = new PngByteQRCode(qrData);
        var qrPng = qr.GetGraphic(6);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            foreach (var expired in _invitations.Where(entry => entry.Value.ExpiresAt <= DateTime.UtcNow).ToArray())
                _invitations.Remove(expired.Key);

            var codeHash = Convert.ToHexString(SHA256.HashData(secret));
            _invitations.Add(codeHash, new Invitation(mode, expiresAt));
        }

        return new MobilePairingInvitation(qrPng, endpoint, expiresAt);
    }

    public void RevokeDevice(string id)
    {
        lock (_sync)
        {
            EnsureStorageAvailable();
            var remaining = _store.Devices.Where(device => device.Id != id).ToArray();
            if (remaining.Length != _store.Devices.Count && !TrySaveDevices(remaining))
                throw new MobilePairingException("Could not save paired devices.");
        }
    }

    private void EnsureStorageAvailable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_storageLoaded && !_storageUnavailable)
        {
            try
            {
                _store.Load();
                _storageLoaded = true;
            }
            catch (Exception ex) when (IsStorageError(ex) || ex is JsonException)
            {
                _storageUnavailable = true;
                _log?.Invoke($"Mobile pairing storage is unavailable: {ex.Message}");
            }
        }

        if (_storageUnavailable)
            throw new MobilePairingException("Mobile pairing storage is unavailable.");
    }

    private async Task EnsureListenerAsync()
    {
        await _listenerGate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_listener is not null)
                return;

            var certificate = _store.EnsureCertificate();
            if (certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
                throw new MobilePairingException("The mobile HTTPS certificate has expired.");

            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.PreferHostingUrls(false);
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.Configure(new ConfigurationBuilder().Build());
                options.Limits.MaxRequestBodySize = MaxBodyBytes;
                options.Listen(IPAddress.Any, _listenPort, endpoint =>
                {
                    endpoint.Protocols = HttpProtocols.Http1AndHttp2;
                    endpoint.UseHttps(certificate);
                });
            });
            var app = builder.Build();
            app.MapPost("/v1/pair", (Delegate)PairAsync);
            app.MapGet("/v1/usage", (Delegate)GetUsageAsync);
            try
            {
                await app.StartAsync().ConfigureAwait(false);
                lock (_sync)
                {
                    _boundPort = new Uri(app.Urls.Single()).Port;
                    _store.PersistCertificate();
                    _listener = app;
                    _hasActiveDevices = _store.Devices.Count > 0;
                }
            }
            catch
            {
                await app.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        catch (Exception ex) when (IsAddressInUse(ex))
        {
            _log?.Invoke($"Mobile HTTPS API disabled: port {_listenPort} is already in use.");
            throw new MobilePairingException($"The mobile HTTPS port {_listenPort} is already in use.");
        }
        catch (Exception ex) when ((IsStorageError(ex) || ex is InvalidOperationException) && ex is not ObjectDisposedException)
        {
            _log?.Invoke($"Mobile HTTPS API failed to start: {ex.Message}");
            throw new MobilePairingException("Could not start the mobile HTTPS listener.");
        }
        finally
        {
            _listenerGate.Release();
        }
    }

    private async Task<IResult> PairAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        var (request, error) = await MobileRequest.ReadJsonAsync<PairRequest>(context);
        if (error is not null)
            return error;

        var name = request?.DeviceName?.Trim();
        if (name is null || name.Length is < 1 or > 100 || name.Any(char.IsControl))
            return Error("Enter a device name between 1 and 100 characters.", 400);
        if (request?.Code is not { } code || !MobileRequest.IsValidToken(code))
            return Error("The pairing invitation is invalid or expired.", 401);

        var mode = GetConnectionMode(context.Connection);
        var codeHash = Convert.ToHexString(SHA256.HashData(Convert.FromHexString(code)));
        PairedMobileDevice device;
        byte[] token;
        bool firstDevice;
        lock (_sync)
        {
            if (!_invitations.TryGetValue(codeHash, out var invitation) || invitation.ExpiresAt <= DateTime.UtcNow)
                return Error("The pairing invitation is invalid or expired.", 401);
            if (invitation.Mode != mode)
            {
                var requiredRoute = invitation.Mode == "tailscale" ? "a Tailscale connection" : "a direct IPv4 connection";
                return Error($"This pairing invitation requires {requiredRoute}.", 403);
            }

            token = RandomNumberGenerator.GetBytes(32);
            device = new PairedMobileDevice(Guid.NewGuid().ToString("N"), name, invitation.Mode,
                DateTimeOffset.UtcNow, Convert.ToHexString(SHA256.HashData(token)));
            firstDevice = _store.Devices.Count == 0;
            if (!TrySaveDevices([.. _store.Devices, device]))
                return Error("Could not save paired devices.", 503);

            _invitations.Remove(codeHash);
        }

        if (firstDevice)
        {
            try
            {
                _usageSource.OnDevicePaired();
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Could not refresh usage for the newly paired mobile device: {ex.Message}");
            }
        }
        return Results.Ok(new { device.Id, token = Convert.ToHexString(token) });
    }

    private async Task<IResult> GetUsageAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        var token = MobileRequest.ReadBearerToken(context.Request);
        var mode = token is null ? null : GetConnectionMode(context.Connection);
        if (token is null || mode is null)
            return Error("The device is not authorized.", 401);

        var hash = SHA256.HashData(token);
        lock (_sync)
        {
            if (!_store.Devices.Any(device => device.Mode == mode &&
                    CryptographicOperations.FixedTimeEquals(Convert.FromHexString(device.TokenHash), hash)))
                return Error("The device is not authorized.", 401);
        }

        return Results.Json(await _usageSource.GetUsageAsync(token, context.RequestAborted));
    }

    private bool TrySaveDevices(IReadOnlyList<PairedMobileDevice> devices)
    {
        try
        {
            _store.SaveDevices(devices);
            _hasActiveDevices = _listener is not null && devices.Count > 0;
            return true;
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            _log?.Invoke($"Could not save mobile pairing devices: {ex.Message}");
            return false;
        }
    }

    private static string? GetConnectionMode(ConnectionInfo connection)
    {
        if (connection.LocalIpAddress is not { } local || connection.RemoteIpAddress is not { } remote)
            return null;
        if (IsTailscaleAddress(local) && IsTailscaleAddress(remote) && local.Equals(GetTailscaleAddress()))
            return "tailscale";
        return IsDirectAddress(local) && !IsTailscaleAddress(remote) ? "direct" : null;
    }

    private static IPAddress? GetTailscaleAddress() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(IsTailscaleAdapter)
        .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
        .Select(entry => entry.Address)
        .FirstOrDefault(IsTailscaleAddress);

    private static bool IsTailscaleAdapter(NetworkInterface nic)
    {
        if (!OperatingSystem.IsWindows())
            return nic.Name == "tailscale0";

        // Windows exposes the Tailscale alias and the Tailscale Tunnel driver description.
        return nic.Name.Equals("Tailscale", StringComparison.OrdinalIgnoreCase) ||
            nic.Description.Equals("Tailscale Tunnel", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTailscaleAddress(IPAddress address) =>
        address.GetAddressBytes() is [100, >= 64 and <= 127, _, _];

    private static bool IsDirectAddress(IPAddress address) =>
        address.GetAddressBytes() is [> 0 and < 224 and not 127, _, _, _] and not [169, 254, _, _] &&
        !IsTailscaleAddress(address);

    private static bool IsAddressInUse(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse })
                return true;
        }

        return false;
    }

    private static bool IsStorageError(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException or NotSupportedException;

    public async ValueTask DisposeAsync()
    {
        await _listenerGate.WaitAsync().ConfigureAwait(false);
        try
        {
            WebApplication? listener;
            lock (_sync)
            {
                if (_disposed)
                    return;

                _disposed = true;
                listener = _listener;
                _listener = null;
                _hasActiveDevices = false;
                _invitations.Clear();
            }

            try
            {
                if (listener is not null)
                {
                    try
                    {
                        await listener.StopAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        await listener.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                _store.Dispose();
            }
        }
        finally
        {
            _listenerGate.Release();
        }
    }

    private sealed record Invitation(string Mode, DateTime ExpiresAt);
    private sealed record PairRequest(string? Code, string? DeviceName);
}
