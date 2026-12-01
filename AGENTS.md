# AI Usage Widget

## Architecture & Shared Files

- **Windows WPF host (`ClaudeUsageWidget/`, `net8.0-windows`)**: API and logic files (`*ApiClient.cs`, `AntigravityCliRunner.cs`, `CredentialStore.cs`, `Pace.cs`, `UsagePrediction.cs`) are explicitly `<Compile Include>`-linked (no globbing) in `src/ClaudeUsageWidget.Core/ClaudeUsageWidget.Core.csproj`. Register every new shared source file there manually.
- **Dual storage implementations**: `SettingsStore.cs` and `UsageHistoryStore.cs` maintain **two separate implementations**—Windows Registry + `%ProgramData%` in `ClaudeUsageWidget/`, and Linux XDG JSON in `src/ClaudeUsageWidget.Core/`. When adding settings or services, update both implementations, `src/ClaudeUsageWidget.LinuxDaemon/Program.cs`, and `plasmoid/`.

## Verification

- `make check` (`dotnet test ClaudeUsageWidget.sln`) — cross-builds WPF + Core + LinuxDaemon and runs xUnit with `TreatWarningsAsErrors=true`.
- `./scripts/smoke-daemon.sh` — runs an isolated `/health` and `/state` smoke test of `ClaudeUsageWidget.LinuxDaemon`.
- `/usr/lib/qt6/bin/qmllint plasmoid/contents/ui/*.qml plasmoid/contents/config/*.qml` — validates QML syntax.

## Releases

- Push a lightweight tag `v0.2.X` on `origin/master`: `git tag v0.2.X origin/master && git push origin v0.2.X`.
- `.github/workflows/release.yml` injects the tag version and publishes all 4 Windows (`win-x64`, `win-arm64`) and Linux (`.deb`, `.rpm`) artifacts.

## Context Pointers

- **Reviewing or writing C#/WSL/WPF/QML code** (process execution, untrusted JSON, WPF UI thread, cached state, QML bindings): read `CODING_STANDARDS.md`.
- **Operating or debugging the Linux daemon** (port range `43175-43195`, systemd recovery, update backups): read `docs/linux-daemon-operations.md`.
