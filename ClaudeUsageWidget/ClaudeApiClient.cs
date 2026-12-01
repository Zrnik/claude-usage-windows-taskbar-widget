using System.Text.Json.Nodes;

namespace ClaudeUsageWidgetProvider;

public sealed class RateLimitEntry
{
    public string Label { get; set; } = "";
    public double Utilization { get; set; }
    public DateTimeOffset ResetsAt { get; set; }

    public static bool HasValidReset(DateTimeOffset resetsAt) =>
        resetsAt > DateTimeOffset.UnixEpoch.AddDays(1);

    public static string FormatDisplayLabel(string apiLabel)
    {
        if (string.IsNullOrEmpty(apiLabel)) return "";
        switch (apiLabel.ToLowerInvariant())
        {
            case "gemini-5h": return "GEMINI 5H";
            case "gemini-weekly":
            case "gemini-7d": return "GEMINI 7D";
            case "3p-5h": return "CLAUDE/GPT 5H";
            case "3p-weekly":
            case "3p-7d": return "CLAUDE/GPT 7D";
        }

        var parts = apiLabel.Split('-');
        if (parts.Length >= 2 && parts[^1].Equals("weekly", StringComparison.OrdinalIgnoreCase))
            return string.Join(" ", parts[..^1]).ToUpperInvariant() + " 7D";
        return parts.Length >= 2 ? parts[^1].ToUpperInvariant() : apiLabel.ToUpperInvariant();
    }
}

public sealed class UsageData
{
    public List<RateLimitEntry> Limits { get; set; } = [];
    public double? SpendUsed { get; set; }
    public double? SpendLimit { get; set; }
    public double? RemainingCredits { get; set; }
}

