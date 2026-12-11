# Protocolo de kiddo (PC ↔ teléfono)

Todo pasa por la red local. No hay servidores externos ni cuentas.

## 1. Emparejar (una sola vez, por adb)

El PC ya está conectado al teléfono por adb (cable o Wi‑Fi), y adb solo funciona si tocaste
"Permitir" en el teléfono. kiddo aprovecha ese canal de confianza:

1. El PC instala la app: `adb install -r -g kiddo.apk`.
2. El PC genera un token aleatorio (32 bytes) y se lo entrega a la app abriendo una pantalla
   invisible (inmediato; los broadcasts pueden quedar minutos en cola tras instalar una app):

   ```
   am start -W -n com.kiddo.app/.PairActivity \
     --es pc '<nombre del PC>' --es hosts '<ip1>,<ip2>' --ei port 53318 \
     --ei sendPort 53317 --es fp '<sha256 del certificado del PC>' --es token '<token>'
   ```

   (Respaldo para apps viejas: `am broadcast -f 0x10000020 -a com.kiddo.app.PAIR -n com.kiddo.app/.PairReceiver ...`.)
   La pantalla y el receptor exigen el permiso `android.permission.DUMP`, que solo tiene el
   usuario `shell` (adb). Ninguna otra app del teléfono puede emparejarlo con otro PC.
3. El PC guarda solo el SHA‑256 del token. El token anterior sigue valiendo hasta que el
   teléfono se conecte con el nuevo, para que cambiar de token nunca lo deje desconectado.

## 2. Encontrarse en la red

- El teléfono intenta las IPs del PC que conoce.
- Mientras no haya teléfono conectado, el PC envía cada 5 s un faro UDP multicast a
  `224.0.0.167:53318`: `{"kiddo":1,"fp":"<sha256>","port":53318}`.
  El teléfono solo acepta faros con la huella de su PC.

## 3. Enlace (TCP 53318, TLS)

- TLS 1.2+. El teléfono **fija** el certificado del PC por su SHA‑256 (no usa autoridades).
- Mensajes: una línea JSON UTF‑8 por mensaje, terminada en `\n` (máximo 2 MB).

| Mensaje | Sentido | Campos |
|---|---|---|
| `hello` | teléfono → PC | `token`, `id`, `name`, `app`, `sdk` |
| `welcome` | PC → teléfono | `pc` |
| `denied` | PC → teléfono | (y cierra) |
| `ping` / `pong` | ambos | — |
| `clip` | ambos | `text` |
| `files` | PC → teléfono | `paths` (archivos que el PC acaba de copiar por adb; apps anteriores a la 0.5) |
| `offer` | PC → teléfono | `id`, `port`, `files`: lista de `{id, name, size, token}` para descargar (ver 4) |
| `offer-done` | teléfono → PC | `id`, `ok`, `failed`, `error` (`permission` o `space`, opcional) |
| `bye` | PC → teléfono | kiddo se cierra en el PC: la app deja de buscar (pausa) |
| `disconnect` | teléfono → PC | el usuario tocó "Desconectar": el PC cierra la pantalla y suelta adb por Wi‑Fi hasta que la app vuelva |

Al abrir kiddo, si la app no está conectada, el PC la despierta por adb (mismo permiso DUMP):
`am broadcast -a com.kiddo.app.WAKE -n com.kiddo.app/.PairReceiver` hasta Android 11, y
`am start -n com.kiddo.app/.PairActivity --ez wake true` desde Android 12 (que no deja a un
broadcast en segundo plano arrancar el servicio).

El PC acepta como máximo 8 conexiones sin saludar a la vez, y cada una tiene 10 s para saludar.
En el teléfono también se puede pausar o reanudar a mano (botón o notificación "Detener").

El teléfono envía `ping` cada 25 s; el PC cierra si no recibe nada en 75 s.

## 4. Archivos

- **PC → teléfono (app 0.5+, sin modo de depuración):** el PC manda `offer` por el enlace. La app
  descarga cada archivo con `GET https://<pc>:53317/kiddo/v1/download?offer=<id>&file=<id>&token=<clave>`
  (certificado fijado por huella; la clave es aleatoria, distinta por archivo y vence cuando
  termina el envío o a las 3 horas). Lo guarda en `Download/kiddo` (las carpetas conservan sus
  subcarpetas; nombres repetidos quedan como "nombre (1)") y responde `offer-done`.
- **PC → teléfono (apps anteriores, o si el enlace no está):** `adb push` a `/sdcard/Download/kiddo`
  (sin pisar archivos con el mismo nombre), luego mensaje `files`
  para que el teléfono los registre en la galería y muestre una notificación.
- **Teléfono → PC:** API de [LocalSend v2.1](https://github.com/localsend/protocol) en el puerto 53317
  (HTTPS). La app kiddo manda el token como `?pin=`, así el PC la acepta sin preguntar.
  Otras apps LocalSend se aprueban **cada vez** desde el panel del PC: su huella la declara el
  propio teléfono (no se verifica), así que no sirve para recordar quién es de confianza.
  Un archivo más grande de lo anunciado se rechaza (422) y los envíos cortados no dejan restos.
