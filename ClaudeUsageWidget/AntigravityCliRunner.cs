using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace ClaudeUsageWidgetProvider;

internal static class AntigravityCliRunner
{
    private const string SplitMarker = "__AGY_SPLIT_8f2a__";
    private const string WslPathPrefix = "__AGY_PATH__:";
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan WslDiscoveryTimeout = TimeSpan.FromSeconds(4);

    private static readonly string[] KnownWslDistros =
    [
        "Ubuntu",
        "Ubuntu-24.04", "Ubuntu-22.04", "Ubuntu-20.04",
        "Debian",
        "kali-linux",
        "openSUSE-Leap-15.5", "openSUSE-Tumbleweed",
        "Fedora",
        "Alpine",
        "Arch",
    ];

    private static readonly object WslCacheLock = new();
    private static long _wslCacheVersion;
    private static bool _wslProbed;
    private static string? _cachedWslCandidate;

    public static void InvalidateCache()
    {
        lock (WslCacheLock)
        {
            _wslCacheVersion++;
            _wslProbed = false;
            _cachedWslCandidate = null;
        }
    }

    public static List<OAuthCredential> DiscoverCandidates()
    {
        var result = new List<OAuthCredential>();
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparison);

        void TryAddNative(string? rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return;
            try
            {
                var fullPath = Path.GetFullPath(rawPath);
                if (!File.Exists(fullPath)) return;
                if (!OperatingSystem.IsWindows() && !IsUnixExecutable(fullPath)) return;
                if (!seen.Add(fullPath)) return;
                result.Add(CreateCandidate(fullPath));
            }
            catch { }
        }

        if (!OperatingSystem.IsWindows())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            TryAddNative(Path.Combine(home, ".local", "bin", "agy"));

            foreach (var pathCandidate in FindInPath("agy"))
                TryAddNative(pathCandidate);

