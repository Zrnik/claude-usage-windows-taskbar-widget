using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClaudeUsageWidget.Mobile;
using System.Text.Json.Serialization;
using ClaudeUsageWidgetProvider;

var mobileToken = Environment.GetEnvironmentVariable("AI_USAGE_WIDGET_MOBILE_TOKEN");
if (mobileToken is not null && !MobileRequest.IsValidToken(mobileToken))
{
    Console.Error.WriteLine("Mobile usage API disabled: AI_USAGE_WIDGET_MOBILE_TOKEN must be 64 hexadecimal characters.");
    mobileToken = null;
}

var runtime = new DaemonRuntime();
await using var pairing = new MobilePairingService(Path.Combine(XdgPaths.ConfigDir, "mobile"),
    runtime, Console.Error.WriteLine);
WebApplication? app = null;
var port = 0;

foreach (var candidatePort in DaemonRuntime.GetCandidatePorts())
{
    var candidate = BuildApplication(candidatePort, runtime, pairing);
    try
    {
        // Bind before doing potentially slow remote refreshes. If another local
        // application owns a candidate port, try the next port in the private range.
        await candidate.StartAsync();
        app = candidate;
        port = candidatePort;
        break;
    }
    catch (Exception ex) when (DaemonRuntime.IsAddressInUse(ex))
    {
        await candidate.DisposeAsync();
    }
}

if (app is null)
{
    Console.Error.WriteLine($"Cannot start AI Usage Widget daemon: all ports in {DaemonRuntime.PortRangeDescription} are in use.");
    return DaemonRuntime.AddressInUseExitCode;
}

await using var mobileApp = await MobileUsageApi.TryStartAsync(runtime, mobileToken);
try
{
    await pairing.StartExistingAsync();
}
catch (MobilePairingException ex)
{
    Console.Error.WriteLine(ex.Message);
}
await runtime.StartAsync(port, () => mobileApp is not null || pairing.HasActiveDevices);
await app.WaitForShutdownAsync();
return 0;

static WebApplication BuildApplication(int port, DaemonRuntime runtime, MobilePairingService pairing)
{
    var builder = WebApplication.CreateSlimBuilder();
    builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
    var app = builder.Build();

    app.MapGet("/health", () => Results.Ok(new { ok = true, app = "ai-usage-widget", version = DaemonRuntime.Version }));
    app.MapGet("/state", () => Results.Json(runtime.GetState(), DaemonRuntime.JsonOptions));
    app.MapGet("/settings", () => Results.Json(SettingsStore.Instance.ToSnapshot(includeSecrets: false), DaemonRuntime.JsonOptions));
    app.MapPost("/settings", (SettingsSnapshot settings) =>
    {
        var previous = SettingsStore.Instance.ToSnapshot();
        SettingsStore.Instance.Apply(settings);
        runtime.RequestStateChanged();
        runtime.RefreshAfterSettingsChange(previous);
        return Results.Json(SettingsStore.Instance.ToSnapshot(includeSecrets: false), DaemonRuntime.JsonOptions);
    });

    app.MapPost("/refresh/{service}", async (string service) =>
    {
        var ok = await runtime.RefreshAsync(service, force: true);
        return ok ? Results.Json(runtime.GetState(), DaemonRuntime.JsonOptions) : Results.BadRequest(new { error = "Unknown service" });
    });
    app.MapPost("/update", () =>
    {
        try
        {
            var started = LinuxPackageUpdater.Start(runtime);
            return Results.Json(
                new { status = started ? "started" : "already_running", updating = true },
                DaemonRuntime.JsonOptions,
                statusCode: StatusCodes.Status202Accepted);
        }
        catch (Exception ex)
        {
            return Results.Json(
                new { error = ex.Message },
                DaemonRuntime.JsonOptions,
                statusCode: StatusCodes.Status500InternalServerError);
        }
    });

    app.MapGet("/projects/toggl", FetchTogglProjectsAsync);
    app.MapGet("/projects/jira", FetchJiraProjectsAsync);
    app.MapGet("/users/jira", FetchJiraUsersAsync);
    app.MapGet("/runtime/port", () => Results.Text(port.ToString()));
    pairing.MapAdminRoutes(app);

    return app;
}

static async Task<IResult> FetchTogglProjectsAsync()
{
    try
    {
        using var client = new TogglApiClient();
        return Results.Json(await client.FetchProjectsAsync(), DaemonRuntime.JsonOptions);
    }
    catch (Exception ex)
    {
        return DaemonRuntime.UpstreamError("Toggl", ex);
    }
}

