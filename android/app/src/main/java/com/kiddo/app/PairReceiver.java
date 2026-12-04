package com.kiddo.app;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.util.Log;

/**
 * Recibe los datos del PC al emparejar. Solo adb puede llamarlo
 * (el manifiesto exige el permiso DUMP, que tiene únicamente el usuario "shell").
 */
public class PairReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context context, Intent intent) {
        // El PC abrió kiddo: volver a buscarlo.
        if ("com.kiddo.app.WAKE".equals(intent.getAction())) {
            if (new Prefs(context).isPaired()) LinkService.reconnect(context);
            setResultCode(1);
            return;
        }
        String fp = intent.getStringExtra("fp");
        String token = intent.getStringExtra("token");
        if (fp == null || token == null || fp.length() != 64 || token.length() < 32) {
            Log.w("kiddo", "Emparejamiento incompleto");
            setResultCode(0);
            return;
        }
        new Prefs(context).savePairing(
                nz(intent.getStringExtra("pc")),
                nz(intent.getStringExtra("hosts")),
                intent.getIntExtra("port", 53318),
                intent.getIntExtra("sendPort", 53317),
                fp,
                token);
        Log.i("kiddo", "Emparejado con " + intent.getStringExtra("pc"));
        setResultCode(1);
        LinkService.reconnect(context);
    }

    private static String nz(String s) {
        return s == null ? "" : s;
    }
}
