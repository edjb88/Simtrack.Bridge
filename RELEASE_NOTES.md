# Simtrack Bridge 1.3.2

Instalador: **`SimtrackBridge-1.3.2-Setup.exe`** (Windows x64, un solo `.exe`).
El SHA256 está en **`SHA256SUMS.txt`**, adjunto a la release, y en las notas de la
propia release.

## Corrección de la 1.3.2: YuNet corrupto en la 1.3.1

La **1.3.1 se publicó con el modelo YuNet corrupto**: en vez del modelo real
(232 589 bytes, sha256 `8f2383e4…fa4`) el instalador llevaba un puntero de Git LFS
de **131 bytes**, así que la detección de cara por red neuronal (YuNet) no
funcionaba y el host caía a Haar. **La 1.3.2 corrige esto**; el resto de las
funciones son idénticas a la 1.3.1.

- **Causa**: `tools/Get-Deps.ps1` bajaba YuNet desde `raw.githubusercontent.com`,
  que para los ficheros publicados con Git LFS en opencv_zoo sirve el puntero de
  131 bytes en vez del blob; la verificación se limitaba a comprobar que el
  fichero existía.
- **Arreglo** (en master desde la PR #25): `Get-Deps.ps1` descarga YuNet desde
  `media.githubusercontent.com` (que sí sirve el blob LFS), exige un tamaño
  mínimo de 200 000 bytes y verifica el **sha256** tanto de ficheros ya existentes
  como de descargas nuevas; si algo no cuadra, falla en voz alta y no genera
  instalador.

Si tenías la 1.3.1 instalada, **reinstala con este instalador**: es el mismo
programa, pero con el modelo de detección correcto.

## Requisitos

- Windows 10/11 x64.
- Kinect v1 (Xbox 360) con el driver **libusbK** en «Xbox NUI Camera» (y
  «Xbox NUI Motor» si se quiere el motor), instalado con **Zadig**. No hace
  falta el SDK de Microsoft.
- Para los juegos con TrackIR, el instalador registra el puente **NPClient**
  (64 y 32 bits); las DLL quedan en la carpeta `TrackIR` de la instalación.

## Novedades de la 1.3.1

- **Asistente de primer arranque** (5 pasos): sensor y driver (con botón para
  Zadig y DIAGNÓSTICO), colocación con aviso de distancia 80-150 cm, prueba de
  ejes con inversiones y recentrado, TrackIR/NPClient y resumen. Se relanza
  desde **AJUSTES → ABRIR ASISTENTE**.
- **Telemetría por etapas** (host → app por UDP 4251, visible en PROBAR y en
  `kinect.log`): fps, tiempos de YuNet/Haar, LBF, PnP, filtro y edad del frame
  (p50/p95), poses aceptadas y rechazos por motivo, distancia y focal.
- **Filtro rotacional en cuaterniones** por defecto (slerp adaptativo, mismo
  ruido que Euler y algo mejor respuesta); `--rotfilter=euler` mantiene el
  anterior.
- **Calibración con profundidad**: focal automática persistida
  (`focal_auto.txt`), aviso de distancia fuera de 80-150 cm en PROBAR y
  DIAGNÓSTICO, y compensación de inclinación del motor corregida (grados y
  convención de rotación).
- **Salida UDP opcional** (OpenTrack, 48 B = X/Y/Z en cm y yaw/pitch/roll en
  grados, ~120 Hz, puerto 4252), **umbral de confianza** (`MinQuality`, mantiene
  la última pose) y **recentrado rápido** solo de giro o solo de posición.
- **Robustez de sesión larga**: `kinect.log` (2 MB), `latency.log` (1 MB) y
  `poses.csv` (10 MB, también en caliente) rotan; el host se reinicia si se
  cierra o deja de mandar telemetría más de 10 s; `tools/Test-Soak.ps1` mide
  memoria, handles, reinicios y rotaciones.
- **Ajustes en dos niveles y presets**: PROBAR muestra lo básico (presets,
  ganancias, suavizado, invertir, perfiles) y, con «Mostrar ajustes
  avanzados» (se recuerda), focal, curvas, zona muerta, predicción, confianza
  mínima, tracker externo y salida UDP. Presets **Suave, Equilibrado, Ágil y
  Simracing**.
- **Banco de regresión** (`Simtrack.Replay`) y utilidades de diagnóstico:
  `--rawlog`, `--landmarklog`, `--dump-frames`, `--ir-markers` /
  `--markerlog`, `Compare-Pnp.ps1`, `Compare-Filters.ps1`,
  `Analyze-Markers.ps1`.

## Temas evaluados que no cambian el comportamiento

- **PnP ponderado** (4.2): medido y descartado; se mantiene yaw 2D + PnP de
  6 puntos, con reinicio frío tras pérdida.
- **Landmarks ONNX** (4.7): evaluado frente a LBF (28 MB, sin mejora de ruido,
  peor en IR); no se adopta.
- **Clip reflectante IR** (4.6): detector, registro y protocolo preparados; la
  medición con clip físico queda pendiente (no hay material reflectante en la
  máquina de desarrollo).

## Verificación

- **95 tests** en `Simtrack.Tests` (sin framework), ejecutados en CI.
- CI de cada PR: app + tests + host Kinect compilado + shim NPClient 64/32.
- Mediciones (telemetría, filtros, PnP, calibración, marcadores IR, ONNX,
  rotación de logs y soak de ~10 min) en [PRUEBAS.md](PRUEBAS.md).
- Instalador generado con `tools/Build-Installer.ps1` (payload validado: 17
  ficheros, sin Kinect SDK ni Runtime).

## Límites conocidos y pendientes

- **4.3**: falta One Euro sobre landmarks antes del PnP, control de estabilidad
  en micro-movimientos y zona neutra suave/asimétrica con meseta central.
- **4.4**: faltan pivote de cabeza, offset de cámara y calibración neutral
  persistente.
- **4.5**: faltan vistas guardadas tipo Snap View y hotkeys de recentrado
  parcial.
- **4.6**: falta la prueba con clip reflectante físico; sin ella no se estima la
  pose con marcadores.
- **4.7**: ONNX descartado por ahora; queda el script de evaluación para otros
  modelos.
- El **modo IR facial** usa Haar + LBF (YuNet no detecta en infrarrojos).
- Movimiento → pantalla dentro del juego **sin medir** (requiere cámara lenta
  externa); el resto de la cadena está medido en PRUEBAS.md.
- El clip reflectante IR y el modelo ONNX **no** se incluyen en el instalador.
