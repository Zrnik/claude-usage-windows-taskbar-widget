package io.github.zrnik.aiusagewidget;

import android.annotation.SuppressLint;
import android.content.Context;
import android.content.pm.PackageManager;
import android.net.ConnectivityManager;
import android.net.LinkProperties;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.RouteInfo;
import android.os.Build;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.InetAddress;
import java.net.Proxy;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.security.cert.Certificate;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;

import javax.net.ssl.HttpsURLConnection;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLException;
import javax.net.ssl.TrustManager;
import javax.net.ssl.X509TrustManager;

final class DaemonHttps {
    static final String TAILSCALE_PACKAGE = "com.tailscale.ipn";
    private static final int TIMEOUT_MILLIS = 8_000;

    static boolean tailscaleInstalled(Context context) {
        try {
            return context.getPackageManager().getApplicationInfo(TAILSCALE_PACKAGE, 0).enabled;
        } catch (PackageManager.NameNotFoundException missingPackage) {
            return false;
        }
    }

    static HttpsURLConnection open(Context context, String endpoint, String pin, boolean tailscale)
            throws IOException {
        URL url = new URL(endpoint);
        HttpsURLConnection request;
        if (tailscale) {
            Network network = tailscaleNetwork(context, url.getHost());
            request = (HttpsURLConnection) network.openConnection(url, Proxy.NO_PROXY);
        } else {
            request = (HttpsURLConnection) (pin.isEmpty()
                    ? url.openConnection() : url.openConnection(Proxy.NO_PROXY));
        }

        if (!pin.isEmpty()) {
            try {
                SSLContext ssl = SSLContext.getInstance("TLS");
                CertificatePin trust = new CertificatePin(pin);
                ssl.init(null, new TrustManager[] { trust }, null);
                request.setSSLSocketFactory(ssl.getSocketFactory());
                request.setHostnameVerifier((hostname, session) -> {
                    try {
                        return url.getHost().equals(hostname) && trust.matches(session.getPeerCertificates()[0]);
                    } catch (SSLException | GeneralSecurityException invalidCertificate) {
                        return false;
                    }
                });
            } catch (GeneralSecurityException invalidTls) {
                throw new SSLException("Cannot configure the daemon certificate pin", invalidTls);
            }
        }

        request.setInstanceFollowRedirects(false);
        request.setConnectTimeout(TIMEOUT_MILLIS);
        request.setReadTimeout(TIMEOUT_MILLIS);
        request.setUseCaches(false);
        request.setRequestProperty("Accept", "application/json");
        return request;
    }

    private static Network tailscaleNetwork(Context context, String host) throws IOException {
        byte[] address = PairingInvite.parseAddress(host);
        if (!tailscaleInstalled(context) || address == null || !PairingInvite.isTailscaleAddress(address)) {
            throw new TailscaleUnavailable();
        }

        ConnectivityManager manager = context.getSystemService(ConnectivityManager.class);
        Network network = manager.getActiveNetwork();
        NetworkCapabilities capabilities = network == null ? null : manager.getNetworkCapabilities(network);
        if (capabilities == null || !capabilities.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) {
            throw new TailscaleUnavailable();
        }
        // Android does not expose a third-party VPN's package name to ordinary apps.
        // Match the Tailscale tunnel address and the peer's route on the app's active VPN.
        LinkProperties properties = manager.getLinkProperties(network);
        if (properties == null || properties.getLinkAddresses().stream().noneMatch(
                link -> PairingInvite.isTailscaleAddress(link.getAddress().getAddress()))) {
            throw new TailscaleUnavailable();
        }
        InetAddress peer = InetAddress.getByAddress(address);
        RouteInfo bestRoute = null;
        for (RouteInfo route : properties.getRoutes()) {
            if (route.getDestination().contains(peer) && (bestRoute == null
                    || route.getDestination().getPrefixLength() > bestRoute.getDestination().getPrefixLength())) {
                bestRoute = route;
            }
        }
        if (bestRoute == null || properties.getInterfaceName() == null
                || !properties.getInterfaceName().equals(bestRoute.getInterface())
                || (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU
                    && bestRoute.getType() != RouteInfo.RTN_UNICAST)) {
            throw new TailscaleUnavailable();
        }
        return network;
    }

    static String readResponse(HttpsURLConnection request, int maxBytes) throws IOException {
        try (InputStream input = request.getInputStream()) {
            ByteArrayOutputStream bytes = new ByteArrayOutputStream();
            byte[] buffer = new byte[8192];
            int read;
            while ((read = input.read(buffer)) != -1) {
                if (bytes.size() + read > maxBytes) {
                    throw new InvalidResponse();
                }
                bytes.write(buffer, 0, read);
            }
            return new String(bytes.toByteArray(), StandardCharsets.UTF_8);
        }
    }

    static final class TailscaleUnavailable extends IOException {}
    static final class InvalidResponse extends IOException {}

    // Paired gateways use a self-signed certificate identified by its full DER fingerprint in the QR code.
    @SuppressLint("CustomX509TrustManager")
    private static final class CertificatePin implements X509TrustManager {
        private final byte[] expected = new byte[32];

        CertificatePin(String sha256) {
            for (int i = 0; i < expected.length; i++) {
                expected[i] = (byte) Integer.parseInt(sha256.substring(2 * i, 2 * i + 2), 16);
            }
        }

        boolean matches(Certificate leaf) throws GeneralSecurityException {
            return MessageDigest.isEqual(expected, MessageDigest.getInstance("SHA-256").digest(leaf.getEncoded()));
        }

        @Override
        public void checkServerTrusted(X509Certificate[] chain, String authType) throws CertificateException {
            try {
                if (chain == null || chain.length == 0 || !matches(chain[0])) {
                    throw new CertificateException("Unexpected daemon certificate");
                }
                chain[0].checkValidity();
            } catch (GeneralSecurityException invalidCertificate) {
                throw new CertificateException("Cannot verify daemon certificate", invalidCertificate);
            }
        }

        @Override
        public void checkClientTrusted(X509Certificate[] chain, String authType) throws CertificateException {
            throw new CertificateException("Client certificates are not supported");
        }

        @Override
        public X509Certificate[] getAcceptedIssuers() {
            return new X509Certificate[0];
        }
    }

    private DaemonHttps() {}
}
