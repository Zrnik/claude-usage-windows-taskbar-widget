package io.github.zrnik.aiusagewidget;

import android.content.Context;
import android.os.Build;

import java.io.IOException;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.nio.charset.StandardCharsets;
import java.time.Instant;

import javax.net.ssl.HttpsURLConnection;
import javax.net.ssl.SSLException;

import org.json.JSONException;
import org.json.JSONObject;

final class PairingClient {
    record Result(String token, int error) {}

    static Result pair(Context context, PairingInvite invite) {
        if (!invite.expiresAt().isAfter(Instant.now())) {
            return error(R.string.pairing_expired);
        }
        if (!DaemonHttps.tailscaleInstalled(context)) {
            return error(R.string.pairing_tailscale_required);
        }
        HttpsURLConnection request = null;
        try {
            String name = Build.MODEL.replaceAll("\\p{Cc}", "").trim();
            if (name.length() > 100) {
                name = name.substring(0, Character.isHighSurrogate(name.charAt(99)) ? 99 : 100).trim();
            }
            byte[] body = new JSONObject().put("code", invite.code())
                    .put("deviceName", name.isEmpty() ? "Android" : name)
                    .toString().getBytes(StandardCharsets.UTF_8);
            request = DaemonHttps.open(context, invite.endpoint() + "/v1/pair", invite.certificateSha256(),
                    invite.tailscale());
            request.setRequestMethod("POST");
            request.setDoOutput(true);
            request.setRequestProperty("Content-Type", "application/json");
            request.setFixedLengthStreamingMode(body.length);
            try (OutputStream output = request.getOutputStream()) {
                output.write(body);
            }

            int status = request.getResponseCode();
            if (status >= 300 && status < 400) {
                return error(R.string.redirect_rejected);
            }
            if (status == HttpURLConnection.HTTP_FORBIDDEN) {
                return error(invite.tailscale() ? R.string.pairing_tailscale_denied : R.string.pairing_denied);
            }
            if (status == HttpURLConnection.HTTP_BAD_REQUEST || status == HttpURLConnection.HTTP_UNAUTHORIZED
                    || status == HttpURLConnection.HTTP_CONFLICT || status == HttpURLConnection.HTTP_GONE) {
                return error(R.string.pairing_expired);
            }
            if (status != HttpURLConnection.HTTP_OK && status != HttpURLConnection.HTTP_CREATED) {
                return error(R.string.pairing_denied);
            }

            JSONObject response = new JSONObject(DaemonHttps.readResponse(request, 4_096));
            PairingInvite.requiredString(response, "id");
            String token = PairingInvite.requiredString(response, "token");
            return WidgetPreferences.validToken(token) ? new Result(token, 0) : error(R.string.response_invalid);
        } catch (JSONException | DaemonHttps.InvalidResponse invalidResponse) {
            return error(R.string.response_invalid);
        } catch (SSLException invalidHttps) {
            return error(R.string.pairing_tls_error);
        } catch (DaemonHttps.TailscaleUnavailable noVpn) {
            return error(R.string.pairing_tailscale_offline);
        } catch (IOException failure) {
            return error(invite.tailscale() ? R.string.pairing_tailscale_unreachable : R.string.cannot_connect);
        } finally {
            if (request != null) {
                request.disconnect();
            }
        }
    }

    private static Result error(int message) {
        return new Result(null, message);
    }

    private PairingClient() {}
}
