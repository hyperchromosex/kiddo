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
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        Pairing.apply(this, getIntent());
        startActivity(new Intent(this, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
        finish();
    }
}
