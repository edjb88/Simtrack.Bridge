# Estado frente al informe `Simtrack-Bridge-fallos-y-mejoras.md`

Fecha: 2026-12-15. Rama `master`.
Hecho = implementado y compilado; probado cuando se indica.

## Release 1.3.3 (2026-12-15)

Desde la 1.3.2 (tag en `1477e8a`) entraron las PR #31–#38:

- **PR #31** reproducibilidad UPNA: verificador + baseline versionado + correcciones
  (PRUEBAS §18).
- **PR #32/#33** medicion de saturacion de yaw en extremos (§19) y caracterizacion
  de la formula 2D (`yaw2D` vs GT, §20); colapso por encima de ~25–30° GT.
- **PR #34** FakeNect: grabacion (`SessionRecorder`) y reproduccion
  (`SessionReplayer`) de sesiones `.skrec` sin sensor; formato SKREC01 documentado.
- **PR #35** fix de unidades: doble conversion a grados en confianza por eje
  (`qPitch`/`qRoll`).
- **PR #36** captura de sesion de referencia guiada (`.skrec`) con guion por pasos.
- **PR #37** reset total por grabacion y gates intermedios alcanzables (fraccion
  del extremo medido); alineacion disco <12 GB y `devtools.flag`.
- **PR #38** bloqueos 32–35 de la auditoria (PRUEBAS §26): tilt real del motor
  (P/Invoke `freenect_update_tilt_state`/`freenect_get_tilt_state`/`get_tilt_degs`
  con estado; antes se leia basura y salia 0), IR sin profundidad ya no vuelve a
  dar al aire (pose degradada con aviso en el log), replay sobrevive la
  conmutacion RGB→IR (alto 640×488 inferido del primer evento IR; los `.skrec`
  antiguos siguen compatibles), y la captura guiada verifica que el `.skrec`
  existe y crece antes de anunciar «COMPLETADA».

## Lista de mejoras actual (plan de diciembre 2026)