static async Task<IResult> FetchJiraProjectsAsync()
{
    try
    {
        using var client = new JiraApiClient();
        return Results.Json(await client.FetchProjectsAsync(), DaemonRuntime.JsonOptions);
    }
    catch (Exception ex)
    {
        return DaemonRuntime.UpstreamError("JIRA", ex);
    }
}

static async Task<IResult> FetchJiraUsersAsync()
{
    try
    {
        using var client = new JiraApiClient();
        return Results.Json(await client.FetchAssignableUsersAsync(), DaemonRuntime.JsonOptions);
    }
    catch (Exception ex)
    {
        return DaemonRuntime.UpstreamError("JIRA", ex);
    }
}

internal sealed class DaemonRuntime : IMobileUsageSource
{
    public const int AddressInUseExitCode = 78;
    private const int MobileHistoryDays = 14;
    private const int MobileHistoryMaxRecords = MobileHistoryDays * 24 * 6 + 1;
    private const int FirstPort = 43175;
    private const int LastPort = 43195;
    public const string PortRangeDescription = "127.0.0.1:43175-43195";
    public static readonly string Version =
        typeof(DaemonRuntime).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(DaemonRuntime).Assembly.GetName().Version?.ToString()
        ?? "0.0.0";
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly object _lock = new();
    private readonly SemaphoreSlim _accountsGate = new(1, 1);
    private readonly SemaphoreSlim _togglGate = new(1, 1);
    private readonly SemaphoreSlim _jiraGate = new(1, 1);
    private readonly List<(ClaudeApiClient Client, UsageData? Usage)> _accounts = new();
    private readonly TogglApiClient _toggl = new();
    private readonly JiraApiClient _jira = new();
    private TogglUsageData? _togglUsage;
    private JiraUsageData? _jiraUsage;
    private DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private Func<bool> _mobileUsageEnabled = static () => false;
    private long _stateVersion;
    private Timer? _claudeTimer;
    private Timer? _togglJiraTimer;

    public static IEnumerable<int> GetCandidatePorts()
    {
        var env = Environment.GetEnvironmentVariable("CLAUDE_USAGE_WIDGET_PORT");
        if (int.TryParse(env, out var port) && port is >= FirstPort and <= LastPort)
            yield return port;

        for (var candidate = FirstPort; candidate <= LastPort; candidate++)
        {
            if (candidate != port)
                yield return candidate;
        }
    }

