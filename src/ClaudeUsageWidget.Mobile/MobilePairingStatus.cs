namespace ClaudeUsageWidget.Mobile;

public sealed record MobilePairingDevice(string Id, string Name, string Mode, DateTimeOffset PairedAt);

public sealed record MobilePairingStatus(string? TailscaleAddress, IReadOnlyList<string> DirectAddresses,
    IReadOnlyList<MobilePairingDevice> Devices);

public sealed record MobilePairingInvitation(byte[] QrPng, string Endpoint, DateTime ExpiresAt);

public sealed class MobilePairingException(string message, int httpStatusCode = 503) : Exception(message)
{
    public int HttpStatusCode { get; } = httpStatusCode;
}
