package com.kiddo.app;

import android.content.Context;
import android.content.Intent;
import android.util.Log;

/** Guarda los datos de emparejamiento que manda el PC por adb (ver protocol/PROTOCOL.md). */
final class Pairing {
    private Pairing() {}

    /** Devuelve true si los datos eran válidos y quedaron guardados. */
    static boolean apply(Context context, Intent intent) {
        String fp = intent.getStringExtra("fp");
        String token = intent.getStringExtra("token");
        if (fp == null || token == null || fp.length() != 64 || token.length() < 32) {
            Log.w("kiddo", "Emparejamiento incompleto");
            return false;
        }
        new Prefs(context).savePairing(
                nz(intent.getStringExtra("pc")),
                nz(intent.getStringExtra("hosts")),
                intent.getIntExtra("port", 53318),
                intent.getIntExtra("sendPort", 53317),
                fp,
                token);
        Log.i("kiddo", "Emparejado con " + intent.getStringExtra("pc"));
        LinkService.reconnect(context);
        return true;
    }

    private static String nz(String s) {
        return s == null ? "" : s;
    }
}
