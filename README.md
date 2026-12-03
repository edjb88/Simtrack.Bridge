# Simtrack Bridge (Windows)

> Problemas abiertos, limitaciones del hardware y cosas que ya se intentaron y
> no funcionaron: [PROBLEMAS.md](PROBLEMAS.md). Si quieres ayudar, ahí están
> las tareas concretas.

## Estado actual (1.2.3)

- **Captura por libfreenect** (driver libusbK en la cámara): RGB e infrarrojos
  conmutables + profundidad en mm, todo a la vez por el mismo USB.
- **Detección híbrida**: YuNet sobre RGB (medido 24-29 fps) e IR con Haar+LBF cuando
  el brillo cae (medido 6-8 fps), con ROI de profundidad y filtro de ruido temporal.
- **Calibración guiada** sin fase de motor del SDK.
- **Z por tamaño de cara** (pinhole `533·13 / ancho_malla`), validada con la
  profundidad solo si coincide a ±40 cm: ~125 cm estables en las pruebas.
- **Pitch geométrico** por proporciones ojos-mentón/nariz, independiente de
  `solvePnP` (con 6 puntos y focal fija confundía cabeceo con traslación:
  13° medidos frente a 90° reales).
- **Guardas de pose**: profundidad solo 400-2000 mm, rechazo de yaw > 85°,
  pitch > 60° y roll > 60°, Z acotada 30-250 cm y suavizado α = 0,35.
- **Instalador 1.2.2** con `freenect.dll`, `libusb-1.0.dll`, YuNet, OpenCV,
  modelos Haar/LBF y el runtime de Kinect opcional.

### Requisito de driver (importante)

El modo libfreenect necesita el driver **libusbK** en `Xbox NUI Camera` (y
opcionalmente `Xbox NUI Motor`), instalado con **Zadig**:

1. Zadig como administrador → Options → *List All Devices*.
2. Elegir **Xbox NUI Camera** → driver **libusbK** → *Replace Driver*.
3. Repetir con **Xbox NUI Motor** si se quiere el motor.

Con eso el SDK de Microsoft deja de ver el sensor. Para volver: Administrador
de dispositivos → desinstalar el dispositivo marcando *Eliminar software del
controlador* → *Acción → Buscar cambios de hardware*.

Puente de tracking 6DOF para simracing. Recibe la pose de la cabeza (iPhone por
UDP o Kinect v1 por infrarrojos) y la escribe en la memoria compartida de
**FreeTrack 2.0**, que es lo que leen los simuladores con soporte nativo de
TrackIR (Assetto Corsa EVO, Assetto Corsa, iRacing, etc.).

```
iPhone X (ARKit / TrueDepth)  --UDP 4242 (cm + grados)-->  Simtrack.App
iPhone X                      --UDP 4243 (JSON control)-->  Simtrack.App
iPhone X                      <--UDP 4244 (telemetria)---  Simtrack.App
Kinect v1 (IR nativo)         --UDP 4246 (cm + grados)-->  Simtrack.App
Tracker externo (OpenTrack)   --UDP 4247 (6 double)----->  Simtrack.App
Simtrack.App  --~220 Hz-->  FT_SharedMem (108 bytes)  -->  Assetto Corsa EVO
```

## Instalador (lo mas comodo)

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\Build-Installer.ps1
```

Genera `dist\SimtrackBridge-1.0.0-beta-Setup.exe`, un unico ejecutable que
incluye **todo**:

- la app self-contained (no hace falta instalar .NET),
- el puente del Kinect con **OpenCvSharp** y sus DLLs nativas,
- los modelos **Haar** y **LBF** de la cara,
- scripts de firewall y diagnostico,
- el **Kinect Runtime v1.8 oficial** (drivers + runtime) como componente
  opcional, para no tener que instalar el SDK a parte.

El instalador copia a `Program Files`, crea accesos directos, **abre los
puertos UDP en el firewall**, registra el desinstalador y ofrece lanzar la app.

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
   vtable, comprobado con `ProbeTex`) para leer los 640x480 a 16 bits.

Herramientas de diagnostico del sensor: `ProbeIr.exe` (barrido de flags/tipos) y
`ProbeTex.exe` (mapeo de la vtable de la textura).

## Firewall

El instalador crea las reglas. Para hacerlo a mano (PowerShell administrador):

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\Allow-Firewall.ps1
```

Puertos: UDP **4242** y **4243** (iPhone), **4245** (descubrimiento),
**4246** (Kinect), **4247** (tracker externo).

'## Modo libfreenect (RGB + profundidad simultáneos)

Con el driver **libusbK** instalado en la cámara (Zadig), el puente puede usar
`libfreenect` en lugar del SDK de Microsoft:

- **RGB 640x480 a ~30 fps + mapa de profundidad en mm a la vez** (el SDK no
  permite IR y color juntos; libfreenect sí permite color y profundidad).
- Detección con **YuNet** (red neuronal) sobre la imagen de color: detecta en
  todas las pruebas ~17-21 poses/s (poses = frames), con la malla de 68 puntos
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
  `simtrack.settings.json` para usar la cámara RGB (aprox. 20 fps, detección
  sin el preprocesado de IR); por defecto `"ir"`.