    public static bool IsAddressInUse(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse })
                return true;
        }

        return false;
    }

    public static IResult UpstreamError(string service, Exception ex)
    {
        var message = ex switch
        {
            HttpRequestException http when http.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden =>
                $"Invalid {service} credentials",
            HttpRequestException http when (int?)http.StatusCode == 402 && service == "Toggl" =>
                "Toggl API rate limit exceeded (30/h)",
            TaskCanceledException =>
                $"{service} request timed out",
            _ => ex.Message
        };

        return Results.Json(new { error = message }, DaemonRuntime.JsonOptions, statusCode: StatusCodes.Status502BadGateway);
    }

    public async Task StartAsync(int port, Func<bool> mobileUsageEnabled)
    {
        _mobileUsageEnabled = mobileUsageEnabled;
        Directory.CreateDirectory(XdgPaths.RuntimeDir);
        File.WriteAllText(Path.Combine(XdgPaths.RuntimeDir, "port"), port.ToString());
        ReconcileAccounts();
        await RefreshClaudeCodexAsync(force: true);
        await RefreshTogglAsync(force: true);
        await RefreshJiraAsync(force: true);

        _claudeTimer = new Timer(async _ => await SafeRefresh(() => RefreshClaudeCodexAsync(force: false)),
            null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        _togglJiraTimer = new Timer(async _ =>
        {
            await SafeRefresh(() => RefreshTogglAsync(force: false));
            await SafeRefresh(() => RefreshJiraAsync(force: false));
        }, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    public WidgetState GetState()
    {
        var (updating, updateError) = LinuxPackageUpdater.GetStatus();
        lock (_lock)
        {
            return new WidgetState
            {
                Version = Version,
                StateVersion = _stateVersion,
                StartedAt = _startedAt,
                Updating = updating,
                UpdateError = updateError,
                Settings = SettingsStore.Instance.ToSnapshot(includeSecrets: false),
                Accounts = _accounts.Select(a => AccountState.From(a.Client, a.Usage)).ToList(),
                Toggl = TogglServiceState.From(_togglUsage, _toggl.LastError, _toggl.QuotaResetsAt),
                Jira = ServiceState<JiraUsageData>.From("jira", "JIRA", _jiraUsage, _jira.LastError),
                KnownLabels = SettingsStore.Instance.GetKnownLabels().Select(x => new KnownLabel(x.Label, x.Display)).ToList()
            };
        }
    }

    public Task<MobileUsageSnapshot> GetUsageAsync(byte[] token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(GetMobileUsage(token));
    }

    private MobileUsageSnapshot GetMobileUsage(byte[] token)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            return new MobileUsageSnapshot(_accounts.Select(account =>
            {
                var (client, usage) = account;
                var service = client.AccountService.ToString().ToLowerInvariant();
                var key = Encoding.UTF8.GetBytes($"{service}:{client.AccountKey}");
                var id = Convert.ToHexString(HMACSHA256.HashData(token, key));
                var limits = usage?.Limits.Where(limit => double.IsFinite(limit.Utilization)).Select(limit =>
                    new MobileLimit(limit.Label, RateLimitEntry.FormatDisplayLabel(limit.Label),
                        Math.Clamp(limit.Utilization, 0, 100), limit.ResetsAt)).ToList() ?? [];
                return new MobileAccount(
                    id,
                    service,
                    client.LastError is not null,
                    limits,
                    GetMobileHistory(client.AccountKey, limits, now));
            }).ToList(), GetMobileTogglUsage());
        }
    }

    private static IReadOnlyList<MobileHistoryRecord> GetMobileHistory(string? accountKey,
        IReadOnlyList<MobileLimit> limits, DateTime now)
    {
        if (string.IsNullOrEmpty(accountKey) || limits.Count == 0)
            return [];

        var activeLabels = limits.Select(limit => limit.Label).ToHashSet(StringComparer.Ordinal);
        var cutoff = now.AddDays(-MobileHistoryDays);
        var history = new List<MobileHistoryRecord>();
        foreach (var record in UsageHistoryStore.Instance.GetHistory(accountKey))
        {
            if (record?.Limits == null || !DateTime.TryParseExact(record.Timestamp, "yyyy-MM-dd'T'HH:mm:ss'Z'",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var timestamp) || timestamp < cutoff || timestamp > now)
                continue;

            var values = record.Limits.Where(limit => activeLabels.Contains(limit.Key) && double.IsFinite(limit.Value))
                .ToDictionary(limit => limit.Key, limit => limit.Value, StringComparer.Ordinal);
            if (values.Count > 0)
                history.Add(new MobileHistoryRecord(timestamp, values));
        }

        return history.OrderBy(record => record.Timestamp).TakeLast(MobileHistoryMaxRecords).ToList();
    }

    private MobileTogglUsage? GetMobileTogglUsage()
    {
        if (string.IsNullOrWhiteSpace(SettingsStore.Instance.TogglApiKey) ||
            _togglUsage is not { } usage || !IsCurrentTogglMonth(usage) ||
            !double.IsFinite(usage.EarnedCzk) || !double.IsFinite(usage.TargetCzk))
            return null;

        var monthStart = usage.MonthStart;
        var days = usage.DailyBreakdown?.Where(day => day != null && double.IsFinite(day.EarnedCzk) &&
                day.Date.Year == monthStart.Year && day.Date.Month == monthStart.Month)
            .OrderBy(day => day.Date)
            .Select(day => new MobileDayEarnings(day.Date, day.EarnedCzk))
            .ToList() ?? [];

        var now = DateTimeOffset.Now;
        var today = usage.DailyBreakdown?.FirstOrDefault(day => day?.Date.LocalDateTime.Date == now.Date)?.Hours ?? 0;
        double? todayHours = double.IsFinite(today) && today >= 0 ? today : null;
        // The Plasma panel counts today as a full weekday.
        var todayStart = new DateTimeOffset(now.Date, usage.MonthResetsAt.Offset);
        var remainingWorkdays = usage.MonthResetsAt > now
            ? Pace.CountWorkingDays(todayStart, usage.MonthResetsAt.AddDays(-1))
            : 0;
        var dailyTargetHours = Pace.RequiredTogglHoursPerDay(usage, remainingWorkdays) ?? 8.0;
        return new MobileTogglUsage(usage.EarnedCzk, usage.TargetCzk, monthStart, days, todayHours, dailyTargetHours)
        {
            Details = MobileTogglProjection.GetDetails(usage, now)
        };
    }

    private static bool IsCurrentTogglMonth(TogglUsageData usage)
    {
        var now = DateTimeOffset.Now;
        return usage.MonthStart.Year == now.Year && usage.MonthStart.Month == now.Month;
    }

    public async Task<bool> RefreshAsync(string service, bool force)
    {
        switch (service.ToLowerInvariant())
        {
            case "claude":
                await RefreshClaudeCodexAsync(force, ServiceType.Claude);
                return true;
            case "codex":
                await RefreshClaudeCodexAsync(force, ServiceType.Codex);
                return true;
            case "antigravity":
                await RefreshClaudeCodexAsync(force, ServiceType.Antigravity);
                return true;
            case "accounts":
                await RefreshClaudeCodexAsync(force, null);
                return true;
            case "toggl":
                await RefreshTogglAsync(force);
                return true;
            case "jira":
                await RefreshJiraAsync(force);
                return true;
            case "all":
                await RefreshClaudeCodexAsync(force, null);
                await RefreshTogglAsync(force);
                await RefreshJiraAsync(force);
                return true;
            default:
                return false;
        }
    }

    public void RequestStateChanged()
    {
        lock (_lock) _stateVersion++;
    }

    public void OnDevicePaired() => _ = SafeRefresh(() => RefreshClaudeCodexAsync(force: false));

    public void RefreshAfterSettingsChange(SettingsSnapshot previous)
    {
        var current = SettingsStore.Instance.ToSnapshot();

        if (!previous.ShowClaude && current.ShowClaude)
            _ = SafeRefresh(() => RefreshClaudeCodexAsync(force: true, ServiceType.Claude));

        if (!previous.ShowCodex && current.ShowCodex)
            _ = SafeRefresh(() => RefreshClaudeCodexAsync(force: true, ServiceType.Codex));

        if (!previous.ShowAntigravity && current.ShowAntigravity)
            _ = SafeRefresh(() => RefreshClaudeCodexAsync(force: true, ServiceType.Antigravity));

        if (TogglSettingsChanged(previous, current) && current.ShowToggl)
            _ = SafeRefresh(() => RefreshTogglAsync(force: true));

        if (JiraSettingsChanged(previous, current) && current.ShowJira)
            _ = SafeRefresh(() => RefreshJiraAsync(force: true));
    }

    private void ReconcileAccounts()
    {
        var discovered = CredentialStore.LoadAllAccounts()
            .Where(a => a.Service is ServiceType.Claude or ServiceType.Codex or ServiceType.Antigravity)
            .ToList();

        lock (_lock)
        {
            var remainingExisting = _accounts.ToList();
            var reconciled = new List<(ClaudeApiClient Client, UsageData? Usage)>(discovered.Count);
            var changed = false;

            foreach (var account in discovered)
            {
                var key = CredentialStore.GetAccountKey(account);
                var existingIdx = remainingExisting.FindIndex(e =>
                    e.Client.AccountService == account.Service &&
                    string.Equals(e.Client.AccountKey, key, StringComparison.Ordinal));

                if (existingIdx >= 0)
                {
                    reconciled.Add(remainingExisting[existingIdx]);
                    remainingExisting.RemoveAt(existingIdx);
                }
                else
                {
                    reconciled.Add((new ClaudeApiClient(account), null));
                    changed = true;
                }
            }

            if (remainingExisting.Count > 0)
            {
                changed = true;
                foreach (var (removedClient, _) in remainingExisting)
                    removedClient.Dispose();
            }

            if (changed || reconciled.Count != _accounts.Count)
            {
                _accounts.Clear();
                _accounts.AddRange(reconciled);
                _stateVersion++;
            }
        }
    }

    private static bool IsServiceShown(ServiceType service, SettingsSnapshot settings) => service switch
    {
        ServiceType.Claude => settings.ShowClaude,
        ServiceType.Codex => settings.ShowCodex,
        ServiceType.Antigravity => settings.ShowAntigravity,
        _ => true
    };

    private async Task RefreshClaudeCodexAsync(bool force, ServiceType? targetService = null)
    {
        await _accountsGate.WaitAsync();
        try
        {
            if (force)
                CredentialStore.InvalidateWslCache();

            ReconcileAccounts();

            var settings = SettingsStore.Instance.ToSnapshot(includeSecrets: false);
            List<(ClaudeApiClient Client, UsageData? Usage)> snapshot;
            lock (_lock) snapshot = _accounts.ToList();

            var anyUpdated = false;
            for (var i = 0; i < snapshot.Count; i++)
            {
                var (client, previous) = snapshot[i];
                if (targetService.HasValue && client.AccountService != targetService.Value)
                    continue;
                if (!targetService.HasValue && !_mobileUsageEnabled() && !IsServiceShown(client.AccountService, settings))
                    continue;

                var usage = await client.GetUsageAsync(force);
                if (usage != null)
                {
                    SettingsStore.Instance.RegisterKnownLabels(client.AccountService, usage);
                    UsageHistoryStore.Instance.Append(client.AccountKey, usage);
                    snapshot[i] = (client, usage);
                }
                else
                {
                    snapshot[i] = (client, previous);
                }
                anyUpdated = true;
            }

            if (anyUpdated)
            {
                lock (_lock)
                {
                    _accounts.Clear();
                    _accounts.AddRange(snapshot);
                    _stateVersion++;
                }
            }
        }
        finally
        {
            _accountsGate.Release();
        }
    }

    private async Task RefreshTogglAsync(bool force)
    {
        await _togglGate.WaitAsync();
        try
        {
            var usage = await _toggl.GetUsageAsync(force);
            lock (_lock)
            {
                if (usage != null)
                {
                    _togglUsage = usage;
                    if (IsCurrentTogglMonth(usage))
                    {
                        TogglHistoryStore.Instance.Append(usage);
                        TogglHistoryStore.Instance.SaveSnapshot(usage);
                    }
                }
                _stateVersion++;
            }
        }
        finally
        {
            _togglGate.Release();
        }
    }

    private async Task RefreshJiraAsync(bool force)
    {
        await _jiraGate.WaitAsync();
        try
        {
            var usage = await _jira.GetUsageAsync(force);
            lock (_lock)
            {
                if (usage != null)
                {
                    _jiraUsage = usage;
                    JiraHistoryStore.Instance.Append(usage);
                }
                _stateVersion++;
            }
        }
        finally
        {
            _jiraGate.Release();
        }
    }

    private static async Task SafeRefresh(Func<Task> refresh)
    {
        try { await refresh(); }
        catch { }
    }

    private static bool TogglSettingsChanged(SettingsSnapshot previous, SettingsSnapshot current) =>
        previous.ShowToggl != current.ShowToggl ||
        previous.TogglApiKey != current.TogglApiKey ||
        previous.TogglMonthlyTargetCzk != current.TogglMonthlyTargetCzk ||
        previous.WorkdayStartHour != current.WorkdayStartHour ||
        previous.WorkdayEndHour != current.WorkdayEndHour ||
        !DictionaryEquals(previous.TogglProjectRates, current.TogglProjectRates);

    private static bool JiraSettingsChanged(SettingsSnapshot previous, SettingsSnapshot current) =>
        previous.ShowJira != current.ShowJira ||
        previous.JiraUrl != current.JiraUrl ||
        previous.JiraEmail != current.JiraEmail ||
        previous.JiraApiToken != current.JiraApiToken ||
        previous.JiraProjectKey != current.JiraProjectKey ||
        !SetEquals(previous.JiraDeveloperAccountIds, current.JiraDeveloperAccountIds);

    private static bool DictionaryEquals<TKey, TValue>(
        IReadOnlyDictionary<TKey, TValue> a,
        IReadOnlyDictionary<TKey, TValue> b)
        where TKey : notnull
    {
        if (a.Count != b.Count) return false;
        var comparer = EqualityComparer<TValue>.Default;
        foreach (var (key, value) in a)
        {
            if (!b.TryGetValue(key, out var other) || !comparer.Equals(value, other))
                return false;
        }
        return true;
    }

    private static bool SetEquals(IReadOnlyCollection<string> a, IReadOnlyCollection<string> b) =>
        a.Count == b.Count && new HashSet<string>(a, StringComparer.Ordinal).SetEquals(b);
}