internal sealed class ClaudeApiClient : IDisposable
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private readonly object _credLock = new();
    private readonly SemaphoreSlim _antigravityGate = new(1, 1);
    private DateTimeOffset _lastFetchTime = DateTimeOffset.MinValue;
    private UsageData? _cachedUsage;
    private List<OAuthCredential> _credentials = [];
    private int _credentialIndex;
    private bool _noReload;
    private readonly ServiceType _service;

    private OAuthCredential? _credential
    {
        get
        {
            lock (_credLock)
                return _credentialIndex >= 0 && _credentialIndex < _credentials.Count ? _credentials[_credentialIndex] : null;
        }
    }
    private readonly string? _accountKey;

    internal ClaudeApiClient() { }

    internal ClaudeApiClient(AccountInfo account)
    {
        _service = account.Service;
        if (_service == ServiceType.Antigravity)
        {
            _credentials = account.Candidates is { Count: > 0 }
                ? account.Candidates.ToList()
                : [account.Credential];
            _fetchInterval = TimeSpan.FromMinutes(5);
        }
        else
        {
            _credentials = [account.Credential];
        }
        _credentialIndex = 0;
        _noReload = true;
        _accountKey = CredentialStore.GetAccountKey(account);
    }

    public ServiceType AccountService => _service;
    public string? AccountKey => _accountKey;

    public string CredentialPath => _credential?.SourcePath ?? "";
    public string? LastError { get; private set; }

    private static readonly TimeSpan DefaultFetchInterval = TimeSpan.FromSeconds(60);
    private TimeSpan _fetchInterval = DefaultFetchInterval;

    public async Task<UsageData?> GetUsageAsync(bool forceRefresh = false)
    {
        if (_service == ServiceType.Antigravity)
            return await GetAntigravityUsageAsync(forceRefresh);

        // Reload credentials from disk on each fresh attempt so changes (add/remove file) take effect immediately
        if (_credentialIndex == 0 && !_noReload)
            _credentials = CredentialStore.LoadAllCredentials();

        if (_credential == null)
        {
            LastError = "No credentials found";
            return null;
        }

        if (!forceRefresh && _cachedUsage != null &&
            DateTimeOffset.UtcNow - _lastFetchTime < _fetchInterval)
        {
            return _cachedUsage;
        }

        if (_credential.IsExpired)
        {
            if (!await RefreshTokenAsync())
            {
                // Refresh failed — maybe Claude CLI externally refreshed the token on disk
                var sourcePath = _credential?.SourcePath;
                if (!string.IsNullOrEmpty(sourcePath))
                {
                    var freshCred = CredentialStore.LoadCredentialFromPath(sourcePath);
                    if (freshCred != null && !freshCred.IsExpired &&
                        freshCred.AccessToken != _credential!.AccessToken)
                    {
                        _credentials[_credentialIndex] = freshCred;
                        // Fall through to attempt fetch with fresh token
                    }
                    else
                    {
                        LastError = "Token expired and refresh failed";
                        return _cachedUsage;
                    }
                }
                else
                {
                    LastError = "Token expired and refresh failed";
                    return _cachedUsage;
                }
            }
        }

        try
        {
            var usage = await FetchWithRetryAsync();
            if (usage != null)
            {
                LastError = null;
                _cachedUsage = usage;
                _lastFetchTime = DateTimeOffset.UtcNow;
            }
            else if (_cachedUsage == null)
            {
                LastError ??= "No usage data available";
            }
            return _cachedUsage;
        }
        catch (UnauthorizedAccessException)
        {
            // Try refresh first
            if (await RefreshTokenAsync())
            {
                try
                {
                    var usage = await FetchUsageAsync();
                    if (usage != null)
                    {
                        LastError = null;
                        _cachedUsage = usage;
                        _lastFetchTime = DateTimeOffset.UtcNow;
                    }
                    return _cachedUsage;
                }
                catch { }
            }

            // Refresh failed — re-read credentials from disk
            var sourcePath = _credential?.SourcePath;
            if (!string.IsNullOrEmpty(sourcePath))
            {
                var freshCred = CredentialStore.LoadCredentialFromPath(sourcePath);
                if (freshCred != null && freshCred.AccessToken != _credential!.AccessToken)
                {
                    _credentials[_credentialIndex] = freshCred;
                    return await GetUsageAsync(forceRefresh: true);
                }
            }

            LastError = "Invalid credentials — re-login with Claude CLI";
            return _cachedUsage;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return _cachedUsage;
        }
    }

    private async Task<UsageData?> GetAntigravityUsageAsync(bool forceRefresh)
    {
        if (!forceRefresh && _cachedUsage != null &&
            DateTimeOffset.UtcNow - _lastFetchTime < _fetchInterval)
        {
            return _cachedUsage;
        }

        await _antigravityGate.WaitAsync();
        try
        {
            if (!forceRefresh && _cachedUsage != null &&
                DateTimeOffset.UtcNow - _lastFetchTime < _fetchInterval)
            {
                return _cachedUsage;
            }

            if (forceRefresh)
            {
                var fresh = await Task.Run(() =>
                {
                    AntigravityCliRunner.InvalidateCache();
                    return AntigravityCliRunner.DiscoverCandidates();
                });
                lock (_credLock)
                {
                    _credentials = fresh;
                    _credentialIndex = 0;
                }
            }

            List<OAuthCredential> candidates;
            lock (_credLock)
                candidates = _credentials.ToList();

            if (candidates.Count == 0)
            {
                LastError = "Antigravity CLI (agy) not found";
                return _cachedUsage;
            }

            var (usage, usedSource, error) = await AntigravityCliRunner.FetchUsageAsync(candidates);
            if (!string.IsNullOrEmpty(usedSource))
            {
                lock (_credLock)
                {
                    var idx = _credentials.FindIndex(c => c.SourcePath == usedSource);
                    if (idx >= 0) _credentialIndex = idx;
                }
            }

            if (usage != null)
            {
                LastError = null;
                _cachedUsage = usage;
                _lastFetchTime = DateTimeOffset.UtcNow;
                return _cachedUsage;
            }

            LastError = error ?? "Failed to fetch Antigravity usage";
            return _cachedUsage;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return _cachedUsage;
        }
        finally
        {
            _antigravityGate.Release();
        }
    }

    private static bool IsTransient(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException;

    private async Task<UsageData?> FetchWithRetryAsync()
    {
        const int maxRetries = 2;
        for (int attempt = 0; attempt < maxRetries; attempt++)
        {
            try
            {
                return await FetchUsageAsync();
            }
            catch (Exception ex) when (IsTransient(ex) && attempt < maxRetries - 1)
            {
                await Task.Delay(TimeSpan.FromSeconds(5 * (attempt + 1)));
            }
        }
        return await FetchUsageAsync(); // last attempt — let it throw
    }

    private async Task<UsageData?> FetchUsageAsync()
    {
        if (_service == ServiceType.Codex)
            return await FetchCodexUsageAsync();

        return await FetchFromRateLimitHeadersAsync();
    }

    private async Task<UsageData?> FetchFromRateLimitHeadersAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "https://api.anthropic.com/v1/messages");
        request.Headers.Add("Authorization", $"Bearer {_credential!.AccessToken}");
        request.Headers.Add("anthropic-beta", "oauth-2025-04-20");
        request.Headers.Add("anthropic-version", "2023-06-01");
        request.Content = new StringContent(
            """{"model":"claude-haiku-4-5-20251001","max_tokens":1,"messages":[{"role":"user","content":"."}]}""",
            System.Text.Encoding.UTF8, "application/json");

        var response = await Http.SendAsync(request);

        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized
                                  or System.Net.HttpStatusCode.Forbidden)
            throw new UnauthorizedAccessException($"{(int)response.StatusCode} {response.StatusCode} — invalid or expired credentials");

        response.EnsureSuccessStatusCode();

        var limits = new List<RateLimitEntry>();

        // Parse unified rate limit headers
        string[] windows = ["5h", "7d"];
        foreach (var window in windows)
        {
            var utilHeader = $"anthropic-ratelimit-unified-{window}-utilization";
            var resetHeader = $"anthropic-ratelimit-unified-{window}-reset";

            if (response.Headers.TryGetValues(utilHeader, out var utilValues))
            {
                var utilStr = utilValues.FirstOrDefault();
                if (double.TryParse(utilStr, System.Globalization.CultureInfo.InvariantCulture, out var util))
                {
                    var resetsAt = DateTimeOffset.UtcNow;
                    if (response.Headers.TryGetValues(resetHeader, out var resetValues))
                    {
                        var resetStr = resetValues.FirstOrDefault();
                        if (long.TryParse(resetStr, out var resetUnix))
                            resetsAt = DateTimeOffset.FromUnixTimeSeconds(resetUnix);
                    }

                    limits.Add(new RateLimitEntry
                    {
                        Label = $"unified-{window}",
                        Utilization = util * 100.0,
                        ResetsAt = resetsAt
                    });
                }
            }
        }

        if (limits.Count == 0) return null;
        return new UsageData { Limits = limits };
    }

    private async Task<UsageData?> FetchCodexUsageAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            "https://chatgpt.com/backend-api/wham/usage");
        request.Headers.Add("Authorization", $"Bearer {_credential!.AccessToken}");
        request.Headers.Add("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/145.0.0.0 Safari/537.36");
        request.Headers.Add("oai-client-build-number", "5146072");
        request.Headers.Add("oai-language", "en-US");
        request.Headers.Add("Referer", "https://chatgpt.com/codex/settings/usage");
        request.Headers.Add("sec-fetch-mode", "cors");
        request.Headers.Add("sec-fetch-site", "same-origin");

        var response = await Http.SendAsync(request);

        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized
                                  or System.Net.HttpStatusCode.Forbidden)
            throw new UnauthorizedAccessException($"{(int)response.StatusCode} {response.StatusCode} — invalid or expired credentials");

        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync();
        var doc = JsonNode.Parse(json);
        if (doc == null) return null;

        var limits = new List<RateLimitEntry>();

        // Labels derivované z response — žádné hardcoded "5h"/"7d", používáme limit_window_seconds.
        AddRateLimit(limits, doc["rate_limit"], "session");
        AddRateLimit(limits, doc["code_review_rate_limit"], "review");

        // Per-model limity (např. GPT-5.3-Codex-Spark) — name přímo z response.
        if (doc["additional_rate_limits"] is JsonArray extras)
        {
            foreach (var item in extras)
            {
                var name = item?["limit_name"]?.GetValue<string>() ?? "extra";
                AddRateLimit(limits, item?["rate_limit"], name);
            }
        }

        static void AddRateLimit(List<RateLimitEntry> list, JsonNode? rl, string baseLabel)
        {
            if (rl == null) return;
            AddWindow(list, rl["primary_window"], baseLabel);
            AddWindow(list, rl["secondary_window"], baseLabel);
        }

        static void AddWindow(List<RateLimitEntry> list, JsonNode? window, string baseLabel)
        {
            if (window == null) return;
            var seconds = window["limit_window_seconds"]?.GetValue<long>() ?? 0;
            var windowLabel = seconds switch
            {
                0 => "",
                _ when seconds % 86400 == 0 => $"{seconds / 86400}d",
                _ when seconds % 3600 == 0 => $"{seconds / 3600}h",
                _ when seconds % 60 == 0 => $"{seconds / 60}m",
                _ => $"{seconds}s"
            };
            list.Add(new RateLimitEntry
            {
                Label = string.IsNullOrEmpty(windowLabel) ? baseLabel : $"{baseLabel}-{windowLabel}",
                Utilization = window["used_percent"]?.GetValue<double>() ?? 0,
                ResetsAt = DateTimeOffset.FromUnixTimeSeconds(
                    window["reset_at"]?.GetValue<long>() ?? 0)
            });
        }

        if (limits.Count == 0) return null;
        return new UsageData { Limits = limits };
    }

    public async Task<bool> RefreshTokenAsync()
    {
        if (_credential == null || string.IsNullOrEmpty(_credential.RefreshToken))
            return false;

        // Codex / Antigravity refresh not implemented here
        if (_service is ServiceType.Codex or ServiceType.Antigravity) return false;

        try
        {
            var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("grant_type", "refresh_token"),
                new KeyValuePair<string, string>("refresh_token", _credential.RefreshToken)
            });

            var response = await Http.PostAsync(
                "https://console.anthropic.com/v1/oauth/token", content);
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync();
            var doc = JsonNode.Parse(json);
            if (doc == null) return false;

            var newAccessToken = doc["access_token"]?.GetValue<string>();
            var newRefreshToken = doc["refresh_token"]?.GetValue<string>();
            var expiresIn = doc["expires_in"]?.GetValue<long>() ?? 0;

            if (string.IsNullOrEmpty(newAccessToken)) return false;

            _credential.AccessToken = newAccessToken;
            if (!string.IsNullOrEmpty(newRefreshToken))
                _credential.RefreshToken = newRefreshToken;
            _credential.ExpiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (expiresIn * 1000);

            CredentialStore.SaveCredential(_credential);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose() => _antigravityGate.Dispose();
}
