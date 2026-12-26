package com.tvshow.receiver;

import android.content.Context;

import java.io.InputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.security.KeyStore;
import java.security.cert.Certificate;
import java.security.cert.CertificateFactory;

import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.SSLSocketFactory;
import javax.net.ssl.TrustManagerFactory;

/**
 * TLS client with certificate pinning to TVShow Local Root CA. Control, media
 * and HTTPS APK transfer all run over this TLS transport, so the LAN peer
 * cannot read or alter the screen/audio/control stream in transit.
 */
final class Tls {
    private static SSLSocketFactory factory;

    private Tls() {
    }

    static synchronized void init(Context context) throws Exception {
        if (factory != null) return;
        CertificateFactory cf = CertificateFactory.getInstance("X.509");
        Certificate ca;
        try (InputStream in = context.getResources().openRawResource(R.raw.tvshow_ca)) {
            ca = cf.generateCertificate(in);
        }
        KeyStore trust = KeyStore.getInstance(KeyStore.getDefaultType());
        trust.load(null, null);
        trust.setCertificateEntry("tvshow-local-ca", ca);
        TrustManagerFactory tmf = TrustManagerFactory.getInstance(
                TrustManagerFactory.getDefaultAlgorithm());
        tmf.init(trust);
        SSLContext sslContext = SSLContext.getInstance("TLS");
        sslContext.init(null, tmf.getTrustManagers(), null);
        factory = sslContext.getSocketFactory();
    }

    static Socket connect(Context context, String host, int port,
                          int connectTimeoutMs, int handshakeTimeoutMs) throws Exception {
        init(context);
        SSLSocketFactory f;
        synchronized (Tls.class) {
            f = factory;
        }
        Socket raw = new Socket();
        // Keep the kernel receive queue small so a burst cannot add hundreds
        // of milliseconds of bufferbloat ahead of the media reader.
        raw.setReceiveBufferSize(128 * 1024);
        raw.connect(new InetSocketAddress(host, port), connectTimeoutMs);
        raw.setTcpNoDelay(true);
        raw.setKeepAlive(true);
        SSLSocket ssl = (SSLSocket) f.createSocket(raw, host, port, true);
        ssl.setSoTimeout(handshakeTimeoutMs);
        try {
            ssl.startHandshake();
        } catch (Exception e) {
            try {
                ssl.close();
            } catch (Exception ignored) {
            }
            throw e;
        }
        return ssl;
    }
}