internal static class LinuxPackageUpdater
{
    private const string UpdaterPath = "/usr/bin/ai-usage-widget-update";
    private static readonly object Gate = new();
    private static bool _isUpdating;
    private static string? _lastError;

    public static (bool Updating, string? LastError) GetStatus()
    {
        lock (Gate) return (_isUpdating, _lastError);
    }

    public static bool Start(DaemonRuntime runtime)
    {
        if (!File.Exists(UpdaterPath))
            throw new FileNotFoundException("CI updater is not installed.", UpdaterPath);

        lock (Gate)
        {
            if (_isUpdating)
                return false;

            _isUpdating = true;
            _lastError = null;
        }

        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        if (File.Exists("/usr/bin/systemd-run") &&
            Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } xdg &&
            File.Exists(Path.Combine(xdg, "bus")))
        {
            info.FileName = "/usr/bin/systemd-run";
            info.ArgumentList.Add("--user");
            info.ArgumentList.Add("--scope");
            info.ArgumentList.Add(UpdaterPath);
        }
        else
        {
            info.FileName = UpdaterPath;
        }

        Process proc;
        try
        {
            proc = Process.Start(info) ?? throw new InvalidOperationException("Failed to start update process.");
        }
        catch (Exception ex)
        {
            lock (Gate)
            {
                _isUpdating = false;
                _lastError = ex.Message;
            }
            runtime.RequestStateChanged();
            throw;
        }

