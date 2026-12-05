using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClaudeUsageWidget.Mobile;

namespace ClaudeUsageWidgetProvider;

internal partial class MobilePairingWindow : Window
{
    private readonly MobilePairingService _pairing;
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private MobilePairingStatus? _status;
    private DateTime? _expiresAt;
    private Task? _refreshTask;
    private bool _operationPending;

    internal MobilePairingWindow(MobilePairingService pairing)
    {
        _pairing = pairing;
        InitializeComponent();

        MaxHeight = Math.Min(MaxHeight, SystemParameters.WorkArea.Height);
        DirectAddress.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => UpdateControls()));
        ConnectionMode.SelectionChanged += (_, _) => UpdateControls();
        DeviceList.SelectionChanged += (_, _) => UpdateControls();
        _refreshTimer.Tick += (_, _) => Poll();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Poll();
                _refreshTimer.Start();
            }
            else
            {
                _refreshTimer.Stop();
                InvitationCode.Source = null;
                _expiresAt = null;
            }
        };
        Closed += (_, _) => _refreshTimer.Stop();
    }

    private bool UseTailscale => ConnectionMode.SelectedIndex == 0;

    private void Poll()
    {
        UpdateInvitationExpiry();
        if (IsVisible && !_operationPending && _refreshTask is not { IsCompleted: false })
            _refreshTask = RefreshStatusAsync();
    }

    private async Task RefreshStatusAsync()
    {
        try
        {
            var status = await Task.Run(_pairing.GetStatus);
            if (!IsVisible)
                return;

            var previous = _status;
            _status = status;
            if (!DirectAddress.IsDropDownOpen &&
                (DirectAddress.ItemsSource is not IEnumerable<string> suggestions ||
                 !suggestions.SequenceEqual(status.DirectAddresses)))
            {
                var previousAddress = DirectAddress.Text;
                DirectAddress.ItemsSource = status.DirectAddresses;
                DirectAddress.Text = previousAddress.Length > 0
                    ? previousAddress
                    : status.DirectAddresses.FirstOrDefault() ?? "";
            }

            if (previous is null || !previous.Devices.SequenceEqual(status.Devices))
            {
                var selectedId = (DeviceList.SelectedItem as MobilePairingDevice)?.Id;
                DeviceList.ItemsSource = status.Devices;
                DeviceList.SelectedItem = status.Devices.FirstOrDefault(device => device.Id == selectedId);
            }

            RefreshStatus.Visibility = Visibility.Collapsed;
            UpdateControls();
        }
        catch (Exception ex)
        {
            if (IsVisible)
            {
                RefreshStatus.Text = PairingError("Could not load mobile pairing.", ex);
                RefreshStatus.Visibility = Visibility.Visible;
            }
        }
    }

    private void UpdateControls()
    {
        bool hasDevices = _status is { Devices.Count: > 0 };
        PairingControls.IsEnabled = _status != null && !_operationPending;
        TailscaleAddress.Visibility = UseTailscale ? Visibility.Visible : Visibility.Collapsed;
        TailscaleAddress.Text = _status?.TailscaleAddress is { } address
            ? $"Tailscale address {address}"
            : "No Tailscale IPv4 address found. Connect Tailscale or select Direct IP.";
        DirectAddressPanel.Visibility = UseTailscale ? Visibility.Collapsed : Visibility.Visible;
        CreateCodeButton.IsEnabled = UseTailscale
            ? _status?.TailscaleAddress != null
            : IsIpv4(DirectAddress.Text.Trim());

        DevicesGroup.Visibility = _status != null ? Visibility.Visible : Visibility.Collapsed;
        NoDevicesText.Visibility = hasDevices ? Visibility.Collapsed : Visibility.Visible;
        DeviceList.Visibility = hasDevices ? Visibility.Visible : Visibility.Collapsed;
        RevokeButton.Visibility = hasDevices ? Visibility.Visible : Visibility.Collapsed;
        RevokeButton.IsEnabled = !_operationPending && DeviceList.SelectedItem is MobilePairingDevice;
    }

    private static bool IsIpv4(string text) => IPAddress.TryParse(text, out var address) &&
        address.AddressFamily == AddressFamily.InterNetwork && address.ToString() == text;

    private async void CreateCode(object sender, RoutedEventArgs e)
    {
        var mode = UseTailscale ? "tailscale" : "direct";
        var address = UseTailscale ? null : DirectAddress.Text.Trim();
        await RunOperationAsync("Creating pairing code…", "Could not create pairing code.", async () =>
        {
            var (invitation, image) = await Task.Run(async () =>
            {
                var invite = await _pairing.CreateInvitationAsync(mode, address).ConfigureAwait(false);
                using var stream = new MemoryStream(invite.QrPng, writable: false);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                return (invite, bitmap);
            });

            if (!IsVisible)
                return;

            _expiresAt = invitation.ExpiresAt;
            InvitationCode.Source = image;
            InvitationCode.Visibility = Visibility.Visible;
            InvitationStatus.Text = "Scan this code in the Android app.";
            InvitationEndpoint.Text = invitation.Endpoint;
            InvitationExpiry.Text = $"Expires at {invitation.ExpiresAt.ToLocalTime():t}";
            InvitationEndpoint.Visibility = Visibility.Visible;
            InvitationExpiry.Visibility = Visibility.Visible;
            InvitationPanel.Visibility = Visibility.Visible;
            UpdateInvitationExpiry();
        });
    }

    private void UpdateInvitationExpiry()
    {
        if (_expiresAt is not { } expiry || DateTime.UtcNow < expiry.ToUniversalTime())
            return;

        _expiresAt = null;
        InvitationCode.Source = null;
        InvitationCode.Visibility = Visibility.Collapsed;
        InvitationEndpoint.Visibility = Visibility.Collapsed;
        InvitationExpiry.Visibility = Visibility.Collapsed;
        InvitationStatus.Text = "Pairing code expired.";
    }

    private async void RevokeDevice(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not MobilePairingDevice device)
            return;

        if (MessageBox.Show(this, $"{device.Name} will need to pair again to see usage.",
                "Revoke device access?", MessageBoxButton.OKCancel, MessageBoxImage.Question,
                MessageBoxResult.Cancel) != MessageBoxResult.OK)
            return;

        await RunOperationAsync("Revoking access…", "Could not revoke access.",
            () => Task.Run(() => _pairing.RevokeDevice(device.Id)));
    }

    private async Task RunOperationAsync(string progress, string failure, Func<Task> action)
    {
        _operationPending = true;
        OperationStatus.Text = progress;
        UpdateControls();
        try
        {
            if (_refreshTask != null)
                await _refreshTask;
            if (!IsVisible)
                return;

            await action();
            if (IsVisible)
                OperationStatus.Text = "";
        }
        catch (Exception ex)
        {
            if (IsVisible)
                OperationStatus.Text = PairingError(failure, ex);
        }
        finally
        {
            _operationPending = false;
            if (IsVisible)
            {
                UpdateControls();
                Poll();
            }
        }
    }

    private static string PairingError(string description, Exception exception)
    {
        if (exception is MobilePairingException)
            return $"{description} {exception.Message}";

        Trace.TraceError("Mobile pairing failed: {0}", exception.GetType().Name);
        return description;
    }
}
