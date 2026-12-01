# Coding Standards

Reference standard for code review and implementation across C#, WSL/process orchestration, WPF, Linux daemon, and KDE Plasma QML.

## WSL & Child Processes

- **Use `wsl.exe --exec` with `ArgumentList`**: invoke `wsl.exe` with `--exec` (and `-d <distro>` when discovered via UNC) before `bash -lc` so the outer Linux `$SHELL` never expands `$variables` prematurely.
- **Drain streams under a timeout**: close `StandardInput` immediately after `Process.Start`, read `StandardOutput` and `StandardError` concurrently with `WaitForExitAsync` under a `CancellationToken` timeout, and call `proc.Kill(entireProcessTree: true)` on cancellation.
- **Suppress `agy` log files**: pass `--log-file /dev/null` (`NUL` on Windows) to headless `agy` invocations so background polling creates no `cli-*.log` files.

## Untrusted & CLI JSON

- **Read scalars with `JsonValue.TryGetValue<T>`**: wrap `System.Text.Json.Nodes` scalar access in `TryGetValue<T>` helpers; never call bare `.GetValue<string>()` or `.GetValue<T>()` on unverified JSON nodes.
- **Validate floating-point metrics**: require `double.IsFinite(value)` before storing, clamping, or serializing parsed numbers (utilization, credits, rates).

## UI Thread & Stale-Data Preservation

- **Offload discovery from the WPF Dispatcher thread**: run filesystem, UNC (`\\wsl.localhost\`), and `wsl.exe` probes inside `Task.Run` and marshal UI updates back via `Dispatcher.InvokeAsync`.
- **Preserve cached `UsageData`**: retain existing `UsageData` snapshots across `DaemonRuntime.ReconcileAccounts()` and transient fetch failures (`null` returns) so tiles do not blank out or flash errors.
- **Skip disabled services**: check `Show*` visibility flags (`ShowClaude`, `ShowCodex`, `ShowAntigravity`, `ShowToggl`, `ShowJira`) before polling; skip background fetches when a tile is disabled (`Show* == false`).

## KDE Plasma QML

- **Use declarative `readonly property` bindings**: express derived popup and tile state as `readonly property` bindings on the component root so QML tracks dependencies reactively, rather than parameterless JS functions.
- **Keep `daemonState` immutable**: shallow-copy `daemonState.settings` before editing or calling `Api.saveSettings`; never mutate `daemonState` payloads in place.
