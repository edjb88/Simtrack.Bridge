# Simtrack Bridge (Windows)

> Estado frente a la lista de mejoras y pendientes conocidos:
> [CAMBIOS.md](CAMBIOS.md). Mediciones, tablas de pruebas y método de medida:
> [PRUEBAS.md](PRUEBAS.md).
>
> Auditorías de trabajo: [docs/AUDITORIA_TRACKING.md](docs/AUDITORIA_TRACKING.md)
> (asociación, predictores, profundidad) y
> [docs/AUDITORIA_CAPTURA.md](docs/AUDITORIA_CAPTURA.md) (captura, USB, IR).
>
> **Importante**: la **1.3.1 se publicó con el modelo YuNet corrupto** (la
> detección por red neuronal no funcionaba); la **1.3.2 lo corrige**. Detalle y
> resto de novedades (asistente de primer arranque, presets, telemetría, filtro en
> cuaterniones, calibración automática, salida UDP, sesión larga):
> [RELEASE_NOTES.md](RELEASE_NOTES.md).

## Estado actual (1.3.3)

- **Captura por libfreenect** (driver libusbK en la cámara): RGB e infrarrojos
  conmutables + profundidad en mm, todo a la vez por el mismo USB.
- **Detección**: YuNet (red neuronal) + LBF (68 puntos) en RGB, a los ~30 fps
  reales del sensor; Haar + LBF en IR (luz baja), con ROI de profundidad. El
  host procesa solo frames nuevos. Ventana predictiva experimental para YuNet
  (`--roi` en el host, apagada por defecto; A/B y decision en PRUEBAS §29).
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
- **Instalador 1.3.2** (la versión sale del `.csproj` de la app; en el PC de
  pruebas los binarios se actualizan en el sitio a 1.3.3 con respaldo
  `.bak-<fecha>`, el instalador Inno se regenera cuando haga falta) con
  `freenect.dll`, `libusb-1.0.dll`, YuNet, OpenCV y modelos Haar/LBF.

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

### Primer arranque

La primera vez que se crean los ajustes se abre el **ASISTENTE**: comprueba el
sensor (con botón para Zadig y DIAGNÓSTICO), la colocación y distancia, la prueba
de ejes (con inversiones y recentrado), TrackIR/NPClient y un resumen. Se puede
volver a abrir en cualquier momento desde **AJUSTES → ABRIR ASISTENTE**.

Puente de tracking 6DOF para simracing. Recibe la pose de la cabeza del Kinect
v1 (o de un tracker externo) y la publica a la vez en la memoria compartida de
**FreeTrack 2.0** y en la interfaz **NPClient / TrackIR**, que es lo que leen
Assetto Corsa EVO, Assetto Corsa, iRacing y otros juegos con soporte TrackIR.

```
Kinect v1 (RGB/IR + profundidad)  --UDP 4246 (cm + grados)-->  Simtrack.App
Tracker externo (OpenTrack)       --UDP 4247 (6 double)----->  Simtrack.App
Amethyst (plugin_SimtrackBridge)  --UDP 4247 (6 double)----->  Simtrack.App
Simtrack.App  --~220 Hz-->  FT_SharedMem (108 bytes)  -->  juegos FreeTrack
Simtrack.App  --NPClient64.dll/NPClient.dll-->  juegos TrackIR
```

