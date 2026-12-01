package com.kiddo.app;

import android.app.Activity;
import android.content.ClipData;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.widget.Toast;

import java.util.ArrayList;

/** "Compartir › Enviar al PC": no muestra pantalla, le pasa todo al servicio y se cierra. */
public class ShareActivity extends Activity {

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        Intent in = getIntent();
        try {
            if (!new Prefs(this).isPaired()) {
                Toast.makeText(this, "kiddo aún no está emparejado con tu PC", Toast.LENGTH_LONG).show();
                return;
            }

            // Si estaba en pausa, compartir algo al PC vuelve a activar la conexión.
            if (new Prefs(this).paused()) LinkService.resume(this);

            ArrayList<Uri> uris = new ArrayList<>();
            if (Intent.ACTION_SEND_MULTIPLE.equals(in.getAction())) {
                ArrayList<Uri> list = in.getParcelableArrayListExtra(Intent.EXTRA_STREAM);
                if (list != null) uris.addAll(list);
            } else {
                Uri u = in.getParcelableExtra(Intent.EXTRA_STREAM);
                if (u != null) uris.add(u);
            }

            if (!uris.isEmpty()) {
                ClipData clip = ClipData.newRawUri("archivo", uris.get(0));
                for (int i = 1; i < uris.size(); i++) clip.addItem(new ClipData.Item(uris.get(i)));
                Intent send = new Intent(this, LinkService.class)
                        .setAction(LinkService.ACTION_SEND_FILES)
                        .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
                send.setClipData(clip);
                startForegroundService(send);
                Toast.makeText(this, "Enviando al PC…", Toast.LENGTH_SHORT).show();
                return;
            }

            CharSequence text = in.getCharSequenceExtra(Intent.EXTRA_TEXT);
            if (text != null && text.length() > 0) {
                startForegroundService(new Intent(this, LinkService.class)
                        .setAction(LinkService.ACTION_SEND_TEXT)
                        .putExtra(LinkService.EXTRA_TEXT, text.toString()));
            }
        } finally {
            finish();
        }
    }
}
