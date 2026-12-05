# Android widget

The widget displays Claude, Codex, and Antigravity usage from the running
Windows widget or Linux daemon, plus month-to-date Toggl Track earnings
when available. It saves display preferences on the phone. **Hide
earnings** is on by default and masks earnings, targets, and rates. The
home-screen widget still shows monthly progress as a percentage and
daily hours. The Toggl detail shows the workday and weekend pace,
project hours, and month progress on a percentage scale.

## Pair a phone

1. Install Tailscale and `ClaudeUsageWidget-android.apk` on the phone.
2. On Windows, right-click the taskbar widget, open **Settings**, and select
   **Mobile pairing…**. On Linux, select **Mobile Pairing** in Plasma settings.
3. Choose **Tailscale** or **Direct IP**, then generate a QR code. For
   Tailscale, connect both devices to the same tailnet and allow the phone
   to reach the desktop on TCP port `43197`. For Direct IP, use a
   reachable host IP. If the phone connects through a router's public IP,
   forward TCP port `43197` to the desktop. On Windows, allow the widget
   through Windows Firewall for the network that the phone uses.
4. Open AI Usage Widget on the phone and scan the QR code. Tailscale mode
   checks the VPN route and completes pairing only if the desktop is
   reachable through it. Direct IP mode can pair with Tailscale disconnected.
5. Add one of the three widget sizes from the app or the launcher.

The QR code expires in five minutes and can pair one device. The phone pins
the desktop's HTTPS certificate from the code. Each phone gets its own
credential. Remove a phone in the pairing settings to revoke its access to new
data, or generate a new QR code to pair it again.

Use the app to change the visible services and limit filters. Turn off
**Hide earnings** to show the Toggl amounts and monthly progress.

## Existing manual connections on Linux

Connect the host and Android device to the same Tailscale network. Install
a daemon build with the mobile usage API, then create its dedicated token
file. Run the following in a fresh shell and keep the token for the app.

```bash
umask 077
mobile_config_dir="${XDG_CONFIG_HOME:-$HOME/.config}/claude-usage-widget"
mkdir -p "$mobile_config_dir"
set -o noclobber
printf 'AI_USAGE_WIDGET_MOBILE_TOKEN=%s\n' "$(openssl rand -hex 32)" > "$mobile_config_dir/mobile.env"
```

Run `systemctl --user edit claude-usage-widget.service` and add a drop-in
that points to that file. Adjust the path if you use a custom
`XDG_CONFIG_HOME`.

```ini
[Service]
EnvironmentFile=%h/.config/claude-usage-widget/mobile.env
```

```bash
systemctl --user restart claude-usage-widget.service
tailscale serve --bg --https=8443 http://127.0.0.1:43196
```

Use the HTTPS host and port printed by Tailscale Serve and append
`/v1/usage`, for example
`https://workstation.example.ts.net:8443/v1/usage`. Tailscale Serve applies
your tailnet access rules. The mobile listener accepts only the usage
request and requires the token in addition to tailnet access. Enabling it
allows the daemon to collect all three AI providers independently of the
desktop visibility filters.

The authenticated response includes the recent AI limit history. If Toggl
Track is configured on the Linux host, it also includes the current month's
daily earnings totals and target. The phone's **Hide earnings** switch
controls where these amounts are displayed.

## Use the widget

Choose the fixed **2 × 1**, **3 × 1**, or **4 × 1** strip. Each visible
account gets a column with its selected limit bars. Open the Android app
to configure each pinned widget independently. You can choose its
accounts and limits and give each column a percentage of the strip.
The launcher size determines the number of columns the widget can show.
On Android 12 and newer, automatic columns share the available space.
The widget adjusts the proportions to fill the strip when needed.
Earlier Android versions use equal-width columns.

Tap the widget once to refresh its data. Tap three times within one second
to open the usage charts. Triple-tapping a limit scrolls to its chart.
You can also open **Usage details** from the app.
The app requests background refreshes every 15 minutes. Android may defer them
under its battery policies. When the host goes offline, the widget and
detail screen show the last fetched data and the refresh warning.

The release app checks GitHub Releases for newer signed APKs once a day.
Use **Check for updates** in the app to check immediately. Allow installs
from AI Usage Widget when Android requests permission. Android can also
require confirmation for an individual update.

## Build and release

The Release workflow builds a debug APK for pull requests targeting
`master`, pushes to `master`, and manual runs on a branch. Download
`ClaudeUsageWidget-android-test.apk` from the run's `android-debug-apk`
artifact.

Use JDK 17 or 21 and Android SDK 36. From the repository root, run
`cd android && ./gradlew :app:assembleDebug` to build a test APK at
`android/app/build/outputs/apk/debug/app-debug.apk` relative to the
repository root. The updater is available in release builds.

Tagged CI builds use the `ANDROID_KEYSTORE_BASE64`,
`ANDROID_KEYSTORE_PASSWORD`, `ANDROID_KEY_ALIAS`, and
`ANDROID_KEY_PASSWORD` repository secrets. Keep the release signing key
stable so Android can install newer versions over existing releases. If
the repository has no Android signing key, create one once outside the
repository and back up the keystore and its password.

```bash
signing_dir="${XDG_CONFIG_HOME:-$HOME/.config}/claude-usage-widget/android-signing"
(
  set -eu
  umask 077
  mkdir -p "$signing_dir"
  set -o noclobber
  openssl rand -hex 32 > "$signing_dir/password"
  keytool -genkeypair -storetype PKCS12 -keyalg RSA -keysize 3072 \
    -validity 10000 -alias aiusagewidget -dname 'CN=AI Usage Widget' \
    -keystore "$signing_dir/release.p12" -storepass:file "$signing_dir/password"
)
```

With the signing files in place, set the repository secrets using an
authenticated GitHub CLI session.

```bash
repository=Zrnik/claude-usage-windows-taskbar-widget
base64 -w 0 "$signing_dir/release.p12" | gh secret set ANDROID_KEYSTORE_BASE64 --repo "$repository"
printf '%s' "$(< "$signing_dir/password")" | gh secret set ANDROID_KEYSTORE_PASSWORD --repo "$repository"
printf '%s' "$(< "$signing_dir/password")" | gh secret set ANDROID_KEY_PASSWORD --repo "$repository"
printf '%s' aiusagewidget | gh secret set ANDROID_KEY_ALIAS --repo "$repository"
```

After merging to `master`, push a new `v0.2.X` version tag on the merged
commit. The workflow publishes `ClaudeUsageWidget-android.apk` on that
GitHub Release. Each future version needs a higher tag and the same signing
key.

If you installed a debug APK, remove it before installing the first release
APK. The release key differs from the debug key, and uninstalling removes
the app's local settings and widgets. A local APK signed with the release key
can update directly to the first GitHub release if the GitHub version is
higher.

Run `./scripts/smoke-daemon.sh --mobile` to check the mobile API locally.