| Punto | Estado |
| --- | --- |
| 1.1 Herramientas de diagnóstico sueltas en `Simtrack.Kinect/` | **Hecho**: 14 ficheros retirados; lo de usuario está en la ventana DIAGNÓSTICO. |
| 1.2 Scripts obsoletos (`Publish-Beta`, `inspect_onnx`, `Allow-Firewall`, `Diagnose-Network`) | **Hecho**: retirados; el instalador ya no crea reglas de firewall ni iconos de diagnóstico. |
| 1.3 Documentación | **Hecho**: README/PRUEBAS/CAMBIOS; `INFORME.md`, `PROBLEMAS.md` y `REFERENCIAS.md` pasan al historial de git. |
| 1.4 Rutas legacy IR/SDK del host | **Hecho**: host solo libfreenect; fuera `NativeIr.cs`, bucle SDK/IR, `KinectMode` (ignorado si viene en ajustes viejos) y referencias al SDK en build/deps/instalador. |
| 1.5 `.gitignore` | **Hecho**: reducido a ~25 líneas. |
| 1.6 Binarios NPClient | Parcial: `build.sh` documenta la regeneración; falta comparar exports en CI. |
| 2.1–2.3 Instalador mínimo, payload con lista blanca, tamaño | **Hecho**: fuera Kinect Runtime; payload con lista blanca y comprobación que falla si sobra/falta algo; tamaño medido en la PR. |
| 3.1 Host Kinect en CI | **Hecho**: job `host` en `build.yml` (Get-Deps + Build-Kinect, sin SDK). |
| 3.2 Host a .NET moderno | Evaluado: se mantiene net48/csc (OpenCvSharp sin paquetes extra y System.Drawing ya presente); migrar exigiría NuGet de System.Drawing.Common y más cambios. |
| 3.3 Release reproducible | **Hecho**: `release.yml` (`workflow_dispatch` y push de tags `v*`) con app+tests, host, shim 64/32 (comparando exports NPClient), job `installer` (Inno Setup + freenect/libusb vendorizados, deja `SHA256SUMS.txt`) y `draft-release` (DLLs + instalador + SHA256SUMS + notas con SHA256). **v1.3.1 publicada** con instalador generado en CI (sha256 `b87ff056…`, tag en `0dc27ad`); el aviso de versión de la app detecta v1.3.1 desde 1.3.0 (API `/releases/latest` = v1.3.1 y test de `UpdateCheck`). |
| 4.1 Telemetría por etapas y banco de regresión | **Hecho**: host con tiempos por etapa + rechazos por motivo + p50/p95 por UDP 4251 y en `kinect.log`; PROBAR los muestra; CSV con cruda/filtrada/emitida; `Simtrack.Replay` y lectores en Core con tests. |
| 4.2 PnP unificado + gate de reproyección | **Probado, sin cambio de salida**: PnP ponderado en paralelo + grabación de landmarks + `Compare-Pnp.ps1`; el ponderado sale peor (ruido yaw 8,61° vs 3,02° 2D; pitch/roll 2,06/2,21° vs 1,68/1,66°) y no sustituye la salida. Gate err>9 ya existía; añadido warm-start con reinicio frío tras >300 ms. |
| 4.3 Filtrado por cuaterniones / filtros | **Hecho (parcial)**: filtro adaptativo en cuaterniones por defecto (Euler con `--rotfilter=euler`), medido; **zona neutra suave** (smoothstep + meseta) en PoseFusion (auditoría 2, con test); faltan One Euro en landmarks antes del PnP, estabilidad en micro-movimientos separada del suavizado y curvas asimétricas. |
| 4.4 Calibración con profundidad | **Hecho (parcial)**: focal automática con profundidad y malla (`--auto-focal`, persistida en `focal_auto.txt` con su dispersión; `--eye-cm=`; telemetría `focalerr=` y PROBAR "focal X ± Y"; medido ~502 px, sd entre lotes ~11 px), tilt del motor corregido, aviso de distancia 80-150 cm; faltan pivote, offset de cámara, calibración neutral persistente y medir la distancia entre ojos en calibración guiada. |
| 4.5 Salida y continuidad | **Hecho (parcial)**: salida UDP 48 B opcional (~111 Hz medida; aviso si el destino no es local), umbral de confianza como slider (`MinQuality`, mantiene la última pose), continuidad por descarte y recentrado rápido por grupo; faltan vistas guardadas tipo Snap View con hotkey, recentrar mantener-soltar con overlay, verificar la salida UDP contra OpenTrack real e interpolar/medir la latencia percibida. |
| 4.6 Clip reflectante pasivo con IR | **Experimento instrumentado**: detector de blobs IR (`--ir-markers`) + `--markerlog` + `Analyze-Markers.ps1` + `--ir-video` fijo + dump IR; baseline sin clip (811 frames: 48 % con >=1 destello pequeno, 0,2 % con >=4) y protocolo; falta la prueba con clip fisico y, si procede, estimar la pose con los marcadores. |
| 4.7 Modelo de landmarks ONNX | **Evaluado, no adoptado**: modelo de 68 puntos de yinguobing (28 MB) frente a LBF; OCV DNN 4.9 lo ejecuta, pero el ruido no mejora (peor en IR), los puntos difieren ~20 % y la licencia y el tamano no compensan. Se mantiene LBF; quedan `--dump-frames` (host) y `tools/Evaluate-OnnxLandmarks.py` para futuras pruebas. |
| 4.8 Robustez de sesión larga (soak test) | **Hecho**: logs con rotación (`kinect.log` 2 MB, `latency.log` 1 MB, `poses.csv` 10 MB también en caliente), watchdog reinicia el host si se cierra o deja de mandar telemetría (>10 s, espera 60 s, recentrado), y `tools/Test-Soak.ps1` para medir memoria/handles/rotaciones; mediciones en PRUEBAS. |
| 5.1 Asistente de primer arranque | **Hecho**: asistente de 5 pasos (sensor/Zadig, colocación con distancia, prueba de ejes con inversiones y recentrado, TrackIR y resumen) con estado en vivo; se abre al crear los ajustes por primera vez (`wizard.pending`) y se relanza desde AJUSTES → ABRIR ASISTENTE; verificado con UI Automation. |
| 5.2 Dos niveles de ajustes y presets | **Hecho (parcial)**: PROBAR con nivel basico y avanzado colapsable recordado en `AdvancedMode`; `PresetLibrary` con Suave/Equilibrado/Ágil/Simracing y tests (valores de partida, no medidos); perfiles exportables/importables como fichero (`ProfileFile` con tests); faltan hotkeys asignables a volante/stick y medir los presets. |