            TryAddNative("/usr/local/bin/agy");
            TryAddNative("/usr/bin/agy");
        }
        else
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            TryAddNative(Path.Combine(localAppData, "agy", "bin", "agy.exe"));
            TryAddNative(Path.Combine(userProfile, ".local", "bin", "agy.exe"));

            foreach (var pathCandidate in FindInPath("agy.exe"))
                TryAddNative(pathCandidate);

            var wslCandidate = DiscoverWslCandidate();
            if (!string.IsNullOrEmpty(wslCandidate) && seen.Add(wslCandidate))
                result.Add(CreateCandidate(wslCandidate));
        }

        return result;
    }

    private static OAuthCredential CreateCandidate(string sourcePath) => new()
    {
        AccessToken = "agy-cli",
        ExpiresAt = long.MaxValue,
        SourcePath = sourcePath
    };

    private static IEnumerable<string> FindInPath(string binaryName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) yield break;

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim().Trim('"');
            if (string.IsNullOrEmpty(trimmed)) continue;
            string candidate;
            try { candidate = Path.Combine(trimmed, binaryName); }
            catch { continue; }
            yield return candidate;
        }
    }

    private static bool IsUnixExecutable(string path)
    {
        if (OperatingSystem.IsWindows()) return false;
        try
        {
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static string? DiscoverWslCandidate()
    {
        long version;
        lock (WslCacheLock)
        {
            if (_wslProbed) return _cachedWslCandidate;
            version = _wslCacheVersion;
        }

        string? found = ProbeWslViaUnc() ?? ProbeWslViaExe();

        lock (WslCacheLock)
        {
            if (_wslCacheVersion == version)
            {
                _wslProbed = true;
                _cachedWslCandidate = found;
            }
        }
        return found;
    }

    private static string? ProbeWslViaUnc()
    {
        foreach (var root in new[] { @"\\wsl.localhost\", @"\\wsl$\" })
        {
            foreach (var distro in KnownWslDistros)
            {
                var homeDir = root + distro + @"\home";
                string[] userHomes;
                try { userHomes = Directory.GetDirectories(homeDir); }
                catch { continue; }

                foreach (var userHome in userHomes)
                {
                    try
                    {
                        var userName = Path.GetFileName(userHome.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        if (string.IsNullOrEmpty(userName) ||
                            userName.Contains(':') ||
                            userName.IndexOfAny(['\r', '\n', '\0']) >= 0)
                            continue;

                        var agyPath = Path.Combine(userHome, ".local", "bin", "agy");
                        if (File.Exists(agyPath))
                            return $"wsl:{distro}:/home/{userName}/.local/bin/agy";
                    }
                    catch { }
                }
            }
        }
        return null;
    }

    private static string? ProbeWslViaExe()
    {
        var wslExe = GetWslExePath();
        if (!File.Exists(wslExe)) return null;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = wslExe,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.Environment["WSL_UTF8"] = "1";
            psi.ArgumentList.Add("--exec");
            psi.ArgumentList.Add("bash");
            psi.ArgumentList.Add("-lc");
            psi.ArgumentList.Add(
                $"if [ -x ~/.local/bin/agy ]; then printf '{WslPathPrefix}%s\\n' \"$HOME/.local/bin/agy\"; " +
                $"elif command -v agy >/dev/null 2>&1; then printf '{WslPathPrefix}%s\\n' \"$(command -v agy)\"; fi");

            using var proc = Process.Start(psi);
            if (proc == null) return null;
            try { proc.StandardInput.Close(); } catch { }

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!Task.WhenAll(stdoutTask, stderrTask).Wait(WslDiscoveryTimeout))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                try { Task.WhenAll(stdoutTask, stderrTask).Wait(500); } catch { }
                return null;
            }
            if (!proc.WaitForExit(1000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            if (proc.ExitCode != 0) return null;

            var line = stdoutTask.Result
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(l => l.StartsWith(WslPathPrefix, StringComparison.Ordinal));
            if (line == null) return null;

            var path = line.Substring(WslPathPrefix.Length).Trim();
            return string.IsNullOrEmpty(path) ? null : "wsl::" + path;
        }
        catch
        {
            return null;
        }
    }

    private static string GetWslExePath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe");

    public static async Task<(UsageData? Data, string? UsedSourcePath, string? Error)> FetchUsageAsync(
        IReadOnlyList<OAuthCredential> candidates)
    {
        string? lastError = null;

        foreach (var candidate in candidates)
        {
            var sourcePath = candidate.SourcePath;
            if (string.IsNullOrWhiteSpace(sourcePath)) continue;

            var (usageStdout, usageStderr, creditsStdout, execError) = sourcePath.StartsWith("wsl:", StringComparison.Ordinal)
                ? await ExecuteWslAsync(sourcePath)
                : await ExecuteNativeAsync(sourcePath);

            if (execError != null)
            {
                lastError = execError;
                continue;
            }

            var (usage, parseError) = ParseUsageJson(usageStdout, usageStderr);
            if (usage != null)
            {
                var credits = ParseCreditsJson(creditsStdout);
                if (credits is > 0)
                    usage.RemainingCredits = credits;
                return (usage, sourcePath, null);
            }

            lastError = parseError ?? "Failed to parse agy /usage output";
        }

        return (null, null, lastError ?? "Antigravity CLI (agy) not found");
    }

    private static async Task<(string UsageStdout, string UsageStderr, string CreditsStdout, string? ExecError)> ExecuteNativeAsync(
        string binaryPath)
    {
        var nullSink = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        string[] usageArgs = ["--log-file", nullSink, "-p", "/usage", "--output-format", "json", "--print-timeout", "15s"];
        string[] creditsArgs = ["--log-file", nullSink, "-p", "/credits", "--output-format", "json", "--print-timeout", "8s"];

        var usageTask = RunProcessAsync(binaryPath, usageArgs);
        var creditsTask = RunProcessAsync(binaryPath, creditsArgs);
        await Task.WhenAll(usageTask, creditsTask);

        var usageRes = usageTask.Result;
        var creditsRes = creditsTask.Result;

        if (usageRes.TimedOut)
            return ("", usageRes.Stderr, "", "agy /usage timed out");
        if (usageRes.LaunchError != null)
            return ("", usageRes.Stderr, "", usageRes.LaunchError);

        return (usageRes.Stdout, usageRes.Stderr, creditsRes.TimedOut || creditsRes.LaunchError != null ? "" : creditsRes.Stdout, null);
    }

    internal static (string? Distro, string BinaryPath) ParseWslSource(string sourcePath)
    {
        var rest = sourcePath.StartsWith("wsl:", StringComparison.Ordinal)
            ? sourcePath.Substring("wsl:".Length)
            : sourcePath;

        if (rest.StartsWith(":", StringComparison.Ordinal))
            return (null, rest.Substring(1));

        var colonIndex = rest.IndexOf(':');
        if (colonIndex > 0)
            return (rest.Substring(0, colonIndex), rest.Substring(colonIndex + 1));

        return (null, rest);
    }

    private static async Task<(string UsageStdout, string UsageStderr, string CreditsStdout, string? ExecError)> ExecuteWslAsync(
        string sourcePath)
    {
        var wslExe = GetWslExePath();
        if (!File.Exists(wslExe))
            return ("", "", "", "wsl.exe not found");

        var (distro, wslBinary) = ParseWslSource(sourcePath);
        if (string.IsNullOrWhiteSpace(wslBinary) ||
            wslBinary.IndexOfAny(['\r', '\n', '\0']) >= 0 ||
            (distro != null && distro.IndexOfAny(['\r', '\n', '\0']) >= 0))
            return ("", "", "", "Invalid WSL agy path");

        var cmdExpr = FormatPosixBinaryExpr(wslBinary);
        var script =
            $"u=$(mktemp) c=$(mktemp) e=$(mktemp); " +
            $"trap 'rm -f \"$u\" \"$c\" \"$e\"' EXIT; " +
            $"{cmdExpr} --log-file /dev/null -p /usage --output-format json --print-timeout 15s >\"$u\" 2>\"$e\" & p1=$!; " +
            $"{cmdExpr} --log-file /dev/null -p /credits --output-format json --print-timeout 8s >\"$c\" 2>/dev/null & p2=$!; " +
            $"wait \"$p1\" 2>/dev/null || true; " +
            $"wait \"$p2\" 2>/dev/null || true; " +
            $"printf '\\n{SplitMarker}\\n'; cat \"$u\"; " +
            $"printf '\\n{SplitMarker}\\n'; cat \"$c\"; " +
            $"printf '\\n{SplitMarker}\\n'; cat \"$e\"";

        var args = new List<string>();
        if (!string.IsNullOrEmpty(distro))
        {
            args.Add("-d");
            args.Add(distro);
        }
        args.Add("--exec");
        args.Add("bash");
        args.Add("-lc");
        args.Add(script);

        var res = await RunProcessAsync(wslExe, args);
        if (res.TimedOut)
            return ("", res.Stderr, "", "agy /usage (WSL) timed out");
        if (res.LaunchError != null)
            return ("", res.Stderr, "", res.LaunchError);

        var parts = res.Stdout.Split([SplitMarker], StringSplitOptions.None);
        var usageStdout = parts.Length > 1 ? parts[1].Trim() : "";
        var creditsStdout = parts.Length > 2 ? parts[2].Trim() : "";
        var usageStderr = parts.Length > 3 ? parts[3].Trim() : res.Stderr.Trim();
        if (string.IsNullOrEmpty(usageStderr) && !string.IsNullOrWhiteSpace(res.Stderr))
            usageStderr = res.Stderr.Trim();

        return (usageStdout, usageStderr, creditsStdout, null);
    }

    private static string FormatPosixBinaryExpr(string path)
    {
        if (path == "~") return "\"$HOME\"";
        if (path.StartsWith("~/", StringComparison.Ordinal))
            return "\"$HOME\"/" + QuotePosixSingle(path.Substring(2));
        return QuotePosixSingle(path);
    }

    private static string QuotePosixSingle(string s) => "'" + s.Replace("'", "'\\''") + "'";

    private sealed record ProcessRunResult(string Stdout, string Stderr, int ExitCode, bool TimedOut, string? LaunchError);

    private static async Task<ProcessRunResult> RunProcessAsync(string fileName, IReadOnlyList<string> args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (OperatingSystem.IsWindows())
                psi.Environment["WSL_UTF8"] = "1";
            foreach (var arg in args)
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc == null)
                return new ProcessRunResult("", "", -1, false, $"Failed to start {Path.GetFileName(fileName)}");

            try { proc.StandardInput.Close(); } catch { }

            using var cts = new CancellationTokenSource(ProcessTimeout);
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);

            try
            {
                await Task.WhenAll(proc.WaitForExitAsync(cts.Token), stdoutTask, stderrTask).WaitAsync(cts.Token);
                return new ProcessRunResult(stdoutTask.Result, stderrTask.Result, proc.ExitCode, false, null);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                try { await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
                return new ProcessRunResult("", "", -1, true, null);
            }
        }
        catch (Exception ex)
        {
            return new ProcessRunResult("", "", -1, false, ex.Message);
        }
    }

    internal static (UsageData? Data, string? Error) ParseUsageJson(string? stdout, string? stderr)
    {
        var trimmed = stdout?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            var errMsg = !string.IsNullOrWhiteSpace(stderr) ? stderr.Trim() : "Empty output from agy /usage";
            return (null, errMsg);
        }

        try
        {
            if (JsonNode.Parse(trimmed) is not JsonObject doc)
            {
                var errMsg = !string.IsNullOrWhiteSpace(stderr) ? stderr.Trim() : "Invalid JSON from agy /usage";
                return (null, errMsg);
            }

            var status = TryReadString(doc["status"]);
            if (!string.Equals(status, "SUCCESS", StringComparison.Ordinal))
            {
                var errNode = doc["error"];
                var err = errNode is JsonObject errObj
                    ? TryReadString(errObj["message"])
                    : TryReadString(errNode);
                if (string.IsNullOrWhiteSpace(err))
                    err = !string.IsNullOrWhiteSpace(stderr) ? stderr.Trim() : $"agy /usage returned status '{status ?? "unknown"}'";
                return (null, err);
            }

            if (doc["command"] is not JsonObject commandObj ||
                commandObj["data"] is not JsonObject dataObj ||
                dataObj["groups"] is not JsonArray groups ||
                groups.Count == 0)
            {
                return (null, "No quota groups returned by agy /usage");
            }

            var limits = new List<RateLimitEntry>();
            var usedLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var groupNode in groups)
            {
                if (groupNode is not JsonObject groupObj) continue;
                var groupName = TryReadString(groupObj["name"]) ?? "antigravity";
                if (groupObj["buckets"] is not JsonArray buckets) continue;

                var orderedBuckets = buckets
                    .Select((node, idx) => (
                        Obj: node as JsonObject,
                        Index: idx,
                        Order: WindowOrder(node is JsonObject bo ? TryReadString(bo["window"]) : null)))
                    .OrderBy(x => x.Order)
                    .ThenBy(x => x.Index);

                foreach (var (bucketObj, _, _) in orderedBuckets)
                {
                    if (bucketObj is null) continue;

                    var id = TryReadString(bucketObj["id"]);
                    var window = TryReadString(bucketObj["window"]) ?? "";
                    var baseLabel = !string.IsNullOrWhiteSpace(id)
                        ? id
                        : $"{Slugify(groupName)}-{Slugify(window)}";

                    var label = baseLabel;
                    var suffix = 2;
                    while (!usedLabels.Add(label))
                        label = $"{baseLabel}-{suffix++}";

                    var remaining = TryReadDouble(bucketObj["remaining_fraction"], out var frac) ? frac : 1.0;
                    var utilization = Math.Clamp((1.0 - remaining) * 100.0, 0.0, 100.0);

                    var resetsAt = DateTimeOffset.UnixEpoch;
                    var resetStr = TryReadString(bucketObj["reset_time"]);
                    if (!string.IsNullOrWhiteSpace(resetStr) &&
                        DateTimeOffset.TryParse(resetStr, CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedReset))
                    {
                        resetsAt = parsedReset;
                    }

                    limits.Add(new RateLimitEntry
                    {
                        Label = label,
                        Utilization = utilization,
                        ResetsAt = resetsAt
                    });
                }
            }

            if (limits.Count == 0)
                return (null, "No quota buckets returned by agy /usage");

            return (new UsageData { Limits = limits }, null);
        }
        catch (Exception ex)
        {
            var errMsg = !string.IsNullOrWhiteSpace(stderr) ? stderr.Trim() : $"Invalid JSON from agy /usage: {ex.Message}";
            return (null, errMsg);
        }
    }

    internal static double? ParseCreditsJson(string? stdout)
    {
        var trimmed = stdout?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;

        try
        {
            if (JsonNode.Parse(trimmed) is not JsonObject doc) return null;
            if (!string.Equals(TryReadString(doc["status"]), "SUCCESS", StringComparison.Ordinal))
                return null;
            if (doc["command"] is JsonObject commandObj &&
                commandObj["data"] is JsonObject dataObj &&
                TryReadDouble(dataObj["remaining_credits"], out var credits))
            {
                return credits;
            }
        }
        catch { }

        return null;
    }

    private static int WindowOrder(string? window) =>
        window?.ToLowerInvariant() switch
        {
            "5h" => 0,
            "weekly" or "7d" => 1,
            _ => 2
        };

    private static string? TryReadString(JsonNode? node) =>
        node is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : null;

    private static bool TryReadDouble(JsonNode? node, out double value)
    {
        if (node is JsonValue jv)
        {
            if (jv.TryGetValue<double>(out value) && double.IsFinite(value)) return true;
            if (jv.TryGetValue<long>(out var l)) { value = l; return true; }
            if (jv.TryGetValue<int>(out var i)) { value = i; return true; }
        }
        value = 0;
        return false;
    }

    private static string Slugify(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "limit";
        var sb = new StringBuilder(raw.Length);
        bool prevDash = false;
        foreach (var ch in raw.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(ch);
                prevDash = false;
            }
            else if (!prevDash && sb.Length > 0)
            {
                sb.Append('-');
                prevDash = true;
            }
        }
        var s = sb.ToString().Trim('-');
        return string.IsNullOrEmpty(s) ? "limit" : s;
    }
}
