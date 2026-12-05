package io.github.zrnik.aiusagewidget;

import android.content.Context;
import android.content.SharedPreferences;

import java.net.URI;
import java.net.URISyntaxException;
import java.util.Collections;
import java.util.Locale;

import org.json.JSONException;

final class WidgetPreferences {
    static final String SNAPSHOT = "snapshot";
    static final String UPDATED_AT = "updated_at";
    static final String ERROR = "error";
    private static final String URL = "endpoint";
    private static final String TOKEN = "token";
    private static final String HIDE_EARNINGS = "hide_earnings";
    private static final String SHOW_TOGGL = "service:toggl";
    static final String CONNECTION_REVISION = "connection_revision";
    private static final String CERTIFICATE_PIN = "certificate_pin";
    private static final String TAILSCALE_CONNECTION = "tailscale_connection";

    record Connection(String endpoint, String token, String certificateSha256, boolean tailscale, long revision) {
        boolean isConfigured() {
            return !endpoint.isEmpty() && !token.isEmpty();
        }

        boolean isPaired() {
            return !certificateSha256.isEmpty();
        }
    }

    final SharedPreferences storage;

    WidgetPreferences(Context context) {
        storage = context.getSharedPreferences("widget", Context.MODE_PRIVATE);
    }

    static boolean validEndpoint(String endpoint) {
        try {
            URI uri = new URI(endpoint);
            return "https".equalsIgnoreCase(uri.getScheme()) && uri.getHost() != null
                    && uri.getRawUserInfo() == null && uri.getRawFragment() == null
                    && uri.getPort() <= 65535 && !uri.getRawPath().isEmpty()
                    && (uri.getPort() == -1 || uri.getPort() > 0);
        } catch (URISyntaxException invalidUri) {
            return false;
        }
    }

    static boolean validToken(String token) {
        return token.matches("[0-9a-fA-F]{64}");
    }

    Connection connection() {
        return new Connection(storage.getString(URL, ""), storage.getString(TOKEN, ""),
                storage.getString(CERTIFICATE_PIN, ""), storage.getBoolean(TAILSCALE_CONNECTION, false),
                storage.getLong(CONNECTION_REVISION, 0));
    }

    void saveConnection(String endpoint, String token) {
        Connection oldConnection = connection();
        if (!oldConnection.isPaired() && endpoint.equals(oldConnection.endpoint())
                && token.equals(oldConnection.token())) {
            return;
        }
        storage.edit().putString(URL, endpoint).putString(TOKEN, token)
                .remove(CERTIFICATE_PIN).remove(TAILSCALE_CONNECTION)
                .putLong(CONNECTION_REVISION, oldConnection.revision() + 1)
                .remove(SNAPSHOT).remove(UPDATED_AT).remove(ERROR).apply();
    }

    void savePairing(PairingInvite invite, String token) {
        Connection oldConnection = connection();
        String endpoint = invite.endpoint() + "/v1/usage";
        String pin = invite.certificateSha256().toLowerCase(Locale.ROOT);
        SharedPreferences.Editor editor = storage.edit().putString(URL, endpoint).putString(TOKEN, token)
                .putString(CERTIFICATE_PIN, pin).putBoolean(TAILSCALE_CONNECTION, invite.tailscale())
                .putLong(CONNECTION_REVISION, oldConnection.revision() + 1).remove(ERROR);
        if (!endpoint.equals(oldConnection.endpoint()) || !pin.equals(oldConnection.certificateSha256())
                || invite.tailscale() != oldConnection.tailscale()) {
            editor.remove(SNAPSHOT).remove(UPDATED_AT);
        }
        editor.apply();
    }

    UsageData.Snapshot snapshot() {
        return snapshot(false);
    }

    UsageData.Snapshot snapshotWithHistory() {
        return snapshot(true);
    }

    private UsageData.Snapshot snapshot(boolean includeHistory) {
        try {
            return UsageData.parse(storage.getString(SNAPSHOT, "{\"accounts\":[]}"), includeHistory);
        } catch (JSONException invalidCache) {
            return new UsageData.Snapshot(Collections.emptyList(), null);
        }
    }

    boolean hideEarnings() {
        return storage.getBoolean(HIDE_EARNINGS, true);
    }

    void setHideEarnings(boolean enabled) {
        storage.edit().putBoolean(HIDE_EARNINGS, enabled).apply();
    }

    boolean togglVisible() {
        return storage.getBoolean(SHOW_TOGGL, true);
    }

    void setTogglVisible(boolean visible) {
        storage.edit().putBoolean(SHOW_TOGGL, visible).apply();
    }

    boolean serviceVisible(UsageData.Service service) {
        return storage.getBoolean("service:" + service.key, true);
    }

    void setServiceVisible(UsageData.Service service, boolean visible) {
        storage.edit().putBoolean("service:" + service.key, visible).apply();
    }

    boolean limitVisible(UsageData.Account account, UsageData.Limit limit) {
        return storage.getBoolean(limitKey(account, limit), true);
    }

    void setLimitVisible(UsageData.Account account, UsageData.Limit limit, boolean visible) {
        storage.edit().putBoolean(limitKey(account, limit), visible).apply();
    }

    private String limitKey(UsageData.Account account, UsageData.Limit limit) {
        return "limit:" + account.service().key + ":" + account.id().length()
                + ":" + account.id() + ":" + limit.label();
    }
}