## Instalador (lo mas comodo)

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\Build-Installer.ps1
```

Genera `dist\SimtrackBridge-1.3.2-Setup.exe`, un unico ejecutable que
incluye **todo**:

- la app self-contained (no hace falta instalar .NET),
- el puente del Kinect con **OpenCvSharp** y sus DLLs nativas,
- los modelos **Haar** y **LBF** de la cara,
- el puente **NPClient / TrackIR** (`TrackIR\NPClient64.dll` para 64 bits y
  `NPClient.dll` para 32 bits),

El instalador copia a `Program Files`, crea accesos directos, registra el
desinstalador y ofrece lanzar la app. No crea reglas de firewall: los receptores
internos escuchan en loopback.

## Modo libfreenect (RGB + profundidad simultáneos)

Con el driver **libusbK** instalado en la cámara (Zadig), el puente puede usar
`libfreenect` (sin SDK de Microsoft):

- **RGB/IR 640x480 a ~30 fps + mapa de profundidad en mm a la vez**.
- Detección con **YuNet** (red neuronal) sobre la imagen de color: detecta en
  todas las pruebas ~30 poses/s reales (Kinect v1 RGB a 30 fps; la salida a ~220 Hz repite/predice), con la malla de 68 puntos
  de LBF encima.
- La Z sale del mapa de profundidad (mm reales).
- Paso a infrarrojos automático cuando falta luz (brillo medio < 18).
- Motor: `freenect_set_tilt_degs` desde AJUSTES → CÁMARA.
- No hace falta el Kinect SDK de Microsoft: el modo `ir`/`sdk` anterior se
  retiró; si un `simtrack.settings.json` antiguo trae `KinectMode`, se ignora.

Requisitos: driver **libusbK** en "Xbox NUI Camera" (y opcionalmente "Xbox NUI
Motor") mediante Zadig. Eso **desactiva el SDK de Microsoft**; para volver:
Administrador de dispositivos → desinstalar el dispositivo marcando "Eliminar
software del controlador" → Acción → Buscar cambios de hardware.

## Cámara e infrarrojos

- El host arranca en RGB y cambia solo a infrarrojos cuando el brillo baja; el
  flujo de profundidad va aparte.
- **Near mode no existe** en el sensor de Xbox: la bandera se acepta pero el
  flujo de profundidad deja de entregar fotogramas. No se usa.
- Si el flujo de profundidad se detiene o queda obsoleto (>500 ms, ajustable
  con `--max-age-ms=`), el tracking no se congela: la Z cae al tamaño de cara y
  el log lo indica. `--no-depth` desactiva la profundidad desde el arranque.

## Calibración

- **AJUSTES → INICIAR CALIBRACIÓN**: sigue los movimientos guiados (yaw, pitch y
  roll); la app ajusta ganancias e inversiones y guarda los ajustes al terminar.
  La calibración es solo de ejes (yaw, pitch, roll): no mueve el motor.
- **Recentrar**: botón RECENTRAR o **F12** desde cualquier ventana. El offset se
  promedia ~0,5 s y se aplica con un fundido de 250 ms.
- **Ajuste fino** (abajo, en PROBAR): ganancias, curvas, zona muerta, predicción,
  inversiones, focal y unidades del tracker externo.
- **Motor**: AJUSTES → CÁMARA (KINECT) SUBIR/BAJAR; el ángulo se lee del sensor
  y su inclinación se compensa en la pose.

## Ajuste fino sin juego (ventana PROBAR)

- **Presets** (Suave, Equilibrado, Ágil, Simracing; valores de partida, no
  medidos) y dos niveles: el bloque
  **básico** (ganancias, suavizado, invertir, perfiles) y el **avanzado**
  colapsable (focal, curvas, zona muerta, predicción, confianza mínima, tracker
  externo y salida UDP), que se recuerda en `AdvancedMode`.
- Ganancias por eje (yaw/pitch/roll), **curvas de respuesta** (exponente 0,3-3;
  >1 = más fino en movimientos pequeños) y **zona muerta** de giro por eje en
  grados.
- Suavizado de rotación y posición, **predicción de salida** (0-120 ms, acotada
  por velocidad), **confianza mínima** (0-100 %: por debajo se mantiene la última
  pose) e inversión de los 6 ejes.
- **Salida UDP opcional** (casilla "Enviar pose", puerto 4252): paquete de 48 B
  con X/Y/Z en cm y yaw/pitch/roll en grados, a ~120 Hz; para OpenTrack u otras
  apps. **Recentrado rápido**: solo giro, solo posición o total.
- Unidades del tracker externo (UDP 4247): metros/cm y radianes/grados.
- **Perfiles por juego**: se guardan como JSON en `%LocalAppData%\Simtrack\profiles`
  y se cargan con un clic; EXPORTAR/IMPORTAR permiten compartirlos como fichero.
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
- **Telemetría (4.1)**: el host manda cada segundo fps, ms por etapa (YuNet/Haar,
  LBF, PnP, filtro, edad del frame) y rechazos por motivo por UDP 4251
  (loopback); se ve en PROBAR y en `kinect.log`. `poses.csv` añade las poses
  `fused_*` y `emitted_*` junto a la cruda. Detalles y banco de regresión
  (`Simtrack.Replay`) en [PRUEBAS.md](PRUEBAS.md).
- **Telemetría de sensor (1.3.3)**: `dval=` (validez de la medida de
  profundidad), `br=`/`ibr=` (brillo RGB/IR) en `kinect.log`, para auditar la
  conmutación RGB↔IR y la calidad de profundidad sin repetir pruebas físicas.
- **Recuperación USB (1.3.3)**: si la captura se estanca (cable desconectado),
  el host reabre el dispositivo cada 5 s (`FreenectHost.Reopen`) hasta que
  vuelve el sensor; verificado en vivo (poses reanudan sin reiniciar la app).
- **Vuelta a RGB con sonda (1.3.3)**: en modo IR, cada 20 s se conmuta un
  instante a RGB y se lee un frame estabilizado; dos lecturas con luz (>18)
  devuelven a RGB. En habitaciones LED el IR ambiente no senala la luz visible
  (`ibr` 24-25 medido) y el umbral `ir>70` solo basta con luz IR rica.
- **Asociación y predictores (1.3.3)**: `FaceAssociation` (selección de cara
  por distancia normalizada + consistencia de tamaño + confianza, con puerta
  consciente de escala), `SpatialHint` (EMA de velocidad del hint) y
  `DepthStats` (mediana + MAD + razón de validez de profundidad); ver
  [docs/AUDITORIA_TRACKING.md](docs/AUDITORIA_TRACKING.md).
- **Sesión larga (4.8)**: `kinect.log` rota a 2 MB (`--log-max`), `latency.log` a
  1 MB y `poses.csv` a 10 MB (también en caliente). El watchdog reinicia el
  puente si se cierra o deja de mandar telemetría más de 10 s (recentrando
  después); `tools/Test-Soak.ps1` mide memoria, handles y rotaciones.
- **Calibración con profundidad (4.4)**: PROBAR muestra distancia y focal; la
  focal se autocalibra con la profundidad y la malla (`--auto-focal`, casilla
  "Focal automática") y se guarda en `focal_auto.txt`; aviso si la cara está
  fuera de 80-150 cm. Detalles en [PRUEBAS.md](PRUEBAS.md).


- Cierre limpio del sensor al salir o al caer el proceso (evita el estado zombi
  que obliga a desenchufar el Kinect).
- Reconexión automática si el sensor se desconecta (cable/USB): el host
  reabre el dispositivo cada 5 s mientras la captura está estancada (PR #47).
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
  "KinectCamera": "ir", "LogCsv": true
}
```

