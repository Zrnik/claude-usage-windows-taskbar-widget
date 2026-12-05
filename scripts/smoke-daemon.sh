#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

NO_BUILD=0
MOBILE=0
for arg in "$@"; do
  case "$arg" in
    --no-build)
      NO_BUILD=1
      ;;
    --mobile)
      MOBILE=1
      ;;
    *)
      echo "Unknown argument: $arg" >&2
      echo "Usage: $0 [--no-build] [--mobile]" >&2
      exit 2
      ;;
  esac
done

if [[ "$NO_BUILD" -eq 0 ]]; then
  dotnet build src/ClaudeUsageWidget.LinuxDaemon/ClaudeUsageWidget.LinuxDaemon.csproj -nologo
fi

DAEMON_BIN="./src/ClaudeUsageWidget.LinuxDaemon/bin/Debug/net8.0/ClaudeUsageWidget.LinuxDaemon"
if [[ ! -x "$DAEMON_BIN" ]]; then
  echo "Daemon binary not found or not executable: $DAEMON_BIN" >&2
  exit 1
fi

TMP_DIR="$(mktemp -d)"
DAEMON_PID=""
cleanup() {
  local exit_code=$?
  if [[ -n "$DAEMON_PID" ]] && kill -0 "$DAEMON_PID" 2>/dev/null; then
    kill "$DAEMON_PID" 2>/dev/null || true
    wait "$DAEMON_PID" 2>/dev/null || true
  fi
  rm -rf "$TMP_DIR"
  exit "$exit_code"
}
trap cleanup EXIT INT TERM

export XDG_CONFIG_HOME="$TMP_DIR/config"
export XDG_DATA_HOME="$TMP_DIR/data"
export XDG_STATE_HOME="$TMP_DIR/state"
export XDG_RUNTIME_DIR="$TMP_DIR/runtime"
mkdir -p "$XDG_CONFIG_HOME" "$XDG_DATA_HOME" "$XDG_STATE_HOME" "$XDG_RUNTIME_DIR"
chmod 700 "$XDG_RUNTIME_DIR"

export CLAUDE_USAGE_WIDGET_PORT="${CLAUDE_USAGE_WIDGET_PORT:-43195}"
unset AI_USAGE_WIDGET_MOBILE_TOKEN
if [[ "$MOBILE" -eq 1 ]]; then
  export AI_USAGE_WIDGET_MOBILE_TOKEN="$(python3 -c 'import secrets; print(secrets.token_hex(32))')"
fi

AGY_LOG_DIR="${HOME}/.gemini/antigravity-cli/log"
count_cli_logs() {
  if [[ -d "$AGY_LOG_DIR" ]]; then
    find "$AGY_LOG_DIR" -maxdepth 1 -type f -name 'cli-*.log' | wc -l | tr -d '[:space:]'
  else
    echo 0
  fi
}

CLI_LOGS_BEFORE="$(count_cli_logs)"

"$DAEMON_BIN" >"$TMP_DIR/daemon.log" 2>&1 &
DAEMON_PID=$!

PORT_FILE="$XDG_STATE_HOME/claude-usage-widget/runtime/port"
ACTIVE_PORT="$CLAUDE_USAGE_WIDGET_PORT"
HEALTH_FILE="$TMP_DIR/health.json"
STATE_FILE="$TMP_DIR/state.json"

READY=0
for _ in $(seq 1 75); do
  if ! kill -0 "$DAEMON_PID" 2>/dev/null; then
    echo "Daemon exited prematurely. Log:" >&2
    cat "$TMP_DIR/daemon.log" >&2 || true
    exit 1
  fi

  if [[ -s "$PORT_FILE" ]]; then
    ACTIVE_PORT="$(tr -d '[:space:]' < "$PORT_FILE")"
  fi

  if python3 - "$ACTIVE_PORT" "$HEALTH_FILE" <<'PY' 2>/dev/null
import json, sys, urllib.request
port, out_path = sys.argv[1], sys.argv[2]
with urllib.request.urlopen(f"http://127.0.0.1:{port}/health", timeout=1.0) as resp:
    body = resp.read().decode("utf-8")
data = json.loads(body)
if data.get("ok") is True:
    with open(out_path, "w", encoding="utf-8") as f:
        f.write(body)
    sys.exit(0)
sys.exit(1)
PY
  then
    READY=1
    break
  fi

  sleep 0.2
done

if [[ "$READY" -ne 1 ]]; then
  echo "Timed out waiting for daemon /health on port $ACTIVE_PORT. Log:" >&2
  cat "$TMP_DIR/daemon.log" >&2 || true
  exit 1
