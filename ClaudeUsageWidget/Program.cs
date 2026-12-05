using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using ClaudeUsageWidget.Mobile;

namespace ClaudeUsageWidgetProvider;

internal class App : Application
{
    private Mutex? _mutex;
    private Task? _mobileStartup;
    internal MobilePairingService MobilePairing { get; private set; } = null!;

    [DllImport("user32.dll")]
    private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void SetCurrentProcessExplicitAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string appId);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [STAThread]
    static void Main(string[] args)
    {
        WriteCrashLog("started");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            WriteCrashLog("[AppDomain] " + e.ExceptionObject?.ToString());

        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteCrashLog("[UnobservedTask] " + e.Exception?.ToString());
            e.SetObserved();
        };

        var app = new App();
        app.DispatcherUnhandledException += (_, e) =>
        {
            WriteCrashLog("[Dispatcher] " + e.Exception?.ToString());
            e.Handled = true;
        };
        app.Run();
    }

    private static void WriteCrashLog(string? message)
    {
        try
        {
            var exePath = Environment.ProcessPath ?? "";
            var logPath = Path.ChangeExtension(exePath, ".log");
            var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}]{Environment.NewLine}{message}{Environment.NewLine}{Environment.NewLine}";
            File.AppendAllText(logPath, entry);
        }
        catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try { SetCurrentProcessExplicitAppUserModelId("ClaudeUsageWidget"); } catch { }
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                @"Software\Classes\AppUserModelId\ClaudeUsageWidget");
            key.SetValue("DisplayName", "Claude Usage Widget");
        }
        catch { }

        _mutex = new Mutex(initiallyOwned: true, "Local\\ClaudeUsageWidget", out bool createdNew);
        if (!createdNew)
        {
            // Předchozí instance běží — zabij ji
            var currentId = Environment.ProcessId;
            var exeName = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "");
            foreach (var p in Process.GetProcessesByName(exeName))
            {
                if (p.Id == currentId) continue;
                try { p.Kill(); p.WaitForExit(2000); } catch { }
            }
            // Předchozí instance je mrtvá — získej Mutex
            try { _mutex.WaitOne(3000); }
            catch (AbandonedMutexException) { /* ok — předchozí crashla, Mutex je náš */ }
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Toggl client — jen pokud je v Settings zadaný API key (žádné WSL/HTTP volání)
        TogglApiClient? togglClient = null;
        if (!string.IsNullOrWhiteSpace(SettingsStore.Instance.TogglApiKey))
            togglClient = new TogglApiClient();

        // Migrate history from %AppData% to %ProgramData% (persists across reinstalls)
        UsageHistoryStore.Instance.MigrateFromAppData();

        var clients = new List<ClaudeApiClient>();
        Exit += (_, _) =>
        {
            foreach (var c in clients) c.Dispose();
            togglClient?.Dispose();
        };

        var primaryHwnd = FindWindow("Shell_TrayWnd", null);

        // Okno UKÁZAT IHNED — bez Claude účtů. Credential loading volá wsl.exe (1-5s cold start),
        // synchronní načtení by zdrželo zobrazení widgetu o několik sekund.
        var mobileUsage = new WindowsMobileUsageSource(() =>
        {
            if (!Dispatcher.HasShutdownStarted)
            {
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (MainWindow is MainWindow window)
                        _ = window.RefreshAfterMobilePairingAsync();
                }, DispatcherPriority.Background);
            }
        });
        var mobileStorage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ClaudeUsageWidget", "mobile-pairing");
        MobilePairing = new MobilePairingService(mobileStorage, mobileUsage, WriteCrashLog);

        var primaryWindow = new MainWindow(togglClient, primaryHwnd, isPrimary: true,
            mobileUsage: mobileUsage, hasActiveMobileDevices: () => MobilePairing.HasActiveDevices);
        MainWindow = primaryWindow;
        primaryWindow.Show();
        _mobileStartup = Task.Run(async () =>
        {
            try
            {
                await MobilePairing.StartExistingAsync().ConfigureAwait(false);
                if (MobilePairing.HasActiveDevices)
                    mobileUsage.OnDevicePaired();
            }
            catch (Exception ex)
            {
                WriteCrashLog("Mobile pairing startup failed: " + ex);
            }
        });

        var secondaryWindows = new List<MainWindow>();
        EnumWindows((hwnd, _) =>
        {
            var sb = new StringBuilder(64);
            GetClassName(hwnd, sb, 64);
            if (sb.ToString() == "Shell_SecondaryTrayWnd")
            {
                var sw = new MainWindow(togglClient, hwnd, isPrimary: false);
                sw.Show();
                secondaryWindows.Add(sw);
            }
            return true;
        }, IntPtr.Zero);

        // Asynchronní načtení credentials → push do všech oken
        _ = Task.Run(async () =>
        {
            List<AccountInfo> accounts;
            try
            {
                accounts = CredentialStore.LoadAllAccounts();
                WriteCrashLog($"LoadAllAccounts: {accounts.Count} accounts ({string.Join(", ", accounts.Select(a => $"{a.Service}/{a.Label}"))})");
            }
            catch (Exception ex)
            {
                WriteCrashLog("LoadAllAccounts FAILED: " + ex);
                accounts = [];
            }
            if (accounts.Count == 0)
                accounts.Add(new AccountInfo(ServiceType.Claude, new OAuthCredential(), "no-credentials"));

            await Dispatcher.InvokeAsync(() =>
            {
                clients.AddRange(accounts.Select(a => new ClaudeApiClient(a)));

                // Migrate orphaned history (po načtení účtů)
                var activeKeys = clients.Select(c => c.AccountKey).OfType<string>().ToList();
                foreach (var client in clients)
                    if (client.AccountKey != null)
                        UsageHistoryStore.Instance.MigrateOrphanedHistory(client.AccountKey, activeKeys);

                _ = primaryWindow.AddAccountsAsync(clients);
                foreach (var sw in secondaryWindows)
                    _ = sw.AddAccountsAsync(clients);
            });
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_mobileStartup is { } startup)
        {
            var stopMobile = Task.Run(async () =>
            {
                try
                {
                    await startup.ConfigureAwait(false);
                    await MobilePairing.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    WriteCrashLog("Mobile pairing shutdown failed: " + ex);
                }
            });
            if (!stopMobile.Wait(TimeSpan.FromSeconds(4)))
                WriteCrashLog("Mobile pairing shutdown timed out.");
        }

        _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}

internal static class TimeFormatter
{
    internal static string FormatResetTime(DateTimeOffset resetTime)
    {
        var remaining = resetTime - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) return "now";
        if (remaining.TotalHours >= 1)
            return $"in {(int)remaining.TotalHours}h {remaining.Minutes}m";
        return $"in {remaining.Minutes}m";
    }
}
