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
        setResultCode(Pairing.apply(context, intent) ? 1 : 0);
    }

    private static String nz(String s) {
        return s == null ? "" : s;
    }
}