fi

if ! python3 - "$ACTIVE_PORT" "$STATE_FILE" <<'PY'
import json, sys, urllib.request
port, out_path = sys.argv[1], sys.argv[2]
with urllib.request.urlopen(f"http://127.0.0.1:{port}/state", timeout=2.0) as resp:
    body = resp.read().decode("utf-8")
with open(out_path, "w", encoding="utf-8") as f:
    f.write(body)
PY
then
  echo "Failed to fetch /state from daemon on port $ACTIVE_PORT. Log:" >&2
  cat "$TMP_DIR/daemon.log" >&2 || true
  exit 1
fi

CLI_LOGS_AFTER="$(count_cli_logs)"

python3 - "$HEALTH_FILE" "$STATE_FILE" "$CLI_LOGS_BEFORE" "$CLI_LOGS_AFTER" "$ACTIVE_PORT" <<'PY'
import json, sys

health_path, state_path, before_s, after_s, port = sys.argv[1:6]
before, after = int(before_s), int(after_s)

with open(health_path, encoding="utf-8") as f:
    health = json.load(f)
with open(state_path, encoding="utf-8") as f:
    state = json.load(f)

assert health.get("ok") is True, f"Expected health.ok == True, got {health!r}"
assert state.get("updating") is False, f"Expected state.updating is False, got {state.get('updating')!r}"
assert state.get("updateError") is None, f"Expected state.updateError is None, got {state.get('updateError')!r}"
assert isinstance(state.get("settings"), dict), f"Expected state.settings to be dict, got {type(state.get('settings')).__name__}"
assert state["settings"].get("showIcons") is True, f"Expected settings.showIcons == True, got {state['settings'].get('showIcons')!r}"
assert isinstance(state.get("accounts"), list), f"Expected state.accounts to be list, got {type(state.get('accounts')).__name__}"
assert before == after, f"cli-*.log count changed during smoke test: before={before}, after={after}"

print(
    f"Smoke check passed (port={port}, version={health.get('version')}, "
    f"accounts={len(state['accounts'])}, cli_logs={after})"
)
PY

if [[ "$MOBILE" -eq 1 ]]; then
  python3 - <<'PY'
import json, math, os, time, urllib.error, urllib.request
from datetime import datetime, timedelta, timezone

origin = "http://127.0.0.1:43196"
token = os.environ["AI_USAGE_WIDGET_MOBILE_TOKEN"]

def request(path, method="GET", authorization=None):
    headers = {"Authorization": f"Bearer {authorization}"} if authorization else {}
    req = urllib.request.Request(origin + path, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=1) as response:
            return response.status, response.read()
    except urllib.error.HTTPError as error:
        return error.code, b""

for _ in range(25):
    try:
        status, _ = request("/v1/usage")
        break
    except urllib.error.URLError:
        time.sleep(0.2)
else:
    raise SystemExit("Mobile API did not start")

assert status == 401, status
assert request("/v1/usage", authorization="0" * 64)[0] == 401
request_started_at = datetime.now(timezone.utc)
status, body = request("/v1/usage", authorization=token)
response_received_at = datetime.now(timezone.utc)
assert status == 200, status
snapshot = json.loads(body)
assert set(snapshot) == {"accounts", "toggl"} and isinstance(snapshot["accounts"], list)
assert snapshot["toggl"] is None, snapshot["toggl"]
for account in snapshot["accounts"]:
    assert set(account) == {"id", "service", "hasError", "limits", "history"}, account.keys()
    assert isinstance(account["history"], list) and len(account["history"]) <= 2017
    labels = {limit["label"] for limit in account["limits"]}
    timestamps = []
    for point in account["history"]:
        assert set(point) == {"timestamp", "limits"}
        assert point["timestamp"].endswith("Z"), point["timestamp"]
        timestamp = datetime.fromisoformat(point["timestamp"].replace("Z", "+00:00"))
        assert request_started_at - timedelta(days=14) <= timestamp <= response_received_at
        assert point["limits"] and point["limits"].keys() <= labels
        assert all(math.isfinite(value) for value in point["limits"].values())
        timestamps.append(timestamp)
    assert timestamps == sorted(timestamps), timestamps
assert request("/v1/usage", "POST", token)[0] == 405
for path in ["/state", "/settings", "/update", "/refresh/all", "/projects/jira", "/projects/toggl"]:
    for method in ["GET", "POST"]:
        assert request(path, method, token)[0] == 404, (path, method)
print("Mobile smoke check passed (authentication, snapshot shape, endpoint isolation)")
PY
fi
