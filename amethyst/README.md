# Plugin de Amethyst (K2VR) para Simtrack.Bridge

`plugin_SimtrackBridge` es un **servicio** (`IServiceEndpoint`) para
[Amethyst](https://docs.k2vr.tech) (K2VR): recibe la pose de la cabeza que
Amethyst calcula con el dispositivo que esté usando (Kinect v2/360, owoTrack,
PSMoveService…) y la reenvía por UDP al **tracker externo** de
Simtrack.Bridge, en el mismo formato que OpenTrack.

Con esto, cualquier sensor compatible con Amethyst puede alimentar el
emulador TrackIR de Simtrack.Bridge **sin tocar el código de Simtrack**:
la app solo necesita el "tracker externo" activado (UDP 4247).

```
Amethyst (Kinect v2/360, owoTrack, PSMove...)
        |  plugin_SimtrackBridge (este directorio)
        v
UDP 127.0.0.1:4247  (6 doubles LE: x, y, z en m; yaw, pitch, roll en rad)
        v
Simtrack.Bridge -> ExternalPoseReceiver -> emulador TrackIR (NPClient) -> juegos
```

## Instalación

1. Instala [Amethyst](https://docs.k2vr.tech/en/app/installation) con el
   dispositivo que vayas a usar (Kinect v2 o 360 con adaptador, owoTrack,
   PSMoveService…) y calíbralo.
2. Copia `plugin_SimtrackBridge.dll` a la carpeta de plugins de Amethyst
   (cualquier subcarpeta; el nombre del ensamblado debe empezar por `plugin`,
   como exige Amethyst). El DLL se obtiene:
   - compilándolo desde este directorio (`dotnet build -c Release`), o
   - del artefacto `plugin-simtrack-bridge` del workflow de CI.
3. Abre Amethyst y activa el servicio **Simtrack Bridge** (Ajustes →
   endpoints/servicios). En el registro de Amethyst debe aparecer
   «Simtrack Bridge: enviando a 127.0.0.1:4247».
4. Abre Simtrack.Bridge con el **tracker externo** activado (ajustes →
   tracker externo, UDP 4247, unidades metros/radianes). Los datos de Amethyst
   se muestran como origen «OpenTrack».

## Formato y convenciones

- Paquete de 48 bytes: 6 doubles little-endian — `x, y, z` (metros) y
  `yaw, pitch, roll` (radianes), el mismo formato que usa OpenTrack y el
  `ExternalPoseReceiver` de Simtrack.Bridge.
- Amethyst/OpenVR trabaja con +X derecha, +Y arriba y **-Z adelantado**;
  Simtrack espera +Z adelantado, así que el plugin envía la **Z negada**.
- El cuaternión de la cabeza se convierte a Euler con la misma
  descomposición que el plugin OSC oficial de Amethyst (X=roll, Y=pitch,
  Z=yaw).
- Si algún eje sale invertido en el juego, usa los ajustes de **inversión de
  ejes** de Simtrack.Bridge (no hace falta recompilar).
- Destino y puerto: `127.0.0.1:4247` por defecto; se pueden cambiar con las
  claves de configuración del plugin `host` y `port` (AJUSTES → plugins de
  Amethyst), siempre que Simtrack.Bridge esté en el mismo PC (el receptor
  solo escucha en loopback).

## Estado

- Compila en CI (job `amethyst-plugin` de `build.yml`) contra
  `Amethyst.Plugins.Contract` 1.3.0 (net8.0, x64).
- **Pendiente de prueba en hardware**: la validación en vivo (Amethyst +
  Kinect v2/360 u owoTrack → Simtrack.Bridge → juego) requiere un PC con ese
  sensor; en el entorno de desarrollo solo hay Kinect v1, que Amethyst no
  usa directamente. Ver PRUEBAS.md §18.

## Compilar

```powershell
dotnet build amethyst/plugin_SimtrackBridge/plugin_SimtrackBridge.csproj -c Release
# salida: amethyst/plugin_SimtrackBridge/bin/Release/net8.0/plugin_SimtrackBridge.dll
```