## Compilar

Requisitos:
- .NET SDK 10 para la app.
- `tools/Get-Deps.ps1` copia a `Simtrack.Kinect\deps\lib` OpenCV, los modelos y
  los binarios nativos vendorizados `freenect.dll` y `libusb-1.0.dll`
  (`Simtrack.Kinect\vendor`, con sus licencias).

```powershell
# 1. dependencias del puente (OpenCV, modelos, System.*)
powershell -ExecutionPolicy Bypass -File .\tools\Get-Deps.ps1
# 2. app
dotnet build .\Simtrack.Bridge.slnx
# 3. puente del Kinect (csc de .NET Framework 4.8, sin Visual Studio)
powershell -ExecutionPolicy Bypass -File .\tools\Build-Kinect.ps1
```

El puente NPClient (DLL de 64 y 32 bits) se compila con MSYS2: ver
`tools\NPClientShim\build.sh`; las DLL ya compiladas van en `Simtrack.App\TrackIR`.

`Simtrack.Kinect\Simtrack.Kinect.csproj` permite abrir/compilar el host desde
Visual Studio con `deps\lib` poblado; no entra en la solución, pero la CI
compila el host con `Build-Kinect.ps1` en el job `host`. Tests:
`dotnet run --project Simtrack.Tests`.

