# Coding Conventions

## Project Architecture & Source Sharing

- **Windows WPF host (`ClaudeUsageWidget/`)**: `WinExe` targeting `net8.0-windows10.0.22621.0` (`UseWPF=true`, `x64`/`ARM64`). Owns XAML windows/controls (`MainWindow`, `AccountPanel`, `PopupWindow`, `SettingsWindow`, `ContextMenuWindow`, `HistoryChart`), Win32/tray integration (`TopMostEnforcer`, `NotificationService`, `Updater`, `Program.cs`), Windows Registry/ProgramData stores, and shared API/logic sources.
- **Shared Core (`src/ClaudeUsageWidget.Core/`)**: Class library targeting `net8.0`. Links API and logic files from `ClaudeUsageWidget/` (`AntigravityCliRunner.cs`, `ClaudeApiClient.cs`, `CredentialStore.cs`, `JiraApiClient.cs`, `TogglApiClient.cs`, `Pace.cs`, `UsagePrediction.cs`) via explicit `<Compile Include>` entries in `ClaudeUsageWidget.Core.csproj` (no globbing), and provides Linux XDG JSON implementations (`XdgPaths.cs`, `SettingsStore.cs`, `UsageHistoryStore.cs`, `JiraHistoryStore.cs`, `TogglHistoryStore.cs`).
- **Linux Daemon (`src/ClaudeUsageWidget.LinuxDaemon/`)**: `Microsoft.NET.Sdk.Web` minimal API (`WebApplication.CreateSlimBuilder()`, `net8.0`) binding `127.0.0.1:43175-43195` and exposing `/health`, `/state`, `/settings`, `/refresh/{service}`, `/update`, `/projects/*`, `/users/jira`, and `/runtime/port`.
- **KDE Plasma Plasmoid (`plasmoid/`)**: Plasma 6 QML/JS widget (`eu.zrnik.ai-usage-widget`) communicating with the local daemon over `XMLHttpRequest` (`contents/code/api.js`, `contents/ui/*.qml`, `contents/config/*.qml`).
- **Tests (`tests/ClaudeUsageWidget.Tests/`)**: xUnit test project targeting `net8.0` for Core and daemon logic.

## Compiler & Build Conventions

- `Directory.Build.props` enables `TreatWarningsAsErrors` across `ClaudeUsageWidget.sln`.
- Projects enable `<Nullable>enable</Nullable>` and `<ImplicitUsings>enable</ImplicitUsings>`; `ClaudeUsageWidget/GlobalUsings.cs` adds `System.IO`, `System.Linq`, and `System.Net.Http` for the WPF host.
- Internal types in `ClaudeUsageWidget.Core` are exposed via `[assembly: InternalsVisibleTo(...)]` in `src/ClaudeUsageWidget.Core/Properties/AssemblyInfo.cs` (such as to `ClaudeUsageWidget.LinuxDaemon`).

## C# Naming & Style

- **Namespaces**: Shared C# code in `ClaudeUsageWidget/` and `src/ClaudeUsageWidget.Core/` uses file-scoped `namespace ClaudeUsageWidgetProvider;`. `src/ClaudeUsageWidget.LinuxDaemon/Program.cs` uses top-level statements with `using ClaudeUsageWidgetProvider;`.
- **Files & Types**: PascalCase `.cs` and `.xaml` files matching the primary type (`ClaudeApiClient.cs`, `AccountPanel.xaml.cs`). Non-abstract implementation classes are `internal sealed class` or `internal static class`; WPF windows/controls and shared DTOs (`RateLimitEntry`, `UsageData`, `TogglUsageData`, `JiraUsageData`) are `public` or `public sealed`. Immutable value containers use `sealed record` (`AccountInfo`, `KnownLabel`, `ProcessRunResult`).
- **Methods & Properties**: PascalCase; async methods carry an `Async` suffix (`GetUsageAsync`, `RefreshClaudeCodexAsync`, `ExecuteWslAsync`). Computed values use expression-bodied properties (`IsExpired => ...`, `Display => ...`).
- **Fields, Parameters & Constants**: `_camelCase` for private instance fields (`_accounts`, `_cachedUsage`, `_sync`, `_lock`); `PascalCase` for `private const` and `private static readonly` fields (`DefaultTileWidth`, `ProcessTimeout`, `WslCacheLock`); `camelCase` for locals and parameters.
- **Formatting**: 4-space indentation, Allman braces on types/methods/multi-line blocks, single-line guard clauses (`if (...) return;`), collection expressions (`[]`), and target-typed `new()`.

## Persistence, Concurrency & Error Handling

- **Dual Storage Sync**: `SettingsStore.cs` and `*HistoryStore.cs` (`UsageHistoryStore`, `JiraHistoryStore`, `TogglHistoryStore`) have separate Windows (Registry `HKCU\Software\ClaudeUsageWidget` + `%ProgramData%\ClaudeUsageWidget\history`) and Linux XDG JSON (`XdgPaths`) implementations. Keep setting keys, defaults, and JSON property names aligned across both, `DaemonRuntime`, and `plasmoid/`.
- **Atomic File Writes**: Persistence stores serialize JSON to a `.tmp` sibling and replace the target via `File.Move(tmp, targetPath, overwrite: true)`.
- **Synchronization**: `SemaphoreSlim(1, 1)` gates concurrent refreshes (`_accountsGate`, `_togglGate`, `_jiraGate`, `_antigravityGate`), while `lock (_sync)` / `lock (_lock)` guards shared in-memory state.
- **Error Handling & Logging**: API clients degrade gracefully, preserve cached data on transient failures, and expose diagnostics via `LastError`. Windows WPF writes crash/diagnostic entries next to the executable (`WriteCrashLog`); Linux daemon writes fatal startup errors to `Console.Error` (e.g., exit code `78` on port exhaustion).
- **Platform & Review Rules**: Follow `CODING_STANDARDS.md` for WSL/child processes, untrusted JSON parsing, WPF Dispatcher offloading, stale-data caching, and QML bindings.

## QML & JavaScript (`plasmoid/`)

- Qt 6 / Plasma 6 QML (`import QtQuick`, `import org.kde.plasma.plasmoid`, `import org.kde.plasma.configuration`).
- Shared palette constants live in `Style.qml` (`pragma Singleton`); stateless formatters and daemon HTTP calls live in `.pragma library` JS modules (`Format.js`, `api.js`).
- Config tabs inherit `ConfigPageBase.qml` and map settings schema entries in `contents/config/main.xml`.
