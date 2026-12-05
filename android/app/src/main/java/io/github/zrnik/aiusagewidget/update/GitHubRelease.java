package io.github.zrnik.aiusagewidget.update;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.InterruptedIOException;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.TimeUnit;
import java.util.function.IntConsumer;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

final class GitHubRelease {
    private static final String REPOSITORY = "Zrnik/claude-usage-windows-taskbar-widget";
    private static final String APK_NAME = "ClaudeUsageWidget-android.apk";
    private static final Pattern TAG = Pattern.compile("v(0|[1-9][0-9]{0,3})\\.(0|[1-9][0-9]{0,2})\\.(0|[1-9][0-9]{0,2})");
    private static final int MAX_METADATA_BYTES = 2 * 1024 * 1024;
    private static final int MAX_APK_BYTES = 64 * 1024 * 1024;

    final long versionCode;
    private final String downloadUrl;
    private final long size;

    private GitHubRelease(long versionCode, String downloadUrl, long size) {
        this.versionCode = versionCode;
        this.downloadUrl = downloadUrl;
        this.size = size;
    }

    static GitHubRelease latest() throws IOException, JSONException {
        String metadataUrl = "https://api.github.com/repos/" + REPOSITORY + "/releases/latest";
        HttpURLConnection connection = connect(metadataUrl, "application/vnd.github+json");
        try {
            if (connection.getResponseCode() == HttpURLConnection.HTTP_NOT_FOUND) return null;
            requireSuccess(connection, MAX_METADATA_BYTES);
            ByteArrayOutputStream metadata = new ByteArrayOutputStream();
            try (InputStream input = connection.getInputStream()) {
                copy(input, metadata, MAX_METADATA_BYTES, null);
            }
            JSONObject release = new JSONObject(new String(metadata.toByteArray(), StandardCharsets.UTF_8));
            if (release.optBoolean("draft") || release.optBoolean("prerelease")) return null;

            String tag = release.getString("tag_name");
            Matcher version = TAG.matcher(tag);
            if (!version.matches()) return null;

            long versionCode = Long.parseLong(version.group(1)) * 1_000_000L
                    + Long.parseLong(version.group(2)) * 1_000L + Long.parseLong(version.group(3));
            if (versionCode < 1 || versionCode > 2_100_000_000L) return null;

            JSONArray assets = release.getJSONArray("assets");
            for (int i = 0; i < assets.length(); i++) {
                JSONObject asset = assets.getJSONObject(i);
                if (APK_NAME.equals(asset.optString("name")) && "uploaded".equals(asset.optString("state"))) {
                    long size = asset.getLong("size");
                    if (size <= 0 || size > MAX_APK_BYTES) throw new IOException("Invalid APK size");
                    return new GitHubRelease(versionCode,
                            "https://github.com/" + REPOSITORY + "/releases/download/" + tag + "/" + APK_NAME,
                            size);
                }
            }
            return null;
        } finally {
            connection.disconnect();
        }
    }

    void download(File file, IntConsumer progress) throws IOException {
        HttpURLConnection connection = connect(downloadUrl, "application/octet-stream");
        try {
            requireSuccess(connection, size);
            try (InputStream input = connection.getInputStream(); OutputStream output = new FileOutputStream(file)) {
                if (copy(input, output, size, progress) != size) throw new IOException("Incomplete APK download");
            }
        } finally {
            connection.disconnect();
        }
    }

    private static HttpURLConnection connect(String address, String accept) throws IOException {
        URL url = new URL(address);
        for (int redirects = 0; redirects < 5; redirects++) {
            String host = url.getHost();
            if (!"https".equals(url.getProtocol()) || url.getUserInfo() != null
                    || (url.getPort() != -1 && url.getPort() != 443)
                    || !("api.github.com".equals(host) || "github.com".equals(host)
                    || "release-assets.githubusercontent.com".equals(host) || "objects.githubusercontent.com".equals(host))) {
                throw new IOException("Untrusted update URL");
            }

            HttpURLConnection connection = (HttpURLConnection) url.openConnection();
            connection.setInstanceFollowRedirects(false);
            connection.setConnectTimeout(10_000);
            connection.setReadTimeout(15_000);
            connection.setRequestProperty("Accept", accept);
            connection.setRequestProperty("Accept-Encoding", "identity");
            try {
                int status = connection.getResponseCode();
                if (status != 301 && status != 302 && status != 303 && status != 307 && status != 308) {
                    return connection;
                }
                String location = connection.getHeaderField("Location");
                if (location == null) throw new IOException("Update redirect without a location");
                url = new URL(url, location);
            } catch (IOException | RuntimeException error) {
                connection.disconnect();
                throw error;
            }
            connection.disconnect();
        }
        throw new IOException("Too many update redirects");
    }

    private static void requireSuccess(HttpURLConnection connection, long limit) throws IOException {
        int status = connection.getResponseCode();
        if (status != HttpURLConnection.HTTP_OK) throw new IOException("GitHub returned HTTP " + status);
        if (connection.getContentLengthLong() > limit) throw new IOException("Update response exceeds size limit");
    }

    private static long copy(InputStream input, OutputStream output, long limit, IntConsumer progress)
            throws IOException {
        byte[] buffer = new byte[32 * 1024];
        long total = 0;
        long start = System.nanoTime();
        int lastPercent = 0;
        if (progress != null) progress.accept(lastPercent);
        int count;
        while ((count = input.read(buffer)) != -1) {
            if (Thread.currentThread().isInterrupted()) throw new InterruptedIOException("Update interrupted");
            if (System.nanoTime() - start > TimeUnit.MINUTES.toNanos(2)) throw new IOException("Update timed out");
            total += count;
            if (total > limit) throw new IOException("Update response exceeds size limit");
            output.write(buffer, 0, count);
            if (progress != null) {
                int percent = (int) (total * 100 / limit);
                if (percent != lastPercent) {
                    progress.accept(percent);
                    lastPercent = percent;
                }
            }
        }
        return total;
    }
}
