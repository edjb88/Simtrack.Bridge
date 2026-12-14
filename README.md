# Simtrack Bridge (Windows)

> Estado frente a la lista de mejoras y pendientes conocidos:
> [CAMBIOS.md](CAMBIOS.md). Mediciones, tablas de pruebas y método de medida:
> [PRUEBAS.md](PRUEBAS.md).

## Estado actual (1.3.1)

- **Captura por libfreenect** (driver libusbK en la cámara): RGB e infrarrojos
  conmutables + profundidad en mm, todo a la vez por el mismo USB.
- **Detección**: YuNet (red neuronal) + LBF (68 puntos) en RGB, a los ~30 fps
  reales del sensor; Haar + LBF en IR (luz baja), con ROI de profundidad. El
  host procesa solo frames nuevos.
- **Rotación**: yaw por geometría 2D de la malla (centros de ojos, boca y nariz
  promediados); pitch y roll por `solvePnP` (ZYX). Focal configurable
  (`FocalPx`, `--focal=`); compensación del ángulo del motor (`Rx(t)`).
- **Traslación**: X/Y desde el centro de la malla; Z por profundidad con caída a
  tamaño de cara.
- **Guardas**: rangos de pose, sincronía vídeo/profundidad (≤80 ms), rechazo de
  picos, *reacquisition gate* y validación de malla.
- **Suavizado**: One Euro en el host; en la app suavizado, curvas, zona muerta,
  predicción, perfiles y hotkey F12. Cada pose lleva calidad y confianza por eje
  (paquete de 96 B).
- **Instalador 1.3.1** (la versión sale del `.csproj` de la app) con
  `freenect.dll`, `libusb-1.0.dll`, YuNet, OpenCV, modelos Haar/LBF y el runtime
  de Kinect opcional.

## Capturas

| Vista de cámara con malla facial (PROBAR → VER CÁMARA) | Diagnóstico con semáforos |
| --- | --- |
| ![Vista de cámara con malla facial](docs/preview-malla.jpg) | ![Ventana de diagnóstico](docs/diagnostico.png) |

### Requisito de driver (importante)

El modo libfreenect necesita el driver **libusbK** en `Xbox NUI Camera` (y
opcionalmente `Xbox NUI Motor`), instalado con **Zadig**:

1. Zadig como administrador → Options → *List All Devices*.
2. Elegir **Xbox NUI Camera** → driver **libusbK** → *Replace Driver*.
3. Repetir con **Xbox NUI Motor** si se quiere el motor.

Con eso el SDK de Microsoft deja de ver el sensor. Para volver: Administrador
de dispositivos → desinstalar el dispositivo marcando *Eliminar software del
controlador* → *Acción → Buscar cambios de hardware*.

Puente de tracking 6DOF para simracing. Recibe la pose de la cabeza del Kinect
v1 (o de un tracker externo) y la publica a la vez en la memoria compartida de
**FreeTrack 2.0** y en la interfaz **NPClient / TrackIR**, que es lo que leen
Assetto Corsa EVO, Assetto Corsa, iRacing y otros juegos con soporte TrackIR.

```
Kinect v1 (RGB/IR + profundidad)  --UDP 4246 (cm + grados)-->  Simtrack.App
Tracker externo (OpenTrack)       --UDP 4247 (6 double)----->  Simtrack.App
Simtrack.App  --~220 Hz-->  FT_SharedMem (108 bytes)  -->  juegos FreeTrack
Simtrack.App  --NPClient64.dll/NPClient.dll-->  juegos TrackIR
```