- **Near mode**: `NuiImageStreamSetImageFrameFlags(stream, ...)` acepta la
  bandera (S_OK) incluso en el sensor de Xbox, pero **el flujo de profundidad
  deja de entregar fotogramas**. Es decir, el sensor no soporta near mode y
  el FaceTracker en rango cercano no es posible con este hardware.

## Registro CSV para comparar fuentes

Con `"LogCsv": true` en `simtrack.settings.json`, el puente escribe
`%LocalAppData%\\Simtrack\\poses.csv` con una línea por pose recibida:

```
utc;ms;source;x_cm;y_cm;z_cm;yaw_deg;pitch_deg;roll_deg
```

`source` es `iphone`, `kinect` o `external`. Sirve para comparar el Kinect con
el iPhone (referencia ARKit) en la misma sesión y con el mismo reloj.
Medición hecha con una secuencia de rotación (86 s):

| Eje | Correlación | Ganancia | Lectura |
| --- | --- | --- | --- |
| yaw | 0,42 | 1,02 | correcto (1° real = 1° medido, 0 ms de lag) |
| X | -0,60 | -0,55 | invertido (convención ARKit/Kinect) |
| roll | -0,41 | -0,19 | invertido |
| pitch | 0,36 | 0,04 | corregido en 1.2.2 con el pitch geométrico |

## Motor de la cámara

En **AJUSTES → CÁMARA (KINECT)** hay botones SUBIR / BAJAR que mueven el motor
del sensor en pasos de 5°. La app manda la orden por UDP local 4248 al puente,
que aplica el ángulo en el propio sensor (por eso no hay que abrir el Kinect dos
veces ni cerrar la app).

## Robustez

- Cierre limpio del sensor al salir o al caer el proceso (evita el estado zombi
  que obliga a desenchufar el Kinect).
- Reconexión automática si el sensor se desconecta (cable/USB).
- Si el puente muere, la app lo relanza sola (vigilancia cada 5 s).
- La última orientación válida se mantiene 800 ms si un fotograma no detecta la cara.

## Fuentes de pose y prioridad

1. **Tracker externo** (UDP 4247, formato OpenTrack) cuando hay datos frescos.
2. **Kinect** (UDP 4246) si esta conectado.
3. **iPhone** (UDP 4242).
4. En modo `auto` el Kinect aporta posicion y el iPhone rotacion.

## Probar sin simulador

1. Arrancar la app.
2. iPhone: misma red o USB, pestana Tracking.
3. La ventana debe pasar a `IPHONE CONECTADO`, subir el contador de paquetes y
   moverse las cifras al mover la cabeza.
4. `SALIDA FREETRACK 2.0` muestra `Escribiendo en FT_SharedMem` (~220 Hz).

## Ajustes y logs

- Ajustes: `%LocalAppData%\Simtrack\simtrack.settings.json`
  (si existe uno junto al `.exe`, se usa ese: modo portable).
- Log del Kinect: `%LocalAppData%\Simtrack\kinect.log`.

```json
{
  "InvertX": true,
  "InvertY": false,
  "InvertZ": false,
  "InvertYaw": false,
  "InvertPitch": false,
  "InvertRoll": false,
  "RotationSmoothing": 0.15,
  "PositionSmoothing": 0.25,
  "KinectMode": "freenect"
}
```

## Compilar

```powershell
dotnet build .\Simtrack.Bridge.slnx
# puente del Kinect (usa csc de .NET Framework 4.8, sin Visual Studio)
powershell -ExecutionPolicy Bypass -File .\tools\Build-Kinect.ps1
```

El puente del Kinect necesita que exista `Simtrack.Kinect\deps\lib` con
`OpenCvSharp.dll`, `OpenCvSharpExtern.dll`, `System.Memory.dll` y compania, mas
los modelos `haarcascade_frontalface_default.xml` y `lbfmodel.yaml` (no se
versionan por tamano).

## Estructura

| Proyecto | Contenido |
| --- | --- |
| `Simtrack.App` | Ventana WPF, `BridgeService` (orquesta todo), `SimtrackPaths` |
| `Simtrack.Communication` | `IphoneReceiver` (4242/4243), `TelemetrySender` (4244), `KinectReceiver` (4246), `ExternalPoseReceiver` (4247) |
| `Simtrack.Core` | Modelos y `PoseFusion` (recentrado, suavizado, grados→radianes) |
| `Simtrack.Output` | `FTTypes` y `FreeTrackWriter` (memoria compartida 108 B) |
| `Simtrack.Kinect` | `KinectHost` (SDK + IR nativo), `RgbHeadPose` (Haar + LBF + solvePnP) |

## Formato del paquete del iPhone (4242)

48 bytes = 6 `double` little-endian: X, Y, Z en cm y Yaw, Pitch, Roll en grados,
relativos a la referencia de recentrado.

## Formato del tracker externo (4247)

48 bytes = 6 `double` little-endian, el paquete de OpenTrack: X, Y, Z en metros
y Yaw, Pitch, Roll en radianes o grados (se detecta solo).
