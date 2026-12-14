# Referencias: de qué está hecho Simtrack y qué mirar para afinarlo

## De qué se basa este proyecto

| Pieza | Origen | Uso aquí |
| --- | --- | --- |
| `freenect.dll` + `libusb-1.0.dll` | OpenKinect **libfreenect** (compilado desde su `master`) | Lectura de RGB/IR y profundidad del Kinect v1 con driver libusbK |
| **libusbK** (Zadig) | libusbK | Driver que libera la cámara del stack de Microsoft y la deja usar `libfreenect` |
| **OpenCvSharp** 4.13 / OpenCV | opencv + shimat/opencvsharp | `FaceDetectorYN` (YuNet), `FacemarkLBF` (68 puntos), `solvePnP` |
| **YuNet** | opencv_zoo (face detection) | Detección de cara en color |
| **LBF** (`lbfmodel.yaml`) | OpenCV `FacemarkLBF` | Malla de 68 puntos sobre la cara |
| **Microsoft Kinect SDK v1.8** | SDK + Developer Toolkit | Rutas antiguas (`--sdk`, `--ir`) y ensamblados `Microsoft.Kinect.dll`, `Microsoft.Kinect.Toolkit.FaceTracking.dll` |
| **NaturalPoint TrackIR SDK** | interfaz NPClient | Protocolo de la DLL `NPClient64.dll` / `NPClient.dll` que implementa nuestro puente `tools/NPClientShim` |
| **FreeTrack 2.0** | memoria compartida `FT_SharedMem` / `FT_Mutext` | Salida para juegos con soporte FreeTrack (108 bytes) |
| App Simtrack (iPhone/ARKit + Windows) | proyecto previo del autor | Base del repo (`Simtrack.App`, `BridgeService`, etc.); la parte iPhone se ha retirado |

## Proyectos open source relacionados (útiles para calibrar)