CI (`.github/workflows/build.yml`): `app` (build + tests), `host` (host con
csc) y `shim` (NPClient 64/32; tras compilar compara con `objdump -p` que los
exports `NP*` coincidan exactamente con los de `Simtrack.App/TrackIR/`, y falla
si difieren).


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
recomprobar. En el primer arranque se abre el ASISTENTE (sensor, colocación,
prueba, TrackIR y resumen). El log del host se escribe compartido para poder
leerlo mientras el puente está en marcha.


## Datos de mediciones

Los CSV crudos de las sesiones citadas en [PRUEBAS.md](PRUEBAS.md) estan en
`docs/mediciones/` (con un README que mapea cada fichero a su seccion).

## Herramientas

| Script | Uso |
| --- | --- |
| `tools/Get-Deps.ps1` | Descarga OpenCV, modelos y System.* para compilar el puente |
| `tools/Build-Kinect.ps1` | Compila el host del Kinect (csc 4.0) |
| `tools/Build-Installer.ps1` | Genera el instalador Inno Setup |
| `tools/RawNoise.ps1` | Ruido de alta frecuencia de la pose cruda (`--rawlog`) |
| `Simtrack.Replay` | Banco de regresión: replaya `rawlog`/`poses.csv` por `PoseFusion` sin Kinect |
| `tools/Compare-Pnp.ps1` | Compara el PnP actual con el ponderado (`--alt-pnp`) en un rawlog |
| `tools/Compare-Filters.ps1` | Compara el filtro Euler con el de cuaterniones en un rawlog |
| `tools/Analyze-Markers.ps1` | Resume un `--markerlog` del experimento de marcadores IR |
| `tools/Evaluate-OnnxLandmarks.py` | Evalúa un modelo ONNX de 68 landmarks frente a LBF sobre frames de `--dump-frames` (desarrollo; requiere onnxruntime) |
| `tools/Test-Soak.ps1` | Sesión larga: arranca la app y muestrea memoria/handles/CPU, reinicios del host y rotación de logs |
| `tools/Analyze-Poses.ps1` | Métricas offline de `poses.csv` (tasa, temblor, intervalos entre poses) |
| `tools/NPClientShim/` | Fuente y notas de compilación de las DLL NPClient |

## Releases

- `.github/workflows/release.yml` (`workflow_dispatch` o push de un tag `v*`):
  compila app + tests, módulos NPClient 64/32 e **instalador** (job `installer`:
  `Get-Deps` + `Build-Kinect` + Inno Setup por Chocolatey + `Build-Installer`,
  que genera `dist/SHA256SUMS.txt`). Con `make_release=true` (o en push de tag)
  crea o actualiza un **borrador de release** `v<versión>` y le adjunta
  `NPClient64.dll`, `NPClient.dll`, `SimtrackBridge-<versión>-Setup.exe` y
  `SHA256SUMS.txt`; las notas (`RELEASE_NOTES.md` + SHA256) se reescriben con el
  hash del instalador generado.
