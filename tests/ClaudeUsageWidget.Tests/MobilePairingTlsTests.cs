using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using ClaudeUsageWidget.Mobile;
using Xunit;

namespace ClaudeUsageWidget.Tests;

public sealed class MobilePairingTlsTests
{
    [Fact]
    public async Task HttpsUsesTheSameCertificateAfterRestart()
    {
        var storage = Directory.CreateTempSubdirectory("ai-usage-pairing-");
        try
        {
            var firstHash = await ReadCertificateHashAsync(storage.FullName);
            var secondHash = await ReadCertificateHashAsync(storage.FullName);

            Assert.Equal(firstHash, secondHash);
        }
        finally
        {
            storage.Delete(recursive: true);
        }
    }

    private static async Task<string> ReadCertificateHashAsync(string directory)
    {
        await using var pairing = new MobilePairingService(directory, new EmptyUsageSource(), listenPort: 0);
        var invitation = await pairing.CreateInvitationAsync("direct", "192.168.0.1");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, new Uri(invitation.Endpoint).Port, timeout.Token);

        // The isolated loopback server uses a self-signed pairing certificate.
        using var tls = new SslStream(socket.GetStream(), leaveInnerStreamOpen: false,
            (_, certificate, _, _) => certificate?.Subject == "CN=AI Usage Widget Mobile");
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, timeout.Token);
        Assert.NotNull(tls.RemoteCertificate);
        return tls.RemoteCertificate.GetCertHashString(HashAlgorithmName.SHA256);
    }

    private sealed class EmptyUsageSource : IMobileUsageSource
    {
        public Task<MobileUsageSnapshot> GetUsageAsync(byte[] token, CancellationToken cancellationToken) =>
            Task.FromResult(new MobileUsageSnapshot([], null));

        public void OnDevicePaired()
        {
        }
    }
}
