package com.kiddo.app;

import android.app.DownloadManager;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.ClipData;
import android.content.ClipDescription;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.media.MediaScannerConnection;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.Uri;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.util.Log;
import android.webkit.MimeTypeMap;
import android.widget.Toast;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.File;
import java.net.DatagramPacket;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.NetworkInterface;
import java.net.MulticastSocket;
import java.net.SocketTimeoutException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * Mantiene la conexión con el PC en segundo plano: portapapeles automático,
 * avisos de archivos que llegan y envío de archivos al PC.
 */
public class LinkService extends Service implements LinkClient.Listener {
    private static final String TAG = "kiddo";

    static final String ACTION_SEND_FILES = "com.kiddo.app.SEND_FILES";
    static final String ACTION_SEND_TEXT = "com.kiddo.app.SEND_TEXT";
    static final String EXTRA_TEXT = "text";
    static final String ACTION_STOP = "com.kiddo.app.STOP";
    static final String ACTION_RECONNECT = "com.kiddo.app.RECONNECT";

    private static final String CH_LINK = "link";
    private static final String CH_FILES = "files";
    private static final int ID_LINK = 1;
    private static final int ID_FILES = 2;

    // ---- Estado que muestra la pantalla principal
    static final int SEARCHING = 0, CONNECTED = 1, UNPAIRED = 2, PAUSED = 3;
    static volatile int state = SEARCHING;
    static volatile String connectedPc = "";
    /** Último problema de conexión, para mostrarlo en la pantalla (diagnóstico). */
    static volatile String lastError = "";
    private static volatile Runnable uiListener;

    static void setUiListener(Runnable r) { uiListener = r; }

    /** Arranca el servicio si el teléfono está emparejado y no está en pausa. */
    static void start(Context context) {
        Prefs prefs = new Prefs(context);
        if (!prefs.isPaired()) {
            state = UNPAIRED;
            return;
        }
        if (prefs.paused()) {
            state = PAUSED;
            return;
        }
        try {
            context.startForegroundService(new Intent(context, LinkService.class));
        } catch (Exception e) {
            Log.w(TAG, "No se pudo iniciar el servicio: " + e);
        }
    }

    /** Emparejamiento nuevo: reconectar de inmediato con los datos nuevos. */
    static void reconnect(Context context) {
        Prefs prefs = new Prefs(context);
        prefs.setPaused(false);
        if (!prefs.isPaired()) return;
        try {
            context.startForegroundService(new Intent(context, LinkService.class).setAction(ACTION_RECONNECT));
        } catch (Exception e) {
            Log.w(TAG, "No se pudo reconectar: " + e);
        }
    }

    /** Quita la pausa y empieza a buscar el PC (botón "Buscar mi PC", o el PC al abrir kiddo). */
    static void resume(Context context) {
        new Prefs(context).setPaused(false);
        start(context);
    }

    /** "Desconectar": avisa al PC para que cierre todo (pantalla incluida) y luego pausa. */
    static void disconnectAll(Context context) {
        try {
            context.startService(new Intent(context, LinkService.class).setAction(ACTION_STOP));
        } catch (Exception e) {
            pause(context);
        }
    }

    /** Deja de buscar el PC hasta que se pida de nuevo. */
    static void pause(Context context) {
        new Prefs(context).setPaused(true);
        state = PAUSED;
        context.stopService(new Intent(context, LinkService.class));
        Runnable r = uiListener;
        if (r != null) new Handler(Looper.getMainLooper()).post(r);
    }

    private Prefs prefs;
    private Handler main;
    /** Mensajes cortos (portapapeles). */
    private final ExecutorService io = Executors.newSingleThreadExecutor();
    /** Archivos, por separado: un envío grande no debe frenar el portapapeles. */
    private final ExecutorService transfers = Executors.newSingleThreadExecutor();
    private volatile boolean running;
    private volatile LinkClient client;
    private volatile String clientHost;
    private Thread loop;
    private final Object wake = new Object();
    private ClipboardManager clipboard;
    private String lastRemoteClip;
    private ConnectivityManager.NetworkCallback networkCallback;
    private volatile boolean denied;

