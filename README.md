# kiddo

Conecta un teléfono Android con un PC Windows por Wi‑Fi: ver y controlar la pantalla, pasar archivos y compartir el portapapeles. Sin cables (casi), sin internet y sin servicios externos.

## Estado

**v0.3 · App del teléfono**: pantalla, archivos en ambos sentidos y copiar‑pegar automático entre el teléfono y el PC.

## Cómo usar kiddo

1. Descarga el `.zip` más reciente desde **Releases** (`kiddo-vX.Y.Z-windows.zip`), descomprímelo y abre `kiddo.exe`.
   Windows puede mostrar "Windows protegió tu PC": toca **Más información → Ejecutar de todas formas** (pasa porque la app aún no está firmada).
2. Aparece un celular junto al reloj: ese es kiddo. Gris = desconectado, azul = conectado, amarillo = falta tocar "Permitir" en el teléfono. Haz clic en él para abrir el panel.
   Guarda la carpeta de kiddo en un lugar fijo (por ejemplo `C:\kiddo`): Windows recuerda el ícono por la ubicación del programa.
3. **Solo la primera vez**, prepara el teléfono:
   - Ajustes › Acerca del teléfono: toca 7 veces "Número de compilación".
   - Ajustes › Sistema › Opciones de desarrollador: activa "Depuración USB".
   - Conecta el cable y toca "Permitir" en el teléfono.
4. En el panel toca **Activar Wi‑Fi** y desconecta el cable.
5. Toca **Ver pantalla**. Puedes usar el mouse y el teclado sobre la ventana del teléfono.

### App kiddo en el teléfono

Con el teléfono conectado (cable o Wi‑Fi), el panel muestra **Instalar app kiddo en el teléfono**. Un clic la instala y la empareja con este PC; no hay que tocar nada en el teléfono.

- **Copiar y pegar:** lo que copias en el PC se pega en el teléfono, y al revés (en Android 9 es automático; desde Android 10 el teléfono pide tocar "Enviar portapapeles al PC").
- **Compartir › Enviar al PC** desde cualquier app del teléfono.
- **Notificación** en el teléfono cuando le llega un archivo del PC.
- La app se reconecta sola cuando el teléfono y el PC están en el mismo Wi‑Fi, aunque se haya reiniciado el teléfono.

### Pasar archivos

- **Del PC al teléfono:** clic derecho sobre uno o varios archivos (o una carpeta) › **Enviar a mi teléfono**.
  En Windows 11 está dentro de **Mostrar más opciones** (o Shift + clic derecho). Llegan a la carpeta `Download/kiddo` del teléfono y las fotos y videos aparecen en la galería.
- **Del teléfono al PC:** con la app kiddo, **Compartir › Enviar al PC**. También sirve la app gratuita **LocalSend** (Play Store o F‑Droid). Desde cualquier app toca **Compartir › LocalSend** y elige **kiddo · (nombre de tu PC)**.
  La primera vez kiddo te pregunta si aceptas ese teléfono; después los archivos llegan solos a la carpeta que elijas en el panel (por defecto `Descargas\kiddo`). Si mandas un texto, queda copiado en el portapapeles.
- La primera vez Windows puede preguntar si kiddo puede usar la red: marca **Redes privadas** y toca **Permitir**.

### Actualizar

Desde la v0.4, kiddo revisa solo si hay una versión nueva (al abrir y cada 6 horas). Si la hay, el panel muestra **Actualizar kiddo a vX.Y.Z**: un clic la descarga (verificando su huella SHA‑256), la instala, se reinicia y actualiza también la app del teléfono.

Si reinicias el teléfono, conecta el cable una vez y toca **Activar Wi‑Fi** otra vez (con Android 11 o superior esto dejará de ser necesario en una versión futura).

## Para desarrollar

- Abrir la carpeta en VS Code. Tareas listas en **Terminal → Run Task…**: "kiddo: compilar", "kiddo: abrir", "kiddo: armar .zip".
- Requisito para compilar: [.NET SDK 8](https://dotnet.microsoft.com/download). La app usa .NET Framework 4.8, que ya viene en Windows 10 y 11.
- `windows/get-tools.ps1` descarga scrcpy (con adb) en `windows/tools` y verifica su huella SHA‑256.
- GitHub compila solo en cada cambio a `main` (pestaña **Actions**).
- **Publicar una versión:** subir el número `<Version>` en `windows/Kiddo/Kiddo.csproj`. Al llegar a `main`, GitHub publica el .zip en **Releases** como `vX.Y.Z`.
- Registro de errores: `%APPDATA%\kiddo\kiddo.log`. Configuración: `%APPDATA%\kiddo\settings.ini`.

## Cómo funciona (versión corta)

- **Pantalla y control:** usa [scrcpy](https://github.com/Genymobile/scrcpy) por dentro.
- **Archivos:** directo por la red local, con el protocolo de [LocalSend](https://github.com/localsend/protocol).
- **Copiar y pegar:** automático en ambos sentidos.
- **Conexión:** se emparejan una vez con un código QR y luego se reconectan solos en la misma Wi‑Fi.

## Diseño elegido

- Estilo Windows 11, siempre oscuro, azul sobre gris oscuro.
- En el PC vive como un ícono junto al reloj que abre un panel pequeño.
- Al conectarse no muestra avisos; solo cambia el color del ícono.
- Archivos recibidos se guardan solos en la carpeta que el usuario elija.
- Enviar del PC al teléfono: clic derecho → "Enviar a mi teléfono".
- La app no arranca con Windows; se abre cuando se necesita.

## Estructura

```
kiddo/
├── windows/    # app del PC (C# / .NET, WPF)
├── android/    # app del teléfono (Java, sin librerías externas)
├── protocol/   # cómo se hablan las dos apps
└── docs/       # documentos de diseño
```

## Plan por versiones

1. **v0.1 · Lanzador** – pantalla del teléfono en el PC (solo Windows). ✅
2. **v0.2 · Archivos** – pasar archivos en ambos sentidos. ✅
3. **v0.3 · App Android (MVP)** – emparejar por adb, conexión automática, copiar y pegar. ✅
4. **v0.4 · Pulido** – ventana integrada, instalador.
5. **v0.4 · Actualizar con un clic** ✅
6. **v0.5 · Más robusto** – enviar al teléfono sin modo de depuración, arreglos de seguridad y batería. ✅
7. **v0.6 · Extras** – notificaciones, multimedia, fotos.
8. **v1.0 · Estable**.
