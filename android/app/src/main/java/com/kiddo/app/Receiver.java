package com.kiddo.app;

import android.Manifest;
import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Context;
import android.content.pm.PackageManager;
import android.net.Uri;
import android.os.Build;
import android.os.Environment;
import android.provider.MediaStore;
import android.webkit.MimeTypeMap;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.URL;
import java.net.URLEncoder;
import java.util.ArrayList;
import java.util.List;

import javax.net.ssl.HttpsURLConnection;

/**
 * Descarga del PC los archivos que este ofrece (envíos PC → teléfono sin modo de depuración)
 * y los guarda en Download/kiddo. Ver protocol/PROTOCOL.md.
 */
final class Receiver {
    private Receiver() {}

    /** Android 9: falta el permiso para guardar en Download. */
    static final class NoPermission extends IOException {
        NoPermission() { super("Falta el permiso para guardar archivos"); }
    }

    static final class Saved {
        String name;
        /** Android 10+: dónde quedó (ya visible en la galería y en Descargas). */
        Uri uri;
        /** Android 9: ruta del archivo (hay que avisarle a la galería). */
        String path;
    }

    static Saved download(Context context, Prefs prefs, String host, int port,
                          String offerId, String fileId, String token, String name, long size) throws Exception {
        String url = "https://" + host + ":" + port + "/kiddo/v1/download"
                + "?offer=" + enc(offerId) + "&file=" + enc(fileId) + "&token=" + enc(token);
        HttpsURLConnection c = (HttpsURLConnection) new URL(url).openConnection();
        c.setSSLSocketFactory(Pinned.socketFactory(prefs.fingerprint()));
        c.setHostnameVerifier(Pinned.ANY_HOST);
        c.setConnectTimeout(5000);
        c.setReadTimeout(60_000);
        try {
            int code = c.getResponseCode();
            if (code != 200) throw new IOException("El PC respondió " + code);
            try (InputStream in = c.getInputStream()) {
                return save(context, name, in, size);
            }
        } finally {
            c.disconnect();
        }
    }

    static boolean canSave(Context context) {
        return Build.VERSION.SDK_INT >= 29
                || context.checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED;
    }

    private static Saved save(Context context, String name, InputStream in, long size) throws IOException {
        List<String> parts = cleanPath(name);
        String fileName = parts.remove(parts.size() - 1);
        String sub = String.join("/", parts);
        Saved saved = new Saved();
        saved.name = fileName;

        if (Build.VERSION.SDK_INT >= 29) {
            ContentResolver cr = context.getContentResolver();
            ContentValues v = new ContentValues();
            v.put(MediaStore.MediaColumns.DISPLAY_NAME, fileName);
            v.put(MediaStore.MediaColumns.MIME_TYPE, mime(fileName));
            v.put(MediaStore.MediaColumns.RELATIVE_PATH,
                    Environment.DIRECTORY_DOWNLOADS + "/kiddo" + (sub.isEmpty() ? "" : "/" + sub));
            v.put(MediaStore.MediaColumns.IS_PENDING, 1);
            // Si ya existe un archivo con ese nombre, Android le pone "nombre (1)" solo.
            Uri uri = cr.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, v);
            if (uri == null) throw new IOException("No se pudo crear el archivo");
            try (OutputStream os = cr.openOutputStream(uri)) {
                if (os == null) throw new IOException("No se pudo escribir el archivo");
                copy(in, os, size);
            } catch (IOException | RuntimeException e) {
                try { cr.delete(uri, null, null); } catch (Exception ignored) { }
                throw e;
            }
            v.clear();
            v.put(MediaStore.MediaColumns.IS_PENDING, 0);
            cr.update(uri, v, null, null);
            saved.uri = uri;
            return saved;
        }

        if (!canSave(context)) throw new NoPermission();
        @SuppressWarnings("deprecation")
        File downloads = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS);
        File dir = new File(downloads, "kiddo" + (sub.isEmpty() ? "" : "/" + sub));
        if (!dir.isDirectory() && !dir.mkdirs()) throw new IOException("No se pudo crear la carpeta");
        File out = unique(dir, fileName);
        File part = new File(dir, "." + out.getName() + ".part");
        try (OutputStream os = new FileOutputStream(part)) {
            copy(in, os, size);
        } catch (IOException | RuntimeException e) {
            part.delete();
            throw e;
        }
        if (!part.renameTo(out)) {
            part.delete();
            throw new IOException("No se pudo guardar " + fileName);
        }
        saved.path = out.getAbsolutePath();
        return saved;
    }

    private static void copy(InputStream in, OutputStream os, long expected) throws IOException {
        byte[] buf = new byte[64 * 1024];
        long total = 0;
        int n;
        while ((n = in.read(buf)) > 0) {
            os.write(buf, 0, n);
            total += n;
        }
        if (expected >= 0 && total != expected) throw new IOException("Llegó incompleto");
    }

    /** "Vacaciones/Día 1/foto.jpg" → partes seguras (sin "..", sin caracteres raros). */
    static List<String> cleanPath(String name) {
        List<String> out = new ArrayList<>();
        for (String raw : (name == null ? "" : name).split("[/\\\\]")) {
            String p = raw.replaceAll("[\\x00-\\x1f:*?\"<>|]", "_").trim();
            if (p.isEmpty() || p.equals(".") || p.equals("..")) continue;
            if (p.length() > 120) p = p.substring(0, 120);
            out.add(p);
        }
        if (out.isEmpty()) out.add("archivo");
        return out;
    }

    private static File unique(File dir, String name) {
        File f = new File(dir, name);
        if (!f.exists()) return f;
        int dot = name.lastIndexOf('.');
        String stem = dot > 0 ? name.substring(0, dot) : name;
        String ext = dot > 0 ? name.substring(dot) : "";
        for (int i = 1; ; i++) {
            f = new File(dir, stem + " (" + i + ")" + ext);
            if (!f.exists()) return f;
        }
    }

    static String mime(String fileName) {
        int dot = fileName.lastIndexOf('.');
        String ext = dot >= 0 ? fileName.substring(dot + 1).toLowerCase() : "";
        String m = MimeTypeMap.getSingleton().getMimeTypeFromExtension(ext);
        return m != null ? m : "application/octet-stream";
    }

    private static String enc(String s) throws IOException {
        return URLEncoder.encode(s == null ? "" : s, "UTF-8");
    }
}
