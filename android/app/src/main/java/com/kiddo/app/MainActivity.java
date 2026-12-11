package com.kiddo.app;

import android.app.Activity;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.content.res.ColorStateList;
import android.os.Build;
import android.os.Bundle;
import android.view.View;
import android.widget.Button;
import android.widget.ImageView;
import android.widget.TextView;
import android.widget.Toast;

/** Pantalla principal: estado de la conexión y botones para enviar al PC. */
public class MainActivity extends Activity {
    private static final int PICK_FILES = 1;

    private TextView pcName, status, message, tip;
    private ImageView statusIcon;
    private Button sendFile, sendClip, toggleSearch;
    private Prefs prefs;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        setContentView(R.layout.activity_main);
        prefs = new Prefs(this);

        pcName = findViewById(R.id.pcName);
        status = findViewById(R.id.status);
        message = findViewById(R.id.message);
        tip = findViewById(R.id.tip);
        statusIcon = findViewById(R.id.statusIcon);
        sendFile = findViewById(R.id.sendFile);
        sendClip = findViewById(R.id.sendClip);
        toggleSearch = findViewById(R.id.toggleSearch);
        toggleSearch.setOnClickListener(v -> {
            if (LinkService.state == LinkService.PAUSED) LinkService.resume(this);
            else LinkService.disconnectAll(this);
            render();
        });

        try {
            String v = getPackageManager().getPackageInfo(getPackageName(), 0).versionName;
            ((TextView) findViewById(R.id.version)).setText("v" + v);
        } catch (Exception ignored) {
        }

        sendFile.setOnClickListener(v -> pickFiles());
        sendClip.setOnClickListener(v -> sendClipboard());

        // Android 9: permiso para guardar en Download/kiddo lo que manda el PC.
        if (!Receiver.canSave(this)) {
            requestPermissions(new String[]{android.Manifest.permission.WRITE_EXTERNAL_STORAGE}, 3);
        }
        if (Build.VERSION.SDK_INT >= 33
                && checkSelfPermission(android.Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[]{android.Manifest.permission.POST_NOTIFICATIONS}, 2);
        }
    }

    @Override
    protected void onResume() {
        super.onResume();
        LinkService.setUiListener(this::render);
        LinkService.start(this);
        render();
    }

    @Override
    protected void onPause() {
        LinkService.setUiListener(null);
        super.onPause();
    }

    private void render() {
        boolean paired = prefs.isPaired();
        int st = paired ? LinkService.state : LinkService.UNPAIRED;
        int color;
        switch (st) {
            case LinkService.CONNECTED:
                pcName.setText(LinkService.connectedPc.isEmpty() ? prefs.pcName() : LinkService.connectedPc);
                status.setText("Conectado");
                color = getColor(R.color.accent);
                break;
            case LinkService.PAUSED:
                pcName.setText(prefs.pcName().isEmpty() ? "Tu PC" : prefs.pcName());
                status.setText("En pausa");
                color = getColor(R.color.status_off);
                break;
            case LinkService.UNPAIRED:
                pcName.setText("Sin emparejar");
                status.setText("Falta conectar con tu PC");
                color = getColor(R.color.status_off);
                break;
            default:
                pcName.setText(prefs.pcName().isEmpty() ? "Tu PC" : prefs.pcName());
                status.setText("Buscando tu PC…");
                color = getColor(R.color.status_off);
                break;
        }
        statusIcon.setImageTintList(ColorStateList.valueOf(color));

        boolean connected = st == LinkService.CONNECTED;
        sendFile.setEnabled(connected);
        sendClip.setEnabled(connected);
        sendFile.setAlpha(connected ? 1f : 0.45f);
        sendClip.setAlpha(connected ? 1f : 0.45f);

        toggleSearch.setVisibility(paired ? View.VISIBLE : View.GONE);
        toggleSearch.setText(st == LinkService.PAUSED ? "Buscar mi PC"
                : st == LinkService.CONNECTED ? "Desconectar" : "Detener búsqueda");

        if (!paired) {
            showMessage("Conecta el teléfono al PC con el cable, abre kiddo en el PC y toca " +
                    "“Instalar app kiddo en el teléfono”. Se empareja solo.");
        } else if (st == LinkService.PAUSED) {
            showMessage("Desconectado del PC (también la pantalla). Para volver, toca “Buscar mi PC”. " +
                    "También se reconecta solo cuando abres kiddo en el PC.");
        } else if (st == LinkService.SEARCHING) {
            String detail = LinkService.lastError;
            showMessage("El PC y el teléfono deben estar en el mismo Wi‑Fi, con kiddo abierto en el PC." +
                    (detail == null || detail.isEmpty() ? "" : "\n\nDetalle: " + detail));
        } else {
            showMessage(null);
        }

        String clipTip = Build.VERSION.SDK_INT < 29
                ? "• Lo que copies aquí se pega en el PC, y al revés, sin hacer nada."
                : "• Lo que copies en el PC se pega aquí solo. Para pasar algo del teléfono al PC, " +
                  "toca “Enviar portapapeles al PC” (Android no deja hacerlo automático).";
        tip.setText("Consejos\n" +
                "• Desde cualquier app: Compartir › Enviar al PC.\n" +
                clipTip + "\n" +
                "• Lo que mande el PC llega a Download/kiddo.");
    }

    private void showMessage(String text) {
        message.setVisibility(text == null ? View.GONE : View.VISIBLE);
        if (text != null) message.setText(text);
    }

    private void pickFiles() {
        Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT)
                .addCategory(Intent.CATEGORY_OPENABLE)
                .setType("*/*")
                .putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true);
        startActivityForResult(i, PICK_FILES);
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode != PICK_FILES || resultCode != RESULT_OK || data == null) return;
        Intent send = new Intent(this, LinkService.class)
                .setAction(LinkService.ACTION_SEND_FILES)
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        if (data.getClipData() != null) send.setClipData(data.getClipData());
        else if (data.getData() != null) send.setClipData(ClipData.newRawUri("archivo", data.getData()));
        startForegroundService(send);
    }

    private void sendClipboard() {
        ClipboardManager cm = (ClipboardManager) getSystemService(CLIPBOARD_SERVICE);
        ClipData clip = cm.getPrimaryClip();
        CharSequence text = clip != null && clip.getItemCount() > 0 ? clip.getItemAt(0).coerceToText(this) : null;
        if (text == null || text.length() == 0) {
            Toast.makeText(this, "El portapapeles está vacío", Toast.LENGTH_SHORT).show();
            return;
        }
        startForegroundService(new Intent(this, LinkService.class)
                .setAction(LinkService.ACTION_SEND_TEXT)
                .putExtra(LinkService.EXTRA_TEXT, text.toString()));
    }
}