- En local: `tools\Build-Installer.ps1` (Inno Setup + deps vendorizadas) genera
  el instalador y `dist/SHA256SUMS.txt`; mismo resultado que el job de CI.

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
- **Hoja de ruta maestra 2026-2027** — objetivo global del proyecto (arquitectura
  multisensor, independencia de Microsoft SDK, Kinect V1/V2, face/body/hand
  tracking y reconstrucción funcional de Brekel): `docs/ROADMAP_MAESTRA_2026_2027.md`.
  Se ejecuta al cerrar las fases en curso del plan de tracking adaptable.

## Licencia

MIT; ver `LICENSE` (incluye la lista de terceros: OpenCvSharp/OpenCV, YuNet, LBF,
libfreenect/libusb).

## Amethyst / K2VR (integración)

[Amethyst](https://docs.k2vr.tech) (K2VR, antes KinectToVR) es una plataforma
modular de tracking para **cuerpo completo en VR** con Kinect v2/360,
PSMoveService y owoTrack, con plugins C# (`ITrackingDevice`/`IServiceEndpoint`)
y salida a SteamVR/OSC. Simtrack.Bridge cubre otro hueco: **cabeza 6DOF para
simracing** con Kinect v1, publicando en memoria compartida FreeTrack y en la
interfaz TrackIR/NPClient que leen Assetto Corsa, iRacing, etc. Son
complementarios, no competitivos.

En `amethyst/` hay un **servicio de Amethyst** (`plugin_SimtrackBridge.dll`)
que reenvía la cabeza que calcula Amethyst (con el sensor que sea: Kinect
v2/360, owoTrack, PSMove…) al tracker externo de Simtrack.Bridge por UDP 4247
en el formato OpenTrack. Así cualquier sensor compatible con Amethyst puede
alimentar el emulador TrackIR sin cambios en la app. Instrucciones:
[amethyst/README.md](amethyst/README.md). Compila en CI (job
`amethyst-plugin`); la prueba en vivo con Amethyst + sensor pendiente de
hardware (PRUEBAS §18).

## Estructura

| Proyecto | Contenido |
| --- | --- |
| `Simtrack.App` | `BridgeService`, `MainWindow` (bandeja, F12), `TestWindow` (ganancias, curvas, zona muerta, predicción, perfiles, focal, unidades externas), `DiagnosticsWindow` (semáforos), `CalibrationWindow`, `PreviewWindow`, `SettingsWindow` (motor, TrackIR, autostart), `TrackIRInstaller`, `TrackIR\` (DLL NPClient 64/32) |
| `Simtrack.Communication` | `KinectReceiver` (4246), `ExternalPoseReceiver` (4247) |
| `Simtrack.Core` | Modelos y `PoseFusion` (recentrado, suavizado, grados→radianes) |
| `Simtrack.Output` | `FTTypes` y `FreeTrackWriter` (memoria compartida 108 B) |
| `Simtrack.Tests` | Tests mínimos sin framework (`dotnet run --project Simtrack.Tests`); corren en la CI |
| `Simtrack.Kinect` | `KinectHost` (bucle freenect, motor, One Euro, gate, calidad, tilt, secuencia), `FreenectHost` (libfreenect + frames/edad), `RgbHeadPose` (YuNet + LBF + CLAHE + yaw 2D + PnP) |
| `amethyst/` | Plugin de Amethyst/K2VR (`plugin_SimtrackBridge`): servicio UDP que alimenta el tracker externo con la cabeza de Amethyst |

## Formato del tracker externo (4247)

48 bytes = 6 `double` little-endian, el paquete de OpenTrack: X, Y, Z y
Yaw/Pitch/Roll. La **salida UDP** opcional (puerto 4252, desactivada por
defecto) usa el mismo paquete, en cm y grados. Las unidades son ajustes explícitos (`ExternalPositionUnit`
`m`/`cm`, `ExternalAngleUnit` `rad`/`deg`; por defecto metros y radianes) y el
receptor escucha solo en 127.0.0.1.
