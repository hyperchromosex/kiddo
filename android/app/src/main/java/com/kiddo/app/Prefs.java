package com.kiddo.app;

import android.content.Context;
import android.content.SharedPreferences;

import java.util.ArrayList;
import java.util.List;
import java.util.UUID;

/** Datos del PC emparejado (los entrega el PC por adb al emparejar). */
final class Prefs {
    private final SharedPreferences p;

    Prefs(Context context) {
        p = context.getSharedPreferences("kiddo", Context.MODE_PRIVATE);
    }

    boolean isPaired() {
        return !token().isEmpty() && !fingerprint().isEmpty();
    }

    String pcName() { return p.getString("pc", ""); }
    String token() { return p.getString("token", ""); }
    String fingerprint() { return p.getString("fp", ""); }
    int linkPort() { return p.getInt("port", 53318); }
    int sendPort() { return p.getInt("sendPort", 53317); }

    /** IPs donde probar el PC: primero la última que funcionó. */
    List<String> hosts() {
        List<String> list = new ArrayList<>();
        String last = p.getString("lastHost", "");
        if (!last.isEmpty()) list.add(last);
        for (String h : p.getString("hosts", "").split(",")) {
            h = h.trim();
            if (!h.isEmpty() && !list.contains(h)) list.add(h);
        }
        return list;
    }

    void setLastHost(String host) {
        p.edit().putString("lastHost", host).apply();
    }

    String lastHost() { return p.getString("lastHost", ""); }

    /** En pausa: no buscar el PC hasta que el usuario (o el PC) lo pida. */
    boolean paused() { return p.getBoolean("paused", false); }

    void setPaused(boolean paused) { p.edit().putBoolean("paused", paused).apply(); }

    /** Identificador propio del teléfono (se crea una vez). */
    String phoneId() {
        String id = p.getString("id", "");
        if (id.isEmpty()) {
            id = UUID.randomUUID().toString();
            p.edit().putString("id", id).apply();
        }
        return id;
    }

    void savePairing(String pc, String hosts, int port, int sendPort, String fp, String token) {
        p.edit()
                .putString("pc", pc)
                .putString("hosts", hosts)
                .putInt("port", port)
                .putInt("sendPort", sendPort)
                .putString("fp", fp.toLowerCase())
                .putString("token", token)
                .putString("lastHost", "")
                .putBoolean("paused", false)
                .apply();
    }
}
