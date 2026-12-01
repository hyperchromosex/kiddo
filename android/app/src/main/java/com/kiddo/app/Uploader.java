package com.kiddo.app;

import android.content.ContentResolver;
import android.content.Context;
import android.database.Cursor;
import android.net.Uri;
import android.os.Build;
import android.provider.OpenableColumns;

import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.util.List;

import javax.net.ssl.HttpsURLConnection;

/**
 * Envía archivos al PC con la API de LocalSend v2.1 (la misma que ya entiende kiddo en Windows).
 * El token de emparejamiento va como PIN, así el PC los acepta sin preguntar.
 */
final class Uploader {
    private Uploader() {}

    private static final class Item {
        Uri uri;
        String name;
        long size;
        String mime;
    }

    static int upload(Context context, Prefs prefs, String host, List<Uri> uris) throws Exception {
        ContentResolver cr = context.getContentResolver();
        Item[] items = new Item[uris.size()];
        JSONObject files = new JSONObject();
        for (int i = 0; i < uris.size(); i++) {
            Item it = describe(cr, uris.get(i));
            items[i] = it;
            files.put("f" + i, new JSONObject()
                    .put("id", "f" + i)
                    .put("fileName", it.name)
                    .put("size", it.size)
                    .put("fileType", it.mime));
        }

        JSONObject info = new JSONObject()
                .put("alias", Build.MODEL)
                .put("version", "2.1")
                .put("deviceModel", Build.MANUFACTURER)
                .put("deviceType", "mobile")
                .put("fingerprint", "kiddo-" + prefs.phoneId())
                .put("port", prefs.sendPort())
                .put("protocol", "https")
                .put("download", false);

        String base = "https://" + host + ":" + prefs.sendPort() + "/api/localsend/v2/";
        String pin = URLEncoder.encode(prefs.token(), "UTF-8");
        JSONObject body = new JSONObject().put("info", info).put("files", files);

        HttpsURLConnection prep = open(prefs, base + "prepare-upload?pin=" + pin);
        prep.setRequestMethod("POST");
        prep.setRequestProperty("Content-Type", "application/json");
        byte[] json = body.toString().getBytes(StandardCharsets.UTF_8);
        prep.setFixedLengthStreamingMode(json.length);
        try (OutputStream os = prep.getOutputStream()) {
            os.write(json);
        }
        int code = prep.getResponseCode();
        if (code == 204) return 0;
        if (code == 409) throw new IOException("El PC está recibiendo otro envío. Intenta en un momento.");
        if (code == 403 || code == 401) throw new IOException("El PC no aceptó el envío. Empareja de nuevo desde kiddo en el PC.");
        if (code != 200) throw new IOException("El PC respondió " + code);
        JSONObject resp = new JSONObject(readAll(prep.getInputStream()));
        String session = resp.getString("sessionId");
        JSONObject tokens = resp.getJSONObject("files");

        int sent = 0;
        for (int i = 0; i < items.length; i++) {
            String id = "f" + i;
            String url = base + "upload?sessionId=" + session + "&fileId=" + id + "&token=" + tokens.getString(id);
            HttpsURLConnection up = open(prefs, url);
            up.setRequestMethod("POST");
            up.setRequestProperty("Content-Type", "application/octet-stream");
            if (items[i].size >= 0) up.setFixedLengthStreamingMode(items[i].size);
            else up.setChunkedStreamingMode(64 * 1024);
            try (InputStream in = cr.openInputStream(items[i].uri); OutputStream os = up.getOutputStream()) {
                if (in == null) throw new IOException("No se pudo leer " + items[i].name);
                byte[] buf = new byte[64 * 1024];
                int n;
                while ((n = in.read(buf)) > 0) os.write(buf, 0, n);
            }
            int c = up.getResponseCode();
            if (c != 200) throw new IOException("Falló " + items[i].name + " (" + c + ")");
            up.disconnect();
            sent++;
        }
        return sent;
    }

    private static HttpsURLConnection open(Prefs prefs, String url) throws Exception {
        HttpsURLConnection c = (HttpsURLConnection) new URL(url).openConnection();
        c.setSSLSocketFactory(Pinned.socketFactory(prefs.fingerprint()));
        c.setHostnameVerifier(Pinned.ANY_HOST);
        c.setConnectTimeout(5000);
        c.setReadTimeout(120_000);
        c.setDoOutput(true);
        return c;
    }

    private static Item describe(ContentResolver cr, Uri uri) {
        Item it = new Item();
        it.uri = uri;
        it.name = "archivo";
        it.size = -1;
        try (Cursor c = cr.query(uri, new String[]{OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE}, null, null, null)) {
            if (c != null && c.moveToFirst()) {
                int ni = c.getColumnIndex(OpenableColumns.DISPLAY_NAME);
                int si = c.getColumnIndex(OpenableColumns.SIZE);
                if (ni >= 0 && !c.isNull(ni)) it.name = c.getString(ni);
                if (si >= 0 && !c.isNull(si)) it.size = c.getLong(si);
            }
        } catch (Exception ignored) {
        }
        if ("archivo".equals(it.name) && uri.getLastPathSegment() != null) it.name = uri.getLastPathSegment();
        String mime = cr.getType(uri);
        it.mime = mime != null ? mime : "application/octet-stream";
        return it;
    }

    private static String readAll(InputStream in) throws IOException {
        ByteArrayOutputStream bos = new ByteArrayOutputStream();
        byte[] buf = new byte[8192];
        int n;
        while ((n = in.read(buf)) > 0) bos.write(buf, 0, n);
        in.close();
        return bos.toString("UTF-8");
    }
}
