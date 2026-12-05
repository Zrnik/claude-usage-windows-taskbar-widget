namespace ClaudeUsageWidget.Mobile;

public interface IMobileUsageSource
{
    Task<MobileUsageSnapshot> GetUsageAsync(byte[] token, CancellationToken cancellationToken);
    void OnDevicePaired();
}
