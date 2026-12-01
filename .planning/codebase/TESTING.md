# Testing Patterns

## Test Framework & Build Enforcement

- **Framework**: xUnit in `tests/ClaudeUsageWidget.Tests/` (`net8.0`), covering `ClaudeUsageWidget.Core` and `ClaudeUsageWidget.LinuxDaemon`.
- **Compiler Guardrails**: `Directory.Build.props` enforces `TreatWarningsAsErrors` across `ClaudeUsageWidget.sln`.
- **Primary Check Command**: `make check` runs `dotnet test ClaudeUsageWidget.sln`, which cross-builds `ClaudeUsageWidget` (Windows WPF host), `ClaudeUsageWidget.Core`, `ClaudeUsageWidget.LinuxDaemon`, and `ClaudeUsageWidget.Tests`, and runs the xUnit suite.

## Verification Layers

- **Unit & Integration Tests (`tests/ClaudeUsageWidget.Tests/`)**:
  - Cover shared parsers, pace/prediction logic, credential and WSL path resolution, XDG JSON persistence, and daemon runtime behavior without touching live external APIs or host credentials.
  - Organize tests by area/class (`*Tests.cs`).
- **Daemon Smoke Test (`./scripts/smoke-daemon.sh`)**:
  - Starts `ClaudeUsageWidget.LinuxDaemon` in an isolated environment and verifies `/health` and `/state` HTTP JSON endpoints end-to-end.
- **Plasmoid QML Validation**:
  - `/usr/lib/qt6/bin/qmllint plasmoid/contents/ui/*.qml plasmoid/contents/config/*.qml` checks QML syntax and module imports across all Plasma UI and configuration pages.

## Test Isolation & Fixtures

- **No Host State or Network Dependencies**: Override `XDG_CONFIG_HOME`, `XDG_DATA_HOME`, and `XDG_STATE_HOME` (or use disposable temp directories cleaned up in `IDisposable`/`finally`) when testing stores or daemon startup; never read `~/.claude`, `~/.codex`, or invoke real `agy` / `wsl.exe` binaries in automated tests.
- **Inline / Fixture Payloads**: Feed synthetic JSON strings directly to `AntigravityCliRunner`, `CredentialStore`, and API parsing helpers to verify malformed nodes, missing keys, and non-finite floating-point values (`NaN`, `Infinity`).

## Manual Verification

- **Windows WPF Host**: Run `dev-run.cmd` on Windows to verify taskbar embedding, multi-monitor DPI scaling, popup positioning, toast notifications, and WSL/native `agy` discovery.
- **KDE Plasma Integration**: Deploy locally with `./scripts/install-linux-user.sh` or build packages with `./scripts/build-deb.sh` / `./scripts/build-rpm.sh` to verify panel sizing, hover popups, and settings persistence in Plasma 6.
