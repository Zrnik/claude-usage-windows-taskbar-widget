package io.github.zrnik.aiusagewidget;

import android.content.Context;

import java.io.IOException;
import java.net.HttpURLConnection;

import javax.net.ssl.HttpsURLConnection;
import javax.net.ssl.SSLException;

import org.json.JSONException;

final class UsageClient {
    private static final int MAX_RESPONSE_BYTES = 4 * 1_048_576;

    record Result(String body, String error) {}

    static Result fetch(Context context, WidgetPreferences.Connection connection) {
        HttpsURLConnection request = null;
        try {
            request = DaemonHttps.open(context, connection.endpoint(), connection.certificateSha256(),
                    connection.tailscale());
            request.setRequestMethod("GET");
            request.setRequestProperty("Authorization", "Bearer " + connection.token());
            int status = request.getResponseCode();
            if (status == HttpURLConnection.HTTP_UNAUTHORIZED || status == HttpURLConnection.HTTP_FORBIDDEN) {
                return error(context, R.string.authentication_failed);
            }
            if (status >= 300 && status < 400) {
                return error(context, R.string.redirect_rejected);
            }
            if (status != HttpURLConnection.HTTP_OK) {
                return new Result(null, context.getString(R.string.http_error, status));
            }
            String body = DaemonHttps.readResponse(request, MAX_RESPONSE_BYTES);
            UsageData.parse(body, false);
            return new Result(body, null);
        } catch (JSONException | DaemonHttps.InvalidResponse invalidResponse) {
            return error(context, R.string.response_invalid);
        } catch (SSLException invalidHttps) {
            return error(context, R.string.tls_error);
        } catch (DaemonHttps.TailscaleUnavailable noVpn) {
            return error(context, R.string.pairing_tailscale_offline);
        } catch (IOException connectionFailure) {
            return error(context, connection.tailscale() ? R.string.pairing_tailscale_unreachable
                    : R.string.cannot_connect);
        } finally {
            if (request != null) {
                request.disconnect();
            }
        }
    }

    private static Result error(Context context, int message) {
        return new Result(null, context.getString(message));
    }

    private UsageClient() {}
}
