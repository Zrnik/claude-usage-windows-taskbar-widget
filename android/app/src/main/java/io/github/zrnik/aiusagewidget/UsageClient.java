package io.github.zrnik.aiusagewidget;

import android.content.Context;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;

import javax.net.ssl.HttpsURLConnection;
import javax.net.ssl.SSLException;

import org.json.JSONException;

final class UsageClient {
    private static final int TIMEOUT_MILLIS = 8_000;
    private static final int MAX_RESPONSE_BYTES = 4 * 1_048_576;

    record Result(String body, String error) {}

    static Result fetch(Context context, WidgetPreferences.Connection connection) {
        HttpsURLConnection request = null;
        try {
            request = (HttpsURLConnection) new URL(connection.endpoint()).openConnection();
            request.setRequestMethod("GET");
            request.setInstanceFollowRedirects(false);
            request.setConnectTimeout(TIMEOUT_MILLIS);
            request.setReadTimeout(TIMEOUT_MILLIS);
            request.setUseCaches(false);
            request.setRequestProperty("Accept", "application/json");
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
            try (InputStream input = request.getInputStream()) {
                ByteArrayOutputStream bytes = new ByteArrayOutputStream();
                byte[] buffer = new byte[8192];
                int read;
                while ((read = input.read(buffer)) != -1) {
                    if (bytes.size() + read > MAX_RESPONSE_BYTES) {
                        return error(context, R.string.response_invalid);
                    }
                    bytes.write(buffer, 0, read);
                }
                String body = new String(bytes.toByteArray(), StandardCharsets.UTF_8);
                UsageData.parse(body, false);
                return new Result(body, null);
            }
        } catch (JSONException invalidResponse) {
            return error(context, R.string.response_invalid);
        } catch (SSLException invalidHttps) {
            return error(context, R.string.tls_error);
        } catch (IOException connectionFailure) {
            return error(context, R.string.cannot_connect);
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
