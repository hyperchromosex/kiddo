package com.kiddo.app;

import java.security.MessageDigest;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;

import javax.net.ssl.HostnameVerifier;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLSocketFactory;
import javax.net.ssl.TrustManager;
import javax.net.ssl.X509TrustManager;

/**
 * Conexiones cifradas que solo confían en TU PC: se compara la huella SHA‑256 de su
 * certificado con la que el PC entregó al emparejar (por adb).
 */
final class Pinned {
    private Pinned() {}

    static SSLSocketFactory socketFactory(final String expectedFingerprint) throws Exception {
        TrustManager tm = new X509TrustManager() {
            @Override
            public void checkClientTrusted(X509Certificate[] chain, String authType) throws CertificateException {
                throw new CertificateException("no aplica");
            }

            @Override
            public void checkServerTrusted(X509Certificate[] chain, String authType) throws CertificateException {
                if (chain == null || chain.length == 0) throw new CertificateException("sin certificado");
                String fp = sha256(chain[0].getEncoded());
                if (!fp.equalsIgnoreCase(expectedFingerprint)) {
                    throw new CertificateException("Este no es tu PC (huella distinta)");
                }
            }

            @Override
            public X509Certificate[] getAcceptedIssuers() {
                return new X509Certificate[0];
            }
        };
        SSLContext ctx = SSLContext.getInstance("TLS");
        ctx.init(null, new TrustManager[]{tm}, null);
        return ctx.getSocketFactory();
    }

    /** La identidad ya se verificó con la huella; el nombre del host no importa (es una IP local). */
    static final HostnameVerifier ANY_HOST = (hostname, session) -> true;

    static String sha256(byte[] data) {
        try {
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            byte[] h = md.digest(data);
            StringBuilder sb = new StringBuilder();
            for (byte b : h) sb.append(String.format("%02x", b));
            return sb.toString();
        } catch (Exception e) {
            throw new RuntimeException(e);
        }
    }
}
