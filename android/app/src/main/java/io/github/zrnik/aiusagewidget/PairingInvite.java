package io.github.zrnik.aiusagewidget;

import java.net.URI;
import java.net.URISyntaxException;
import java.time.Instant;

import org.json.JSONException;
import org.json.JSONObject;
import org.json.JSONTokener;

record PairingInvite(URI endpoint, String certificateSha256, String code, Instant expiresAt, boolean tailscale) {
    private static final String IPV4 = "(0|[1-9][0-9]{0,2})(\\.(0|[1-9][0-9]{0,2})){3}";

    static PairingInvite parse(String qr) throws JSONException, URISyntaxException {
        if (qr.length() > 2_048) {
            throw new JSONException("Invalid pairing QR");
        }
        JSONTokener input = new JSONTokener(qr);
        if (!(input.nextValue() instanceof JSONObject json) || input.nextClean() != 0
                || !Integer.valueOf(1).equals(json.opt("version"))) {
            throw new JSONException("Unsupported pairing QR");
        }
        String mode = requiredString(json, "mode");
        boolean tailscale = "tailscale".equals(mode);
        URI endpoint = new URI(requiredString(json, "endpoint"));
        byte[] address = parseAddress(endpoint.getHost());
        String certificate = requiredString(json, "certificateSha256");
        String code = requiredString(json, "code");
        if ((!tailscale && !"direct".equals(mode)) || !"https".equals(endpoint.getScheme())
                || address == null || !endpoint.getRawAuthority().equals(endpoint.getHost() + ":43197")
                || !endpoint.getRawPath().isEmpty() || endpoint.getRawQuery() != null
                || endpoint.getRawFragment() != null
                || !(tailscale ? isTailscaleAddress(address) : isDirectAddress(address))
                || !WidgetPreferences.validToken(certificate) || !WidgetPreferences.validToken(code)) {
            throw new JSONException("Invalid pairing QR");
        }
        return new PairingInvite(endpoint, certificate, code,
                Instant.parse(requiredString(json, "expiresAt")), tailscale);
    }

    static String requiredString(JSONObject json, String key) throws JSONException {
        if (json.opt(key) instanceof String value && !value.trim().isEmpty()) {
            return value;
        }
        throw new JSONException("Invalid pairing field");
    }

    static byte[] parseAddress(String host) {
        if (host == null || !host.matches(IPV4)) {
            return null;
        }
        String[] parts = host.split("\\.");
        byte[] address = new byte[4];
        for (int i = 0; i < address.length; i++) {
            int value = Integer.parseInt(parts[i]);
            if (value > 255) {
                return null;
            }
            address[i] = (byte) value;
        }
        return address;
    }

    static boolean isTailscaleAddress(byte[] address) {
        return address.length == 4 && address[0] == 100 && (address[1] & 0xC0) == 64;
    }

    private static boolean isDirectAddress(byte[] address) {
        int first = address[0] & 0xFF;
        int second = address[1] & 0xFF;
        return first != 0 && first != 127 && first < 224 && !(first == 169 && second == 254)
                && !isTailscaleAddress(address);
    }
}