    @Override
    public void onCreate() {
        super.onCreate();
        prefs = new Prefs(this);
        main = new Handler(Looper.getMainLooper());
        createChannels();
        goForeground();

        clipboard = (ClipboardManager) getSystemService(CLIPBOARD_SERVICE);
        clipboard.addPrimaryClipChangedListener(clipListener);

        // Al cambiar de red (por ejemplo, al llegar a casa) se busca el PC de inmediato.
        ConnectivityManager cm = (ConnectivityManager) getSystemService(CONNECTIVITY_SERVICE);
        networkCallback = new ConnectivityManager.NetworkCallback() {
            @Override
            public void onAvailable(Network network) {
                kick();
            }
        };
        try {
            cm.registerDefaultNetworkCallback(networkCallback);
        } catch (Exception ignored) {
        }

        running = true;
        loop = new Thread(this::connectLoop, "kiddo-link");
        loop.start();
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent != null) {
            String action = intent.getAction();
            if (ACTION_STOP.equals(action)) {
                // Avisar al PC (para que cierre también la pantalla) y después pausar.
                LinkClient c = client;
                if (c != null && c.isOpen()) {
                    io.execute(() -> {
                        c.sendDisconnect();
                        main.post(() -> pause(this));
                    });
                } else {
                    pause(this);
                }
                return START_NOT_STICKY;
            }
            if (ACTION_RECONNECT.equals(action) || intent.getBooleanExtra("kick", false)) {
                // Datos de emparejamiento nuevos: soltar la conexión vieja y buscar ya mismo.
                LinkClient c = client;
                if (c != null) c.close();
                kick();
            }
            if (ACTION_SEND_TEXT.equals(action)) {
                String text = intent.getStringExtra(EXTRA_TEXT);
                if (text != null && !text.isEmpty()) sendText(text);
            } else if (ACTION_SEND_FILES.equals(action)) {
                sendFiles(extractUris(intent));
            }
        }
        return START_STICKY;
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }

    @Override
    public void onDestroy() {
        running = false;
        if (prefs.paused()) state = PAUSED;
        LinkClient c = client;
        if (c != null) c.close();
        kick();
        clipboard.removePrimaryClipChangedListener(clipListener);
        try {
            ((ConnectivityManager) getSystemService(CONNECTIVITY_SERVICE)).unregisterNetworkCallback(networkCallback);
        } catch (Exception ignored) {
        }
        io.shutdownNow();
        transfers.shutdownNow();
        super.onDestroy();
    }

    // ------------------------------------------------------------------ conexión

    private void connectLoop() {
        int failures = 0;
        while (running) {
            if (prefs.paused()) {
                stopSelf();
                return;
            }
            if (!prefs.isPaired()) {
                setState(UNPAIRED, "");
                stopSelf();
                return;
            }
            setState(SEARCHING, "");

            // Sin Wi‑Fi (por ejemplo, fuera de casa con datos) no tiene sentido buscar: se espera
            // a que cambie la red (eso despierta este ciclo al instante) para no gastar batería.
            if (!onLocalNetwork()) {
                lastError = "El teléfono no está conectado a un Wi‑Fi";
                notifyUi();
                failures = 0;
                sleep(10 * 60_000);
                continue;
            }

            boolean connected = false;
            for (String host : prefs.hosts()) {
                if (!running) return;
                if (tryHost(host)) { connected = true; break; }
            }
            if (!connected && running) {
                // No respondió ninguna IP conocida: escuchar el "faro" del PC un rato.
                String host = listenForBeacon(8_000);
                if (host != null) connected = tryHost(host);
                else if (prefs.hosts().isEmpty()) lastError = "No conozco la IP del PC y no escuché su señal";
            }

            failures = connected ? 0 : Math.min(failures + 1, 100);
            // Si el PC rechazó el token, esperar más (el PC reempareja solo por adb).
            // Si el PC no aparece (apagado o suspendido), se busca cada vez menos seguido.
            long wait = denied ? 10_000
                    : connected ? 1000
                    : failures <= 5 ? 2000L * failures
                    : failures <= 15 ? 30_000
                    : 60_000;
            denied = false;
            if (running) sleep(wait);
        }
    }

    /** Conecta y atiende la conexión hasta que se corte. Devuelve true si llegó a conectarse. */
    private boolean tryHost(String host) {
        LinkClient c = new LinkClient(prefs, this, appVersion());
        if (!c.connect(host, 2500)) {
            lastError = host + " → " + c.lastError;
            Log.i(TAG, "No conectó a " + lastError);
            notifyUi();
            return false;
        }
        client = c;
        clientHost = host;
        try {
            c.run(host);
        } catch (SecurityException e) {
            denied = true;
            lastError = host + " → el PC no reconoce este emparejamiento; se arregla solo al conectar el teléfono por Wi‑Fi o cable con kiddo abierto";
            Log.w(TAG, "Rechazado: " + e.getMessage());
        } catch (Exception e) {
            lastError = host + " → se cortó: " + LinkClient.describe(e);
            Log.i(TAG, "Conexión terminada: " + e.getMessage());
        } finally {
            client = null;
            c.close();
        }
        return true;
    }

    /**
     * ¿Hay una red donde pueda estar el PC? Wi‑Fi, cable de red, o el teléfono compartiendo
     * sus datos con el PC (zona Wi‑Fi o cable USB): en ese caso Android no la cuenta como
     * "Wi‑Fi", así que se revisan las redes del teléfono una por una.
     */
    private boolean onLocalNetwork() {
        if (!localInterfaces().isEmpty()) return true;
        try {
            ConnectivityManager cm = (ConnectivityManager) getSystemService(CONNECTIVITY_SERVICE);
            for (Network n : cm.getAllNetworks()) {
                NetworkCapabilities nc = cm.getNetworkCapabilities(n);
                if (nc != null && (nc.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
                        || nc.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET))) return true;
            }
            return false;
        } catch (Exception e) {
            return true; // ante la duda, buscar
        }
    }

    /** Nombres de redes que no llevan al PC (datos móviles, túneles). */
    private static final String[] NOT_LAN = {"lo", "rmnet", "r_rmnet", "ccmni", "pdp", "v4-", "clat",
            "dummy", "tun", "ppp", "ip6tnl", "sit", "ifb", "seth", "ims"};

    /** Redes locales activas del teléfono (Wi‑Fi, zona Wi‑Fi, USB compartido…). */
    static List<NetworkInterface> localInterfaces() {
        List<NetworkInterface> out = new ArrayList<>();
        try {
            for (NetworkInterface ni : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!ni.isUp() || ni.isLoopback()) continue;
                String name = ni.getName();
                boolean skip = false;
                for (String p : NOT_LAN) if (name.startsWith(p)) { skip = true; break; }
                if (skip) continue;
                for (InetAddress a : Collections.list(ni.getInetAddresses())) {
                    if (a instanceof Inet4Address && a.isSiteLocalAddress()) { out.add(ni); break; }
                }
            }
        } catch (Exception ignored) {
        }
        return out;
    }

    private String listenForBeacon(int timeoutMs) {
        WifiManager wifi = (WifiManager) getApplicationContext().getSystemService(WIFI_SERVICE);
        WifiManager.MulticastLock lock = wifi.createMulticastLock("kiddo");
        lock.setReferenceCounted(false);
        MulticastSocket socket = null;
        try {
            lock.acquire();
            socket = new MulticastSocket(prefs.linkPort());
            // Escuchar en todas las redes locales (si el teléfono comparte datos, el PC está en la
            // zona Wi‑Fi y no en la red "principal" del teléfono).
            InetSocketAddress group = new InetSocketAddress(InetAddress.getByName("224.0.0.167"), prefs.linkPort());
            boolean joined = false;
            for (NetworkInterface ni : localInterfaces()) {
                try {
                    socket.joinGroup(group, ni);
                    joined = true;
                } catch (Exception ignored) {
                }
            }
            if (!joined) socket.joinGroup(InetAddress.getByName("224.0.0.167"));
            long deadline = System.currentTimeMillis() + timeoutMs;
            byte[] buf = new byte[2048];
            while (running && System.currentTimeMillis() < deadline) {
                socket.setSoTimeout((int) Math.max(200, deadline - System.currentTimeMillis()));
                DatagramPacket packet = new DatagramPacket(buf, buf.length);
                try {
                    socket.receive(packet);
                } catch (SocketTimeoutException e) {
                    break;
                }
                try {
                    JSONObject msg = new JSONObject(new String(packet.getData(), 0, packet.getLength(), StandardCharsets.UTF_8));
                    if (msg.optInt("kiddo") == 1 && prefs.fingerprint().equalsIgnoreCase(msg.optString("fp"))) {
                        return packet.getAddress().getHostAddress();
                    }
                } catch (Exception ignored) {
                }
            }
        } catch (Exception e) {
            Log.i(TAG, "Faro: " + e.getMessage());
        } finally {
            if (socket != null) socket.close();
            if (lock.isHeld()) lock.release();
        }
        return null;
    }

    private void sleep(long ms) {
        synchronized (wake) {
            try {
                wake.wait(ms);
            } catch (InterruptedException ignored) {
            }
        }
    }

    private void kick() {
        synchronized (wake) {
            wake.notifyAll();
        }
    }

    // ------------------------------------------------------------------ LinkClient.Listener

    private void notifyUi() {
        Runnable r = uiListener;
        if (r != null) main.post(r);
    }

    @Override
    public void onConnected(String pcName, String host) {
        lastError = "";
        prefs.setLastHost(host);
        setState(CONNECTED, pcName);
    }

    @Override
    public void onBye() {
        // kiddo se cerró en el PC: dejar de buscar hasta que vuelva a abrirse.
        main.post(() -> pause(this));
    }

    @Override
    public void onClip(String text) {
        main.post(() -> {
            lastRemoteClip = text;
            try {
                clipboard.setPrimaryClip(ClipData.newPlainText("kiddo", text));
            } catch (Exception e) {
                Log.w(TAG, "Portapapeles: " + e);
            }
        });
    }

    @Override
    public void onFiles(List<String> paths) {
        String[] arr = paths.toArray(new String[0]);
        final int total = arr.length;
        // Registrar en la galería y avisar. Con un archivo, el aviso lo abre directo.
        MediaScannerConnection.scanFile(this, arr, null, (path, uri) -> {
            if (total == 1) notifyFile(new File(path).getName(), uri);
        });
        if (total > 1) {
            Intent open = new Intent(DownloadManager.ACTION_VIEW_DOWNLOADS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            notifyFiles("Llegaron " + total + " archivos del PC", "Están en Download/kiddo", open);
        }
    }

    @Override
    public void onOffer(String host, JSONObject offer) {
        final String id = offer.optString("id");
        final int port = offer.optInt("port", prefs.sendPort());
        final JSONArray files = offer.optJSONArray("files");
        if (id.isEmpty() || files == null || files.length() == 0) return;
        final int total = files.length();
        JSONObject first = files.optJSONObject(0);
        notifyFiles("Recibiendo del PC…", total == 1 && first != null ? first.optString("name") : total + " archivos", null);
        transfers.execute(() -> {
            int ok = 0, failed = 0;
            String error = null;
            List<Receiver.Saved> saved = new ArrayList<>();
            for (int i = 0; i < total; i++) {
                JSONObject f = files.optJSONObject(i);
                if (f == null) { failed++; continue; }
                try {
                    saved.add(Receiver.download(this, prefs, host, port, id,
                            f.optString("id"), f.optString("token"), f.optString("name"), f.optLong("size", -1)));
                    ok++;
                } catch (Receiver.NoPermission e) {
                    failed++;
                    error = "permission";
                } catch (Exception e) {
                    failed++;
                    String m = String.valueOf(e.getMessage());
                    if (error == null && (m.contains("ENOSPC") || m.contains("No space"))) error = "space";
                    Log.w(TAG, "Descarga del PC: " + e);
                }
            }
            LinkClient c = client;
            if (c != null && c.isOpen()) c.sendOfferDone(id, ok, failed, error);
            announceReceived(saved, failed, error);
        });
    }

    /** Avisa en la galería y con una notificación lo que llegó del PC. */
    private void announceReceived(List<Receiver.Saved> saved, int failed, String error) {
        if ("permission".equals(error)) {
            Intent open = new Intent(this, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            notifyFiles("kiddo necesita un permiso", "Toca para permitir que guarde los archivos del PC", open);
            return;
        }
        if (saved.isEmpty()) {
            notifyFiles("No llegaron los archivos del PC",
                    "space".equals(error) ? "El teléfono no tiene espacio" : "Intenta de nuevo", null);
            return;
        }
        List<String> paths = new ArrayList<>();
        for (Receiver.Saved s : saved) if (s.path != null) paths.add(s.path);
        if (!paths.isEmpty()) MediaScannerConnection.scanFile(this, paths.toArray(new String[0]), null,
                (path, uri) -> { if (saved.size() == 1) notifyFile(new File(path).getName(), uri); });
        if (saved.size() == 1 && saved.get(0).uri != null) {
            notifyFile(saved.get(0).name, saved.get(0).uri);
        } else if (saved.size() > 1) {
            Intent open = new Intent(DownloadManager.ACTION_VIEW_DOWNLOADS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            String extra = failed > 0 ? " (" + failed + " fallaron)" : "";
            notifyFiles("Llegaron " + saved.size() + " archivos del PC" + extra, "Están en Download/kiddo", open);
        }
    }

    private void notifyFile(String name, Uri uri) {
        Intent open;
        if (uri != null) {
            String ext = MimeTypeMap.getFileExtensionFromUrl(name);
            String mime = ext == null ? null : MimeTypeMap.getSingleton().getMimeTypeFromExtension(ext.toLowerCase());
            open = new Intent(Intent.ACTION_VIEW)
                    .setDataAndType(uri, mime != null ? mime : "*/*")
                    .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
        } else {
            open = new Intent(DownloadManager.ACTION_VIEW_DOWNLOADS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        }
        notifyFiles("Llegó del PC: " + name, "Toca para abrirlo", open);
    }

    // ------------------------------------------------------------------ portapapeles

    private final ClipboardManager.OnPrimaryClipChangedListener clipListener = () -> {
        // En Android 9 esto funciona siempre; desde Android 10 solo con la app abierta.
        String text = readClipboard();
        if (text == null || text.isEmpty() || text.equals(lastRemoteClip)) return;
        lastRemoteClip = text;
        LinkClient c = client;
        if (c != null && c.isOpen()) io.execute(() -> c.sendClip(text));
    };

    private String readClipboard() {
        try {
            ClipData clip = clipboard.getPrimaryClip();
            if (clip == null || clip.getItemCount() == 0) return null;
            // Contraseñas: los gestores las marcan como "sensibles" (Android 13+). No se envían.
            ClipDescription d = clip.getDescription();
            if (d != null && d.getExtras() != null && d.getExtras().getBoolean("android.content.extra.IS_SENSITIVE")) return null;
            CharSequence cs = clip.getItemAt(0).coerceToText(this);
            return cs == null ? null : cs.toString();
        } catch (Exception e) {
            return null;
        }
    }

    // ------------------------------------------------------------------ enviar al PC

    private void sendText(String text) {
        LinkClient c = client;
        if (c == null || !c.isOpen()) {
            toast("Tu PC no está conectado");
            return;
        }
        lastRemoteClip = text;
        io.execute(() -> {
            c.sendClip(text);
            toast("Copiado en el portapapeles del PC");
        });
    }

    private void sendFiles(List<Uri> uris) {
        if (uris.isEmpty()) return;
        String host = clientHost != null && client != null ? clientHost : prefs.lastHost();
        if (host == null || host.isEmpty()) {
            toast("No encuentro tu PC. Revisa que kiddo esté abierto en el PC.");
            return;
        }
        final String target = host;
        notifyFiles("Enviando al PC…", uris.size() == 1 ? "1 archivo" : uris.size() + " archivos", null);
        transfers.execute(() -> {
            try {
                int sent = Uploader.upload(this, prefs, target, uris);
                notifyFiles("Enviado al PC", sent == 1 ? "1 archivo" : sent + " archivos", null);
            } catch (Exception e) {
                Log.w(TAG, "Envío: " + e);
                notifyFiles("No se pudo enviar al PC", String.valueOf(e.getMessage()), null);
            }
        });
    }

    static List<Uri> extractUris(Intent intent) {
        List<Uri> list = new ArrayList<>();
        ClipData clip = intent.getClipData();
        if (clip != null) {
            for (int i = 0; i < clip.getItemCount(); i++) {
                Uri u = clip.getItemAt(i).getUri();
                if (u != null && !list.contains(u)) list.add(u);
            }
        }
        if (intent.getData() != null && !list.contains(intent.getData())) list.add(intent.getData());
        return list;
    }

    // ------------------------------------------------------------------ avisos

    private void setState(int newState, String pc) {
        if (!running && newState != CONNECTED) return; // ya se detuvo
        state = newState;
        connectedPc = pc;
        updateForegroundNotification();
        Runnable r = uiListener;
        if (r != null) main.post(r);
    }

    private void createChannels() {
        NotificationManager nm = getSystemService(NotificationManager.class);
        NotificationChannel link = new NotificationChannel(CH_LINK, "Conexión con el PC", NotificationManager.IMPORTANCE_MIN);
        link.setShowBadge(false);
        nm.createNotificationChannel(link);
        nm.createNotificationChannel(new NotificationChannel(CH_FILES, "Archivos", NotificationManager.IMPORTANCE_DEFAULT));
    }

    private Notification linkNotification() {
        String text = state == CONNECTED ? "Conectado a " + connectedPc : "Buscando tu PC…";
        PendingIntent open = PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class),
                PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
        PendingIntent stop = PendingIntent.getService(this, 1,
                new Intent(this, LinkService.class).setAction(ACTION_STOP),
                PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
        return new Notification.Builder(this, CH_LINK)
                .setSmallIcon(R.drawable.ic_notify)
                .setContentTitle("kiddo")
                .setContentText(text)
                .setContentIntent(open)
                .addAction(new Notification.Action.Builder(null, "Detener", stop).build())
                .setOngoing(true)
                .setShowWhen(false)
                .build();
    }

    private void goForeground() {
        if (Build.VERSION.SDK_INT >= 29) {
            startForeground(ID_LINK, linkNotification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE);
        } else {
            startForeground(ID_LINK, linkNotification());
        }
    }

    private void updateForegroundNotification() {
        getSystemService(NotificationManager.class).notify(ID_LINK, linkNotification());
    }

    private void notifyFiles(String title, String text, Intent open) {
        Notification.Builder b = new Notification.Builder(this, CH_FILES)
                .setSmallIcon(R.drawable.ic_notify)
                .setContentTitle(title)
                .setContentText(text)
                .setAutoCancel(true);
        if (open != null) {
            b.setContentIntent(PendingIntent.getActivity(this, (int) System.currentTimeMillis(), open,
                    PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT));
        }
        getSystemService(NotificationManager.class).notify(ID_FILES, b.build());
    }

    private void toast(String text) {
        main.post(() -> Toast.makeText(this, text, Toast.LENGTH_SHORT).show());
    }

    private String appVersion() {
        try {
            return getPackageManager().getPackageInfo(getPackageName(), 0).versionName;
        } catch (Exception e) {
            return "?";
        }
    }
}