        try { proc.StandardInput.Close(); } catch { }
        runtime.RequestStateChanged();
        _ = MonitorAsync(proc, runtime);
        return true;
    }

    private static async Task MonitorAsync(Process proc, DaemonRuntime runtime)
    {
        using var _ = proc;
        string? error = null;
        Task<string>? stdoutTask = null;
        Task<string>? stderrTask = null;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            if (proc.ExitCode != 0)
            {
                var detail = LastNonEmptyLine(stderr) ?? LastNonEmptyLine(stdout);
                error = !string.IsNullOrEmpty(detail)
                    ? (detail.Length <= 160 ? detail : detail[..160])
                    : $"Update failed (exit code {proc.ExitCode})";
            }
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            if (stdoutTask != null && stderrTask != null)
            {
                try { await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
            }
            error = "Update timed out after 10 minutes";
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        finally
        {
            lock (Gate)
            {
                _isUpdating = false;
                _lastError = error;
            }
            runtime.RequestStateChanged();
        }
    }

    private static string? LastNonEmptyLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length > 0)
                return trimmed;
        }

        return null;
    }
}

internal sealed record KnownLabel(string Label, string Display);

internal sealed class WidgetState
{
    public string Version { get; set; } = "";
    public long StateVersion { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public bool Updating { get; set; }
    public string? UpdateError { get; set; }
    public SettingsSnapshot Settings { get; set; } = new();
    public List<AccountState> Accounts { get; set; } = [];
    public TogglServiceState Toggl { get; set; } = new();
    public ServiceState<JiraUsageData> Jira { get; set; } = new();
    public List<KnownLabel> KnownLabels { get; set; } = [];
}

internal sealed class AccountState
{
    public string Service { get; set; } = "";
    public string AccountKey { get; set; } = "";
    public string CredentialPath { get; set; } = "";
    public UsageData? Usage { get; set; }
    public string? LastError { get; set; }
    public IReadOnlyList<HistoryRecord> History { get; set; } = [];