- **opentrack** — <https://github.com/opentrack/opentrack>
  - Referencia de filtros (EWMA, One Euro, "Accela"/alpha), curvas de mapeo por eje,
    zonas muertas de rotación/traslación y recentrado. Su documentación de filtros
    explica el compromiso "suavidad vs retardo" y el uso de deadzones para el
    temblor en reposo.
  - Su cliente `contrib/trackir-client/client.c` confirma el protocolo NPClient:
    lee `HKCU\Software\NaturalPoint\NATURALPOINT\NPClient Location\Path`, le
    concatena directamente `NPClient64.dll`/`NPClient.dll` (por eso **Path debe
    acabar en `\`**), y llamada a llamada usa
    `NP_RegisterWindowHandle → NP_RegisterProgramProfileID → NP_QueryVersion →
    NP_RequestData → NP_StopCursor → NP_StartDataTransmission → NP_GetData`.
    Nuestro puente implementa todas ellas.
  - `tracker-udp` de opentrack define el formato UDP 4247 que ya acepta la app.
- **KINECT2TIR** — <https://github.com/Joseris/KINECT2TIR>
  - Kinect v1 → TrackIR/NPClient; instala NPClient.dll una vez y usa perfiles;
    recentrado con F12; opción de sacar la pose cruda por UDP para OpenTrack.
  - Confirma el esquema: instalar la DLL en el registro una sola vez y dejar que
    el juego la cargue.
- **FaceTrackNoIR** (fork en <https://github.com/kineticgar/facetracknoir>)
  - Interfaz FreeTrack/TrackIR con varios trackers (incluido Kinect) y filtros
    EWMA; su `NPClient.dll` modificada es la que usó KINECT2TIR.
- **FreeTrack 2.0** — protocolo de memoria compartida; los juegos que lo usan
  leen `FT_SharedMem` sin DLL. La app ya escribe ahí a ~220 Hz.
- **KerbTrack** — <https://github.com/pizzaoverhead/KerbTrack>
  - Plugin de KSP que lee FreeTrack/FaceTrackNoIR/TrackIR; útil como referencia del
    protocolo desde el lado del juego.
- **head-tracking-rs** — <https://docs.rs/head-tracking-rs>
  - Cliente TrackIR (NPClient) y OpenTrack UDP en Rust; útil para otra
    implementación de referencia.
- **OpenCV `solvePnP` / `solvePnPGeneric`** (IPPE, SQPnP) y la documentación del
  problema "PnP con pocos puntos": explica las dos ramas casi equivalentes que
  causaban los saltos de 40-50° y por qué conviene usar más puntos o forzar una
  solución coherente temporalmente.
- **Head Pose Estimator de Gabriele Fanelli** (usado por KINECT2TIR) — enfoque
  de regresión sobre la cara con Kinect; alternativa a `solvePnP` cuando la
  rotación con 6 puntos es inestable.
- **Linuxtrack** — implementa el mismo puente en Wine: escribe
  `HKCU\Software\NaturalPoint\NATURALPOINT\NPClient Location\Path` y
  `HKCU\Software\Freetrack\FreetrackClient\Path` (ver su commit "unify native
  Wine bridge install"). Confirma que hay que escribir también la clave de
  FreeTrack si se quiere que juegos antiguos lo vean.

## Qué se ha aplicado ya en Simtrack

- `PoseFusion`: recentrado promediado (~0,5 s), suavizado por tiempo, ganancias e
  inversiones por eje.
- Host del Kinect: rechazo de poses imposibles, consistencia temporal del PnP
  (si la nueva solución salta >10° y la anterior aún explica los puntos, se queda
  la anterior) y **filtro One Euro** solo en yaw/pitch/roll.
- Puente NPClient: firma correcta, registro en HKCU/HKLM/WOW6432Node, Path con
  barra final, DLL de 32 y 64 bits.
- **Modo de prueba** en la app: ventana `PROBAR` con punto en vivo, 6 ejes,
  ganancias/suavizado/invertir y recentrado, sin abrir ningún juego.

## Ideas pendientes de probar (aprendidas de los proyectos anteriores)

1. **Curva de respuesta por eje** (como los "mapping curves" de opentrack): en
   lugar de solo ganancia lineal, permitir exponente por eje para que los
   movimientos pequeños sean finos y los grandes sigan teniendo recorrido.
2. **Deadzone de rotación configurable** directamente en la app (ahora está en
   `npclient_shim.ini`).
3. **Reacquisition gate**: si se pierde la cara, no aceptar una pose nueva hasta
   que sea estable N fotogramas (evita el salto al reenganchar).
4. **Profundidad para la rotación**: el mapa de profundidad del Kinect permite
   ajustar la nube de puntos de la cara (ICP/Procrustes) para yaw/pitch/roll;
   KINECT2TIR y Fanelli lo usan como alternativa al PnP.
5. **Perfiles** (como KINECT2TIR): guardar/conmutar varios ajustes por juego.

## Nota sobre `D:\copia`

`MEMORIA_DSH` contiene 32 sesiones de DeepSeek Harness en formato
`session.v4.jsonl.zstd`, más la configuración (`cordis.yml`, `workspace.json`,
`RESTAURAR_DSH.ps1`). Se descomprimieron y buscaron "Simtrack"/"Kinect": la única
mención a Simtrack es un listado del Escritorio (26-11-2026) con
`Simtrack.App.exe` y `simtrack.settings.json`; las sesiones con más contenido de
head tracking son de **opentrack**/auriculares (Sony, Nothing), no del repo.
Es decir: la copia no contiene la sesión que creó el repo, pero sí confirma que
la app existía antes y que opentrack fue la referencia principal.

## Afinado (14-12-2026): lecciones medidas

- **LBF a contraluz:** fallaba y colocaba la malla dispersa. Con CLAHE previa +
  validación geométrica del ajuste (proporción ojos/boca/nariz) desaparecen los
  frames malos.
- **Yaw:** el PnP de 6 puntos da ~30° de yaw en una cara simétrica con este
  modelo (proporciones verticales incoherentes). El yaw se obtiene ahora de la
  geometría 2D (nariz frente al centro de ojos y boca). Medido: yaw sd 1,2°.
- **Calibración:** nunca fijar inversiones a ciegas; conmutar solo con dos
  gestos opuestos y magnitud clara (medianas).
- **NPClient:** Path con barra final; 64 y 32 bits; HKCU y HKLM (64/WOW6432).