## Instalador (lo mas comodo)

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\Build-Installer.ps1
```

Genera `dist\SimtrackBridge-1.3.1-Setup.exe`, un unico ejecutable que
incluye **todo**:

- la app self-contained (no hace falta instalar .NET),
- el puente del Kinect con **OpenCvSharp** y sus DLLs nativas,
- los modelos **Haar** y **LBF** de la cara,
- el puente **NPClient / TrackIR** (`TrackIR\NPClient64.dll` para 64 bits y
  `NPClient.dll` para 32 bits),
- el **Kinect Runtime v1.8 oficial** (drivers + runtime) como componente
  opcional, para no tener que instalar el SDK a parte.

El instalador copia a `Program Files`, crea accesos directos, registra el
desinstalador y ofrece lanzar la app. No crea reglas de firewall: los receptores
internos escuchan en loopback.

## Modos del Kinect

`simtrack.settings.json` (en `%LocalAppData%\Simtrack\`) admite:

```json
{
  "KinectMode": "freenect"
}
```

| Modo | Que hace |
| --- | --- |
| `"freenect"` (por defecto) | Captura con **libfreenect**: color o infrarrojos (conmuta solo por luz) y **profundidad en mm** a la vez. Detecta con **YuNet** en color y Haar+LBF en IR. |
| `"ir"` | Modo antiguo: flujo **infrarrojo** por la API nativa de `Kinect10.dll` (requiere el driver de Microsoft, incompatible con libusbK). Haar + 68 puntos LBF y `solvePnP`. |
| `"sdk"` | SDK gestionado (esqueleto + color). Solo tiene sentido si el sensor engancha el esqueleto, cosa que en el Kinect de Xbox con vista de pecho hacia arriba no ocurre. |

Detalles del modo IR:

- Ventana de seguimiento **320x240** que persigue la cabeza (4x menos pixeles);
  si se pierde 12 fotogramas, hace una pasada a cuadro completo para
  reengancharla.
- Contraste local con **CLAHE**.
- La posicion sale de la profundidad del Kinect en modo SDK y, en modo IR, del
  tamano de la cara (ancho ~14 cm) mas el centro de la cara; la rotacion sale
  de `solvePnP`.
- Rendimiento medido en este PC: **~9-10 Hz** con la ventana de 320x240.

### Como se accede al IR sin el SDK

`Microsoft.Kinect.dll` 1.8.0.0 instalada en este equipo **no expone
`InfraredFrame`**, asi que el puente habla directamente con `Kinect10.dll`
(`INuiSensor`):

1. `NuiCreateSensorByIndex` + vtable de `INuiSensor` (ver `NativeIr.cs`).
2. `NuiInitialize(0x2)` y `NuiImageStreamOpen(5 /*COLOR_INFRARED*/, 2 /*640x480*/)`.
3. `NuiImageStreamGetNextFrame` y `INuiFrameTexture::LockRect` (slot **5** de la
   vtable, comprobado en el desarrollo) para leer los 640x480 a 16 bits.

Diagnóstico para el usuario: botón **DIAGNÓSTICO** de la app (semáforos de
sensor, driver, detección, profundidad, salida y registro TrackIR).

## Modo libfreenect (RGB + profundidad simultáneos)

Con el driver **libusbK** instalado en la cámara (Zadig), el puente puede usar
`libfreenect` en lugar del SDK de Microsoft:

- **RGB 640x480 a ~30 fps + mapa de profundidad en mm a la vez** (el SDK no
  permite IR y color juntos; libfreenect sí permite color y profundidad).
- Detección con **YuNet** (red neuronal) sobre la imagen de color: detecta en
  todas las pruebas ~30 poses/s reales (Kinect v1 RGB a 30 fps; la salida a ~220 Hz repite/predice), con la malla de 68 puntos
  de LBF encima.
- La Z sale del mapa de profundidad (mm reales).
- Ajuste: `"KinectMode": "freenect"` (modo por defecto desde 1.1.0). Valores antiguos
  `"ir"` se migran solos si `freenect.dll` está junto al ejecutable.
- Motor: `freenect_set_tilt_degs` desde AJUSTES → CÁMARA.

Requisitos: driver **libusbK** en "Xbox NUI Camera" (y opcionalmente "Xbox NUI
Motor") mediante Zadig. Eso **desactiva el SDK de Microsoft**; para volver:
Administrador de dispositivos → desinstalar el dispositivo marcando "Eliminar
software del controlador" → Acción → Buscar cambios de hardware.

## Cámara de color (RGB) y near mode

- La API nativa devuelve **el mismo handle** para color e IR: sólo uno puede
  estar abierto a la vez. Ajuste `"KinectCamera": "rgb"` en
  `simtrack.settings.json` para usar la cámara RGB (~24-29 fps medidos, detección
  sin el preprocesado de IR); por defecto `"ir"`.
- **Near mode**: `NuiImageStreamSetImageFrameFlags(stream, ...)` acepta la
  bandera (S_OK) incluso en el sensor de Xbox, pero **el flujo de profundidad
  deja de entregar fotogramas**. Es decir, el sensor no soporta near mode y
  el FaceTracker en rango cercano no es posible con este hardware.

## Calibración

- **AJUSTES → INICIAR CALIBRACIÓN**: sigue los movimientos guiados (yaw, pitch y
  roll); la app ajusta ganancias e inversiones y guarda los ajustes al terminar.
  Con libfreenect se salta la fase de motor del SDK.
- **Recentrar**: botón RECENTRAR o **F12** desde cualquier ventana. El offset se
  promedia ~0,5 s y se aplica con un fundido de 250 ms.
- **Ajuste fino** (abajo, en PROBAR): ganancias, curvas, zona muerta, predicción,
  inversiones, focal y unidades del tracker externo.
- **Motor**: AJUSTES → CÁMARA (KINECT) SUBIR/BAJAR; el ángulo se lee del sensor
  y su inclinación se compensa en la pose.

## Ajuste fino sin juego (ventana PROBAR)

- Ganancias por eje (yaw/pitch/roll), **curvas de respuesta** (exponente 0,3-3;
  >1 = más fino en movimientos pequeños) y **zona muerta** de giro por eje en
  grados.
- Suavizado de rotación y posición, **predicción de salida** (0-120 ms, acotada
  por velocidad) e inversión de los 6 ejes.
- Unidades del tracker externo (UDP 4247): metros/cm y radianes/grados.
- **Perfiles por juego**: se guardan como JSON en `%LocalAppData%\Simtrack\profiles`
  y se cargan con un clic.
- **F12** recentra desde cualquier ventana. El registro de TrackIR se puede
  restaurar desde AJUSTES.

## Registro CSV para comparar fuentes

Con `"LogCsv": true` en `simtrack.settings.json`, el puente escribe
`%LocalAppData%\\Simtrack\\poses.csv` con una línea por pose recibida:

```
utc;ms;source;x_cm;y_cm;z_cm;yaw_deg;pitch_deg;roll_deg
```

`source` es `kinect` o `external`.

## Motor de la cámara

En **AJUSTES → CÁMARA (KINECT)** hay botones SUBIR / BAJAR que mueven el motor
del sensor en pasos de 5°. La app manda la orden por UDP local 4248 al puente,
que aplica el ángulo en el propio sensor (por eso no hay que abrir el Kinect dos
veces ni cerrar la app).

## Robustez

- Paquete Kinect de 72 bytes (pose + timestamp + número de secuencia +
  calidad 0..1); el receptor descarta duplicados y paquetes fuera de orden
  (también acepta los formatos antiguos de 48, 56 y 64 bytes).
- *Reacquisition gate*: tras perder la cara (>300 ms) se exigen 3 detecciones
  consecutivas antes de publicar.
- Recentrado gradual (~250 ms) y recentrado automático si el host del Kinect se
  reinicia por el watchdog.
- El ángulo del motor del Kinect se guarda entre sesiones
  (`kinect_angle.txt` junto al log).
- El log del host indica `prof=ok|inestable` según la profundidad; sirve para
  detectar el USB 3.0.
- **Sincronía vídeo/profundidad**: si los frames de color y profundidad tienen
  más de 80 ms de diferencia de antigüedad, no se mezclan (la Z cae al tamaño
  de cara).
- **Conflicto de salida**: si `FT_SharedMem` ya existía al abrirla se avisa en
  el registro (puede haber OpenTrack u otra app escribiendo la misma salida).


- Cierre limpio del sensor al salir o al caer el proceso (evita el estado zombi
  que obliga a desenchufar el Kinect).
- Reconexión automática si el sensor se desconecta (cable/USB).
- Si el puente muere, la app lo relanza sola (vigilancia cada 5 s).
- La última orientación válida se mantiene 800 ms si un fotograma no detecta la cara.

## Fuentes de pose y prioridad

1. **Tracker externo** (UDP 4247, formato OpenTrack) cuando hay datos frescos.
2. **Kinect** (UDP 4246) si esta conectado.

## Probar sin simulador

1. Arrancar la app.
2. Pulsar **PROBAR**: se abre la ventana de prueba en vivo, con el punto que
   sigue la cabeza, los valores de los 6 ejes, ganancias por eje (yaw/pitch/roll),
   suavizado, las casillas de invertir y el boton RECENTRAR. No hace falta
   abrir ningun juego.
3. La ventana principal debe pasar a `KINECT CONECTADO`, subir el contador de
   paquetes y moverse las cifras al mover la cabeza.
4. `SALIDA FREETRACK 2.0` muestra `Escribiendo en FT_SharedMem` (~220 Hz).

## Compatibilidad con juegos (TrackIR / NPClient)

Todos los juegos que usen el SDK de NaturalPoint (TrackIR) buscan la DLL en el
registro:

```
HKCU\Software\NaturalPoint\NATURALPOINT\NPClient Location\Path
HKLM\Software\NaturalPoint\NATURALPOINT\NPClient Location\Path
```

`Path` es una **carpeta** que contiene `NPClient64.dll` (juegos de 64 bits) y
`NPClient.dll` (juegos de 32 bits). La app registra automaticamente la carpeta
`TrackIR` que va junto a ella (y el instalador escribe ademas las claves HKLM
de las dos vistas, 64 y WOW6432Node). El boton **INSTALAR TRACKIR** vuelve a
registrar y pide permisos si hace falta.

No hay que tocar ningun juego ni configurar nada por juego. Los juegos que leen
`FT_SharedMem` directamente (protocolo FreeTrack 2.0) funcionan a la vez porque
la app escribe tambien esa memoria a ~220 Hz.

## Ajustes y logs

- Ajustes: `%LocalAppData%\Simtrack\simtrack.settings.json`
  (si existe uno junto al `.exe`, se usa ese: modo portable).
- Log del Kinect: `%LocalAppData%\Simtrack\kinect.log`.

```json
{
  "InvertX": true, "InvertY": false, "InvertZ": false,
  "InvertYaw": false, "InvertPitch": false, "InvertRoll": false,
  "GainX": 1.0, "GainY": 1.0, "GainZ": 1.0,
  "GainYaw": 1.0, "GainPitch": 1.0, "GainRoll": 1.0,
  "CurveYaw": 1.0, "CurvePitch": 1.0, "CurveRoll": 1.0,
  "DeadzoneYawDeg": 0.0, "DeadzonePitchDeg": 0.0, "DeadzoneRollDeg": 0.0,
  "PredictionMs": 0.0, "FocalPx": 533.0,
  "RotationSmoothing": 0.15, "PositionSmoothing": 0.25,
  "ExternalPositionUnit": "m", "ExternalAngleUnit": "rad",
  "KinectMode": "freenect", "KinectCamera": "ir", "LogCsv": true
}
```

## Compilar

Requisitos:
- .NET SDK 10 para la app.
- Kinect SDK v1.8 + Developer Toolkit solo para compilar el puente (los ensamblados
  `Microsoft.Kinect*.dll` y `FaceTrack*.dll` son de Microsoft y no se redistribuyen).
- `freenect.dll` y `libusb-1.0.dll` en `Simtrack.Kinect\deps\lib` (compiladas desde
  OpenKinect/libfreenect; se pueden copiar de una instalacion que ya funcione).

```powershell
# 1. dependencias del puente (OpenCV, modelos, System.*, y copia del SDK si existe)
powershell -ExecutionPolicy Bypass -File .\tools\Get-Deps.ps1
# 2. app
dotnet build .\Simtrack.Bridge.slnx
# 3. puente del Kinect (csc de .NET Framework 4.8, sin Visual Studio)
powershell -ExecutionPolicy Bypass -File .\tools\Build-Kinect.ps1
```

El puente NPClient (DLL de 64 y 32 bits) se compila con MSYS2: ver
`tools\NPClientShim\build.sh`; las DLL ya compiladas van en `Simtrack.App\TrackIR`.

`Simtrack.Kinect\Simtrack.Kinect.csproj` permite abrir/compilar el host desde
Visual Studio con `deps\lib` poblado; no entra en la solución ni en la CI
porque necesita los ensamblados propietarios del SDK de Kinect, que no se
redistribuyen. Tests: `dotnet run --project Simtrack.Tests`.


## Calidad y frecuencia real

- El host **no reprocesa el mismo frame** de vídeo: analiza solo cuando llega
  uno nuevo. La frecuencia real del Kinect v1 es ~30 Hz (RGB) y el log del
  host la muestra tal cual; la app escribe a ~220-250 Hz repitiendo/prediciendo
  con la última pose.
- La traslación X/Y se toma del **centro de la malla** (ojos + boca), no del
  centro de la caja de detección, que se desplaza al girar la cara.
- Cada paquete lleva una **calidad 0..1** (error de reproyección + tamaño de
  cara) y **confianza por eje** de rotación (paquete de 96 B). En PROBAR se ve
  como `calidad NN% (y xx p xx r xx)`. Con confianza baja por eje, `PoseFusion`
  aumenta el suavizado solo de ese eje (el yaw aguanta mejor los giros que el
  roll).
- El yaw 2D promedia los **centros de ojos, boca y nariz** sobre la malla: el
  ruido crudo baja de ~5,0° a ~3,2° (sin latencia añadida). Medición y tabla de
  pruebas en [PRUEBAS.md](PRUEBAS.md); ruido crudo con
  `--rawlog=crudo.csv` + `tools/RawNoise.ps1`.

## Bandeja, inicio con Windows y privacidad

- Minimizar la ventana la manda a la **bandeja** (icono con Abrir / Recentrar /
  Salir); doble clic la restaura.
- En AJUSTES se puede marcar **Iniciar con Windows** (clave `Run` del usuario).
- La salida FreeTrack incluye ahora la pose cruda en su sección "raw" (los
  juegos que la ignoran no cambian nada).
- **Privacidad:** todo es local. No se envía nada por red salvo la pose interna
  del host a 127.0.0.1 y el tracker externo opcional. Los únicos datos en disco
  son `simtrack.settings.json`, `poses.csv` (si LogCsv), `kinect.log`,
  `latency.log`, `kinect_angle.txt` y los perfiles en `%LocalAppData%\Simtrack`.
  La vista de cámara solo se muestra si pulsas VER CÁMARA.


## Diagnóstico con semáforos (y primer arranque)

El botón **DIAGNÓSTICO** abre una ventana con semáforos para puente/sensor,
driver libusbK (leído del log del host), detección de cara, profundidad/USB,
salida FreeTrack y registro TrackIR/NPClient, con botones para abrir el
Administrador de dispositivos, la carpeta de datos, copiar el resumen y
recomprobar. En el primer arranque (sin ajustes) se abre sola para guiar la
puesta en marcha. El log del host se escribe compartido para poder leerlo
mientras el puente está en marcha.


## Herramientas

| Script | Uso |
| --- | --- |
| `tools/Get-Deps.ps1` | Descarga OpenCV, modelos y System.* para compilar el puente |
| `tools/Build-Kinect.ps1` | Compila el host del Kinect (csc 4.0) |
| `tools/Build-Installer.ps1` | Genera el instalador Inno Setup |
| `tools/RawNoise.ps1` | Ruido de alta frecuencia de la pose cruda (`--rawlog`) |
| `tools/Analyze-Poses.ps1` | Métricas offline de `poses.csv` (tasa, temblor, intervalos entre poses) |
| `tools/NPClientShim/` | Fuente y notas de compilación de las DLL NPClient |

## Referencias

- **opentrack** — filtros (One Euro, curvas, deadzone), cliente TrackIR y
  formato UDP: <https://github.com/opentrack/opentrack>
- **KINECT2TIR** — Kinect v1 → TrackIR/NPClient y perfiles:
  <https://github.com/Joseris/KINECT2TIR>
- **FaceTrackNoIR** (fork de kineticgar):
  <https://github.com/kineticgar/facetracknoir>
- **KerbTrack** — lector de FreeTrack/TrackIR como referencia del lado del
  juego: <https://github.com/pizzaoverhead/KerbTrack>
- **head-tracking-rs** — cliente NPClient/UDP de referencia:
  <https://docs.rs/head-tracking-rs>
- **Linuxtrack** — implementa el mismo puente NPClient en Wine.
- OpenCV `solvePnP` (IPPE, SQPnP) — sobre el problema de PnP con pocos puntos.

## Licencia

MIT; ver `LICENSE` (incluye la lista de terceros: OpenCvSharp/OpenCV, YuNet, LBF,
libfreenect/libusb y el SDK de Kinect).

## Estructura

| Proyecto | Contenido |
| --- | --- |
| `Simtrack.App` | `BridgeService`, `MainWindow` (bandeja, F12), `TestWindow` (ganancias, curvas, zona muerta, predicción, perfiles, focal, unidades externas), `DiagnosticsWindow` (semáforos), `CalibrationWindow`, `PreviewWindow`, `SettingsWindow` (motor, TrackIR, autostart), `TrackIRInstaller`, `TrackIR\` (DLL NPClient 64/32) |
| `Simtrack.Communication` | `KinectReceiver` (4246), `ExternalPoseReceiver` (4247) |
| `Simtrack.Core` | Modelos y `PoseFusion` (recentrado, suavizado, grados→radianes) |
| `Simtrack.Output` | `FTTypes` y `FreeTrackWriter` (memoria compartida 108 B) |
| `Simtrack.Tests` | Tests mínimos sin framework (`dotnet run --project Simtrack.Tests`); corren en la CI |
| `Simtrack.Kinect` | `KinectHost` (bucle freenect, motor, One Euro, gate, calidad, tilt, secuencia), `FreenectHost` (libfreenect + frames/edad), `RgbHeadPose` (YuNet + LBF + CLAHE + yaw 2D + PnP), `NativeIr` (legacy) |

## Formato del tracker externo (4247)

48 bytes = 6 `double` little-endian, el paquete de OpenTrack: X, Y, Z y
Yaw/Pitch/Roll. Las unidades son ajustes explícitos (`ExternalPositionUnit`
`m`/`cm`, `ExternalAngleUnit` `rad`/`deg`; por defecto metros y radianes) y el
receptor escucha solo en 127.0.0.1.
