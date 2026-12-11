package com.kiddo.app;

import android.app.Activity;
import android.content.Intent;
import android.os.Bundle;

/**
 * Emparejar con una pantalla invisible en vez de un "broadcast": Android abre las pantallas
 * al instante, mientras que los broadcasts pueden quedar minutos en cola justo después de
 * instalar una app. Solo adb puede abrirla (permiso DUMP en el manifiesto).
 */
public class PairActivity extends Activity {
    private boolean wake;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        wake = getIntent().getBooleanExtra("wake", false);
        if (wake) return; // se atiende en onResume, cuando Android ya la considera visible
        Pairing.apply(this, getIntent());
        startActivity(new Intent(this, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
        finish();
    }

    /**
     * "Despertar": kiddo se abrió en el PC y la app estaba en pausa. En Android 12+ solo una
     * pantalla visible puede arrancar la conexión en segundo plano (por eso no es un broadcast).
     */
    @Override
    protected void onResume() {
        super.onResume();
        if (!wake) return;
        if (new Prefs(this).isPaired()) LinkService.reconnect(this);
        finish();
    }
}