## Pendientes tras la auditoria 2 (2026-12-14)

Hecho en esta pasada: exports NPClient en CI, freenect/libusb vendorizados con
licencias, instalador en CI, release v1.3.1 publicada (instalador + SHA256SUMS +
notas; sha256 del asset `b87ff056…`), version nueva detectable por la app,
dispersion de la focal (`--eye-cm`, `focalerr`, PROBAR), exportar/importar
perfiles como JSON, datos crudos en `docs/mediciones/`, analisis del sesgo de
yaw PnP y limpieza de ramas `mejoras/*` mergeadas.

Pendiente (no se ha medido ni cambiado el tracking):
- Hardware: protocolo del clip reflectante fisico (§9 de PRUEBAS), tabla de
  condiciones (gafas, barba, gorra, contraluz, IR), soak >=4 h (el último fue
  9,8 min), latencia movimiento->pantalla con camara lenta.
- 4.3: One Euro sobre landmarks antes del PnP (banco con `--landmarklog`),
  control de estabilidad en micro-movimientos, curvas asimetricas.
- 4.4: pivote de cabeza, offset de camara, calibracion neutral multipframe
  persistente y medir la distancia entre ojos en calibracion guiada (hoy 8,9 cm
  por defecto, `--eye-cm=`).
- 4.5: Quick Views guardadas con hotkey, recentrar mantener-soltar con overlay,
  verificacion contra OpenTrack real.
