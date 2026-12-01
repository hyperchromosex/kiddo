# PhoneBridge

Conecta un teléfono Android con un PC Windows por Wi‑Fi: ver y controlar la pantalla, pasar archivos y compartir el portapapeles. Sin cables (casi), sin internet y sin servicios externos.

> Nombre provisional.

## Estado

En planeación. Primera versión en construcción: **v0.1 · Lanzador** (ver y controlar la pantalla del teléfono desde el PC).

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
phonebridge/
├── windows/    # app del PC (C# / .NET, WPF)
├── android/    # app del teléfono (Kotlin)
├── protocol/   # cómo se hablan las dos apps
└── docs/       # documentos de diseño
```

## Plan por versiones

1. **v0.1 · Lanzador** – pantalla del teléfono en el PC (solo Windows).
2. **v0.2 · Archivos** – pasar archivos en ambos sentidos.
3. **v0.3 · App Android (MVP)** – emparejar con QR, conexión automática, copiar y pegar.
4. **v0.4 · Pulido** – ventana integrada, instalador.
5. **v0.5 · Extras** – notificaciones, multimedia, fotos.
6. **v1.0 · Estable**.
