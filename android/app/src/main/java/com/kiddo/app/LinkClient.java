package com.kiddo.app;

import android.os.Build;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.IOException;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;

import javax.net.ssl.SSLSocket;
import javax.net.ssl.SSLSocketFactory;

/**
 * Una conexión con el PC (ver protocol/PROTOCOL.md, sección 3).
 * {@link #run} bloquea mientras la conexión esté viva.
 */
final class LinkClient {

    interface Listener {
        void onConnected(String pcName, String host);
        void onClip(String text);
        void onFiles(List<String> paths);
        /** kiddo se cerró en el PC. */
        void onBye();
        /** El PC ofrece archivos para descargar (envío PC → teléfono). */
        void onOffer(String host, JSONObject offer);
    }

    private static final int PING_EVERY_MS = 25_000;
    private static final int READ_TIMEOUT_MS = 70_000;

    private final Prefs prefs;
    private final Listener listener;
    private final String appVersion;
    private volatile SSLSocket socket;
    private volatile OutputStream out;
    private volatile boolean closed;
    /** Por qué falló el último intento de conexión (se muestra en la app para diagnosticar). */
    volatile String lastError = "";

    LinkClient(Prefs prefs, Listener listener, String appVersion) {
        this.prefs = prefs;
        this.listener = listener;
        this.appVersion = appVersion;
    }

    /** Intenta conectar a un host. Devuelve false si no responde (sin lanzar error). */
    boolean connect(String host, int timeoutMs) {
        try {
            SSLSocketFactory f = Pinned.socketFactory(prefs.fingerprint());
            Socket raw = new Socket();
            raw.connect(new InetSocketAddress(host, prefs.linkPort()), timeoutMs);
            SSLSocket s = (SSLSocket) f.createSocket(raw, host, prefs.linkPort(), true);
            s.setSoTimeout(10_000); // el saludo cifrado no debe tardar más de 10 s
            s.setTcpNoDelay(true);
            s.startHandshake();
            socket = s;
            out = s.getOutputStream();
            return true;
        } catch (Exception e) {
            lastError = describe(e);
            close();
            return false;
        }
    }

    /** Saluda, y luego atiende mensajes hasta que se corte. */
    void run(String host) throws Exception {
        SSLSocket s = socket;
        if (s == null) throw new IOException("sin conexión");
        BufferedReader in = new BufferedReader(new InputStreamReader(s.getInputStream(), StandardCharsets.UTF_8));

        JSONObject hello = new JSONObject()
                .put("t", "hello")
                .put("token", prefs.token())
                .put("id", prefs.phoneId())
                .put("name", Build.MODEL)
                .put("app", appVersion)
                .put("sdk", Build.VERSION.SDK_INT);
        send(hello);

        JSONObject first = new JSONObject(readLine(in));
        if (!"welcome".equals(first.optString("t"))) throw new SecurityException("El PC rechazó la conexión");
        s.setSoTimeout(READ_TIMEOUT_MS);
        listener.onConnected(first.optString("pc", prefs.pcName()), host);

        Thread pinger = new Thread(() -> {
            while (!closed) {
                try {
                    Thread.sleep(PING_EVERY_MS);
                    send(new JSONObject().put("t", "ping"));
                } catch (Exception e) {
                    close();
                    return;
                }
            }
        }, "kiddo-ping");
        pinger.setDaemon(true);
        pinger.start();

        try {
            while (!closed) {
                String line = readLine(in);
                if (line.isEmpty()) continue;
                JSONObject msg = new JSONObject(line);
                switch (msg.optString("t")) {
                    case "clip":
                        String text = msg.optString("text", "");
                        if (!text.isEmpty()) listener.onClip(text);
                        break;
                    case "files":
                        JSONArray arr = msg.optJSONArray("paths");
                        List<String> paths = new ArrayList<>();
                        if (arr != null) for (int i = 0; i < arr.length(); i++) paths.add(arr.getString(i));
                        if (!paths.isEmpty()) listener.onFiles(paths);
                        break;
                    case "offer":
                        listener.onOffer(host, msg);
                        break;
                    case "bye":
                        listener.onBye();
                        return;
                    default:
                        break; // pong u otros
                }
            }
        } finally {
            close();
        }
    }

    static String describe(Exception e) {
        String m = e.getMessage();
        String type = e.getClass().getSimpleName();
        return m == null || m.isEmpty() ? type : type + ": " + m;
    }

    private static String readLine(BufferedReader in) throws IOException {
        String line = in.readLine();
        if (line == null) throw new IOException("El PC cerró la conexión");
        return line;
    }

    /** Pide al PC que también cierre la pantalla y la conexión por Wi‑Fi (adb). */
    void sendDisconnect() {
        try {
            send(new JSONObject().put("t", "disconnect"));
        } catch (Exception ignored) {
        }
    }

    /** Le cuenta al PC cómo terminó un envío suyo. */
    void sendOfferDone(String id, int ok, int failed, String error) {
        try {
            JSONObject m = new JSONObject().put("t", "offer-done").put("id", id).put("ok", ok).put("failed", failed);
            if (error != null) m.put("error", error);
            send(m);
        } catch (Exception ignored) {
        }
    }

    void sendClip(String text) {
        try {
            send(new JSONObject().put("t", "clip").put("text", text));
        } catch (Exception ignored) {
            close();
        }
    }

    private void send(JSONObject msg) throws IOException {
        OutputStream o = out;
        if (o == null) throw new IOException("sin conexión");
        byte[] bytes = (msg.toString() + "\n").getBytes(StandardCharsets.UTF_8);
        synchronized (this) {
            o.write(bytes);
            o.flush();
        }
    }

    boolean isOpen() {
        return socket != null && !closed;
    }

    void close() {
        closed = true;
        try {
            if (socket != null) socket.close();
        } catch (Exception ignored) {
        }
    }
}