- 5.2: hotkeys asignables a volante/stick y medir los presets (exportar/importar
  de perfiles ya esta hecho, PR #23).
- 9: banco con verdad de referencia para pitch/roll PnP (ver PRUEBAS §16).
- 10: ROI con seguimiento para YuNet — **fases 1 y 2 hechas** (`--roi`, opt-in):
  ventana predictiva letterbox a la escala del frame (recorte al frame, respaldo
  global ante fallo/rancio/perdidos), coordenadas siempre globales; fase 2:
  predictores intercambiables (`--predictor=ema|alphabeta|kalman`, kalman por
  defecto en la ruta ROI), maquina de
  estados Searching/Acquiring/Tracking/Uncertain/Lost con reacquisition
  progresiva, margen adaptativo a velocidad/perdidas/escala y telemetria `est=`.
  Tests unitarios 152/152; A/B por replay `.skrec` (PRUEBAS §29-§30). La ruta
  sigue apagada por defecto: yaw/roll difieren ~3-4° de mediana frente a la
  ruta global. Pendiente: resolver esa diferencia, validación en vivo con
  sensor y palanca de CPU en la ruta de captura (PRUEBAS §30) (PR #40-#41).
- **FASE 1 del plan maestro (captura)**: auditoría completa de la ruta de
  captura (`docs/AUDITORIA_CAPTURA.md`) y correcciones justificadas: triple
  buffer con publicación atómica (cierra el tearing cuando el consumo se atrasa
  más de un frame y la carrera de cambio de modo RGB↔IR), la profundidad
  obsoleta o ausente ya no bloquea el tracking RGB (`depth=null` y Z por
  tamaño de cara; test nuevo que codifica el criterio), umbral de obsolescencia
  configurable (`--max-age-ms=`, defecto 500 ms), aviso de captura estancada y
  unificación de los comentarios obsoletos sobre `DepthEnabled` y la resolución
  de profundidad (PR #42). Verificación física posterior (PRUEBAS §32): el
  sensor vuelve tras reiniciar el PC (la cámara había quedado con el driver MS
  «Kinect for Windows»; re-enlazada a libusbK con Zadig), RGB+profundidad a
  30 fps con `prof=ok`, `--no-depth` en vivo sin bloquear el tracking y soak
  de 5 minutos sin fuga ni cortes; el anuncio de apertura ahora refleja el
  estado real de la profundidad.
- **FASE 2 del plan maestro (primera entrega)**: capa de asociación
  independiente de las candidatas de YuNet (`FaceAssociation.cs`): distancia al
  último centro conocido normalizada por el tamaño de referencia, consistencia
  de tamaño con la cara anterior y confianza de YuNet (columna 5, antes
  ignorada), con puertas duras de 260 px y de relación de áreas y respaldo a la
  caja mayor; auditoría completa de la ruta de tracking en
  `docs/AUDITORIA_TRACKING.md`; 6 tests nuevos (suite 158/158) y regresión por
  replay sin cambios en sesión de una cara (PR #44).
- **FASE 2 (T1+T2)**: el hint global pasa a `SpatialHint` (EMA de velocidad del
  centro recortada a ±60 px/eje que predice el siguiente frame y se reinicia en
  pérdida) y la puerta de distancia de la asociación es consciente de escala
  (`clamp(2.6 × tamaño de referencia, 260, 520)` px); 8 tests nuevos
  (suite 166/166) y regresión por replay sin cambios (PR #45).
- **FASE 3 (profundidad auxiliar)**: `DepthStats.cs` — mediana + MAD + razón
  de validez de la región facial; con validez < 0.10 la medida se descarta y
  la Z cae al respaldo existente; telemetría `dval=` (0.94 en sesión limpia,
  puerta inactiva donde la captura es buena); 5 tests nuevos (suite 171/171)
  (PR #46).
- **Recuperación USB y tormenta RGB↔IR**: `FreenectHost.Reopen()` con pausa de
  eventos y hilo único de eventos (antes: estancamiento perpetuo y caída nativa
  0xC0000005); reapertura automática cada 5 s mientras hay estancamiento
  (verificada en vivo: poses reanudan tras reconectar); sonda RGB periódica en
  modo IR para la vuelta cuando el IR ambiente no senala la luz visible
  (ibr 24-25 medido en LED); telemetría `br=`/`ibr=` (PR #47).
- **FASE 4 slice 1 (perfiles)**: `TrackingProfile.cs` — perfiles `precision`
  (defaults medidos) y `extended` (margen adaptativo amplio + global
  programada cada 30 frames) con flag `--profile=`; defaults preservados sin
  flag (regresión por replay idéntica); 7 tests nuevos (suite 178/178)
  (PR #49).
- **FASE 4 slice 2 (diagnóstico del rastreador)**: `LastGlobalReason` (motivo
  del último fallo: perdida, rancio, programada, tamaño…) y contadores de
  perdidos/requisiciones; telemetría `g=`/`m=`/`r=`/`gr=`; 4 tests nuevos
  (suite 182/182) (PR #50).
- **FASE 4 slice 3 (preview)**: overlay de diagnóstico en la vista de cámara
  (solo con cliente de preview): rectángulo de ROI, cruz del centro predicho y
  banda con estado/motivo/contadores; `LastRoi*` en el rastreador y
  `SIMTRACK_PREVIEW_SNAPSHOT_EVERY=1` para verificar el snapshot por frame
  (PR #51).
- **FASE 4 slice 4 (A/B físico)**: mediciones en vivo de `precision` vs
  `extended` con movimientos guiados: `extended` muestra global programada +
  recuperación tras pérdida sin falsas asociaciones; la diferencia bajo estrés
  queda pendiente de una corrida donde `precision` pierda el rastro (PR #52).
- **Riesgos 5-6 de captura**: timestamps nativos usados — `FrameLossDetector`
  por hueco (duplicados y jitter ignorados) y telemetría `df=`/`nl=` con el
  retraso del frame entregado en el reloj del sensor; periodo medido 66 ms
  (~15 fps por flujo con profundidad) (PR #53).
- 11: gate de reproyeccion automatico en la salida (hoy gate err>9 en el host y
  `MinQuality` en la app) con medicion antes/despues.
- Firma del instalador (SmartScreen) si se consigue certificado.

## Rescatado de los documentos retirados

Lo que sigue venía de `PROBLEMAS.md`, `INFORME.md` y `REFERENCIAS.md` y no
está en el historial de lectura rápida:

- **Near mode no existe en el Kinect de Xbox**: la bandera devuelve S_OK pero el
  flujo de profundidad deja de entregar fotogramas. No intentarlo; tampoco el
  esqueleto sentado del SDK.
- **UsbDk no funcionó** con libusb 1.0.30 (LIBUSB_ERROR_NOT_FOUND); la única vía
  es libusbK en «Xbox NUI Camera» (y Motor) con Zadig.
- **YuNet sobre infrarrojos devuelve 0 caras** (incluso con CLAHE): el modo IR
  usa Haar + LBF.
- **Los timestamps de libfreenect de vídeo y profundidad no son comparables**;
  el intento de triple buffer por timestamp se descartó. Hoy se usa la edad de
  cada flujo (descartar el par si difieren >80 ms); la sincronía por secuencia
  propia queda pendiente.
- **El modelo de AITrack (ONNX) es rechazado por OpenCV 4.9** con
  `Layer with requested id=-1 not found`; el YuNet oficial sí funciona.
- **El FaceTracker del SDK necesita esqueleto** y con libusbK no hay SDK; por eso
  se retiran las rutas IR/SDK (1.4).
- **Latencia**: captura→app ~6 ms (p95 ~7 ms) y la escritura en FreeTrack suma
  ≤4,5 ms (bucle a ~220 Hz). Movimiento→pantalla en juego **sin medir**; método
  en PRUEBAS.md.
- **Combinaciones sin medir**: gafas, barba, gorra, contraluz (tabla en
  PRUEBAS.md); el clip reflectante IR está sin implementar.
- **Idea de OPENCV/FaceTrackNoIR/KINECT2TIR ya aplicada**: curvas por eje,
  deadzone en la app, gate de reacquisición y perfiles por juego. Otras ideas
  (rotación por profundidad, modelo ONNX de landmarks) siguen en la lista 4.x.
- **Referencias externas**: opentrack, KINECT2TIR, FaceTrackNoIR, KerbTrack,
  head-tracking-rs y Linuxtrack; enlaces en README.

## P0 · seguridad y robustez

| # | Punto | Estado |
| --- | --- | --- |
| 21 | UDP 4247 en 0.0.0.0 sin autenticacion | **Hecho**: solo 127.0.0.1. Probado con `Get-NetUDPEndpoint`. |
| 22 | Poses no finitas/extremas | **Hecho**: validacion en receptores y `PoseFusion` (NaN se descarta, rangos se recortan) y clamp antes del `(float)` en `FreeTrackWriter`. |
| 23 | Unidades del tracker externo poco claras | **Hecho**: ajustes explicitos `ExternalPositionUnit` (m/cm) y `ExternalAngleUnit` (rad/deg) en PROBAR; probado 0.10 m / 0.70 m / 20 grados. |
| 40 | Clon limpio no compila | **Hecho**: `tools/Get-Deps.ps1` + pasos en README; freenect/libusb se compilan o copian (no redistribuibles). Sin SDK de Kinect. |
| 41 | Sin licencia | **Hecho**: `LICENSE` MIT + lista de terceros. |

## A1 · tracking y pose

| # | Punto | Estado |
| --- | --- | --- |
| 1 | Jitter | **Mejorado**: One Euro, CLAHE + validacion de malla, yaw 2D con centros promediados. Ruido crudo de yaw 4,97 -> 3,23 grados; salida ~0,7-0,9 grados en reposo. Objetivo 0,3 no alcanzable con este sensor sin retardo inaceptable (ver PRUEBAS.md). |
| 2 | Frecuencia de pose | **Hecho**: el host no reprocesa frames repetidos; log honesto ~30 poses/s (sensor RGB). La app escribe ~220 Hz con la ultima pose/prediccion. |
| 3 | Latencia | **Medida**: `Analyze-Poses.ps1` -> media 6,0 ms, p95 7,1 ms (captura->receptor); la app expone latencia en PROBAR. |
| 4 | Reacquisition sin gate | **Hecho**: gate de 3 detecciones tras perdida >300 ms. |
| 5 | Contraluz/luz pobre | **Mitigado**: CLAHE + validacion geometrica; sin probar todas las condiciones (gafas, gorra, piel). |
| 6 | Giros grandes | **Mitigado**: yaw 2D + validaciones; extremos sin probar a fondo. |
| 7 | Calibracion de ejes | **Hecho**: medianas y conmutacion solo con evidencia; ya no invierte a ciegas. |
| 8 | Focal fija 533 / distorsion | **Parcial**: focal configurable (`FocalPx`, `--focal=`, PROBAR); distorsion nula sin calibrar. |
| 9 | Tilt del motor | **Hecho**: compensacion `Rx(t)` de rotacion y posicion con el angulo real del motor. |
| 10 | Offset de camara | **Evaluado**: con el recentrado actual un offset constante se cancela; no aporta sin modelar la pantalla. |
| 11 | X/Y desde centro de caja | **Hecho**: centro de la malla (ojos+boca). |
| 12 | Y ruidoso / roll atenuado | **Revalidado** tras Euler ZYX y yaw 2D; sigue siendo el eje mas debil. |
| 13 | Z mezclando fuentes | **Mitigado**: sincronia + profundidad primaria con caida a tamano de cara; calidad en el paquete. |
| 14 | Profundidad cerca | **Mitigado**: gate de MAD/muestras y sincronia; sin otro sensor. |
| 15 | Sincronia RGB-profundidad | **Hecho**: no se mezclan si difieren >80 ms. |
| 16 | RGB/IR no simultaneos | **No abordado** (limitacion del sensor/driver). |
| 17 | YuNet en IR | **No abordado** (modelo RGB). |
| 18 | Rutas SDK legacy | **Hecho**: retiradas en la limpieza de host (1.4). |
| 19 | Modelo facial generico | **No abordado** (medidas personales). |
| 20 | Confianza por eje | **Hecho**: calidad global 0..1 + confianza por eje (paquete de 96 B); modula el suavizado por eje y se muestra en PROBAR. |

## A2 · red, proceso, logs

| # | Punto | Estado |
| --- | --- | --- |
| 24 | Secuencia UDP | **Hecho**: paquetes de 64/72/96 B con secuencia; el receptor descarta duplicados/fuera de orden. |
| 25 | Firewall demasiado abierto | **Hecho**: solo 4247 (4246/4248 son loopback). |
| 26 | Host no cierra bien | **Hecho**: `Shutdown` cierra freenect, control y preview. |
| 28 | Estado del watchdog | **Hecho**: recentrado automatico tras reiniciar el host. |
| 31 | CSV sin rotacion | **Hecho**: a 10 MB pasa a `poses.csv.old`. |
| 32 | Angulo del motor persistente | **Hecho**: `kinect_angle.txt` + lectura real del dispositivo. |
| 27 | Aviso USB 3.0 | **Hecho**: `prof=inestable` en el log y semaforo en DIAGNOSTICO. |

## A3/A4/A5 · NPClient, build, UX

| # | Punto | Estado |
| --- | --- | --- |
| 33 | Instalacion NPClient sin copia/desinstalacion | **Hecho**: copia previa del registro y boton RESTAURAR REGISTRO TRACKIR. |
| 34 | DLL como binarios | **Hecho**: fuente en `tools/NPClientShim` + job de CI que las compila (64 y 32 bits). |
| 37 | Sin CI | **Hecho**: `.github/workflows/build.yml` (app + shim). |
| 39 | Conflicto con OpenTrack | **Hecho**: aviso si `FT_SharedMem` ya existia. |
| 42 | Encoding roto | **Verificado**: todos los ficheros son UTF-8 valido (el mojibake era del visor). |
| 43 | Simtrack.Bluetooth vacio | **Hecho**: eliminado. |
| 44 | Version incoherente | **Hecho**: 1.3.0 en csproj (el instalador la lee). |
| 45 | Scripts mezclados | **Hecho**: scripts viejos y herramientas sueltas retirados en la limpieza. |
| 48 | Documentacion desincronizada | **Hecho**: README/PRUEBAS/CAMBIOS; INFORME/PROBLEMAS/REFERENCIAS retirados del arbol (historial). |
| 53 | Zadig manual | **Mejorado**: boton ZADIG en DIAGNOSTICO con guia. |
| 54 | Sin asistente de primer arranque | **Hecho**: asistente guiado de 5 pasos en el primer arranque y relanzable desde AJUSTES. |
| 55 | Diagnostico sin semaforos | **Hecho**: ventana DIAGNOSTICO. |
| 56 | Privacidad | **Hecho**: documentada en README. |
| 57 | Bandeja/autostart | **Hecho**: bandeja + inicio con Windows. |
| 36 | FreeTrack raw/camara | **Parcial**: la pose raw se escribe; CamWidth/Height sin cambiar. |
| 47 | LICENSE | **Hecho**. |
| 49 | Rendimiento | **Mejorado**: no se reprocesa el mismo frame; resto P2. |

## Integración con Amethyst/K2VR (2026-12-17)

Amethyst (K2VR, antes KinectToVR) es una plataforma modular de tracking de
cuerpo completo para VR (Kinect v2/360, PSMoveService, owoTrack) con plugins
C# y salida SteamVR/OSC; Simtrack.Bridge cubre otro hueco (cabeza 6DOF para
simracing con Kinect v1 -> FreeTrack/TrackIR). Son complementarios.

- Nuevo `amethyst/plugin_SimtrackBridge`: servicio (`IServiceEndpoint`) de
  Amethyst que reenvia la cabeza que calcula Amethyst al tracker externo de
  Simtrack.Bridge por UDP 4247 en formato OpenTrack (6 doubles LE, m y rad;
  Z negada por la convencion OpenVR). Compila contra
  `Amethyst.Plugins.Contract` 1.3.0 (net8.0 x64); job `amethyst-plugin` en
  build.yml sube el DLL como artefacto.
- README con instrucciones de instalacion y formato; seccion "Amethyst / K2VR"
  en el README principal; PRUEBAS §28.
- Pendiente de prueba en vivo: requiere Amethyst + Kinect v2/360 u owoTrack
  (en el PC de desarrollo solo hay Kinect v1, que Amethyst no usa).

## Exploratorio (B) no abordado

- ROI con seguimiento entre detecciones: **fase 1 implementada** (`--roi`,
  punto 10 de la lista; PRUEBAS §29); la app ya extrapola con la prediccion.
- Detector facial para infrarrojos y pose por profundidad (ICP/Procrustes).
- Replay offline de recordings, banco de metricas con datos etiquetados,
  modelos ONNX de pose, graficos de ejes por perfil, plantillas de issues/PR.
- Medidas personales del modelo facial.

Estos puntos no afectan a lo que ya funciona y necesitan datos/entrenamiento
adicionales; quedan documentados como siguientes pasos.