    public static AccountState From(ClaudeApiClient client, UsageData? usage) => new()
    {
        Service = client.AccountService.ToString().ToLowerInvariant(),
        AccountKey = client.AccountKey ?? "",
        CredentialPath = client.CredentialPath,
        Usage = usage,
        LastError = client.LastError,
        History = client.AccountKey != null ? UsageHistoryStore.Instance.GetHistory(client.AccountKey) : []
    };
}

internal class ServiceState<T>
{
    public string Service { get; set; } = "";
    public string Label { get; set; } = "";
    public T? Usage { get; set; }
    public string? LastError { get; set; }
    public object? History { get; set; }
    public bool HasCachedData => Usage != null;

    public static ServiceState<T> From(string service, string label, T? usage, string? error) => new()
    {
        Service = service,
        Label = label,
        Usage = usage,
        LastError = error,
        History = service == "jira" ? JiraHistoryStore.Instance.GetLastDays(30) : null
    };
}

internal sealed class TogglServiceState : ServiceState<TogglUsageData>
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? QuotaResetsAt { get; set; }

    public static TogglServiceState From(TogglUsageData? usage, string? error, DateTimeOffset? quotaResetsAt) => new()
    {
        Service = "toggl",
        Label = "Toggl Track",
        Usage = usage,
        LastError = error,
        History = null,
        QuotaResetsAt = !string.IsNullOrEmpty(error) && quotaResetsAt is { } resetAt && resetAt > DateTimeOffset.UtcNow
            ? resetAt
            : null
    };
}
