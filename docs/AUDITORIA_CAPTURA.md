# Auditoría de captura (FASE 1 del plan maestro)

Fecha: 2026-12-17. Alcance: la ruta de captura del host (`FreenectHost.cs`,
`SessionRecording.cs` — grabación/reproducción `.skrec` — y el consumo que hace
`KinectHost.cs`). Formato por hallazgo según `docs/AUDITORIA_CAPTURA.md` §13.2
del plan maestro: problema confirmado / riesgo / hipótesis / recomendación /
cambio implementado / resultado de pruebas.

## 0. Inspección inicial (protocolo 0.2)

- Rama `master` en `88a919f` (merge PR #41), árbol limpio, sin trabajo sin
  publicar. CI de master verde (5 jobs).
- Compilación: host con csc C#5 (`Build-Kinect.ps1`) y tests con Roslyn
  (`Simtrack.Tests.csproj`, net10.0). Ambas en verde antes y después de los
  cambios de esta auditoría.
- Tests: suite de 151 comprobaciones en verde antes de los cambios; 152 después
  (se añade un test de captura, ver §6).
- Dependencias nativas: `freenect.dll` (libfreenect + libusbK), OpenCV para
  SharpDX-free `cv2`-equivalente vía P/Invoke en el host. Sin cambios aquí.
- Interfases relevantes: `IKinectSource` (captura↔host), protocolo UDP de
  salida (intachable), `.skrec` (formato SKREC01, documentado en
  `SessionRecording.cs`).

## 1. Diagrama del pipeline de captura (estado actual)

```
 Kinect v1 (USB)
      │  libfreenect (freenect.dll, driver libusbK)
      ▼
 freenect_process_events  (hilo "freenect-events", FreenectHost.Loop)
      │  callbacks OnVideo / OnDepth (subprocess events del mismo hilo)
      ▼
 doble→TRIPLE buffer por flujo (slots inmutables tras publicar)
      │  Volatile.Write(_videoPublished / _depthPublished)
      ▼
 IKinectSource.TryGetFrames  (hilo del host; Gate brevemente)
      │  video + depth (depth opcional: null si falta o >MaxAgeMs)
      ▼
 KinectHost loop
      │  salto de frame repetido (VideoFrameCount)
      │  depthSkewMs = |DepthAgeMs − VideoAgeMs| (puerta ≤80 ms más abajo)
      ▼
 YUV→BGR → CLAHE → YuNet → LBF → PnP → filtros → UDP 250 Hz
```

Grabación (`.skrec`): el recorder copia los buffers que consume el bucle y los
escribe con el dt entre eventos; el replayer (`SessionReplayer`) los entrega con
el mismo ritmo implementando la misma interfaz `IKinectSource`.

## 2. Doble buffering (1.1) — ANÁLISIS

**Antes**: dos slots por flujo (`_video[2]`, `_depth[2]`). El callback de
captura escribía en `_video[_videoWrite]` y publicaba con
`_videoRead = slot; _videoWrite = 1 − slot` bajo `Gate`. El consumidor tomaba
la referencia `_video[_videoRead]` bajo `Gate` y la retenía mientras
procesaba (~30-60 ms/frame con todo el pipeline).

**Carrera demostrable por inspección (tearing)**: con dos slots, el productor
vuelve a escribir el slot `R` que el consumidor aún está leyendo en cuanto
completa dos frames. Si el consumo tarda más de un periodo de frame (33 ms a
30 fps — el host lo supera bajo carga), el consumidor lee un frame a medio
escribir: mitad viejo, mitad nuevo. No hace falta hipotetizar: la secuencia de
locks lo permite.

**Cambio implementado**: tres slots por flujo (`SlotCount = 3`) con publicación
atómica del slot completo:

- El callback toma la referencia del slot bajo `Gate`, **copia fuera del lock**
  (el lock no se prolonga en el callback), y publica
  `Volatile.Write(ref _videoPublished, slot)` solo si el slot sigue vigente
  (`_video[slot] == target`), lo que además cierra la carrera de cambio de modo
  (§3).
- El consumidor lee el slot publicado; un slot publicado es inmutable hasta que
  el productor lo reutilice tres frames después.
- El rasgado solo aparece si el consumidor se atrasa más de dos frames
  completos (~66-100 ms); con el pipeline actual (~30-60 ms) es raro pero no
  imposible. Una solución total (copia en consumo o secuencia-lock) añade copias
  o complejidad que las mediciones no justifican todavía (pendiente de
  reevaluar en FASE 11 si el profiling muestra artefactos).

**Copias**: ninguna añadida. Los buffers se reutilizan; el coste extra es una
allocación adicional por flujo (921 KB vídeo + 614 KB profundidad).

## 3. Concurrencia (1.1/1.2) — ANÁLISIS

- **Callback vs. consumidor**: resuelto por el esquema de la §2 (slot publicado
  inmutable; `Gate` solo para reasignación y publicación).
- **Cambio de modo RGB↔IR en caliente** (`SetIrMode` desde el hilo del host
  mientras el hilo de eventos puede seguir entregando frames): antes,
  `ApplyVideoMode` reasignaba `_video[0/1]` bajo `Gate` pero el callback leía
  `_video[slot]` y `_videoWrite` sin lock; un frame en vuelo podía copiarse en
  el buffer viejo con la longitud del nuevo (RGB 921 600 B vs IR 624 640 B).
  **Cambio implementado**: el callback verifica `_video[slot] == target` bajo
  `Gate` antes de publicar; si el modo cambió durante la copia, el frame no se
  publica (es del modo anterior).
- **`_videoWrite` sin lock en el callback**: aceptable — un solo productor
  (el hilo de eventos); `ApplyVideoMode` lo resetea bajo `Gate` y la verificación
  de vigencia cubre la ventana.
- **`WaitForFrames`**: ahora se beneficia del desacople de profundidad (§4):
  el arranque no depende de que la profundidad llegue.

## 4. Profundidad: obsolescencia y bloqueo del RGB (1.4/1.5) — HALLAZGO CONFIRMADO

**Problema confirmado**: `TryGetFrames` devolvía `false` cuando
`DepthEnabled` y la profundidad tenía >500 ms (o nunca llegaba), **aunque el
vídeo estuviera fresco**. Con un fallo del stream de profundidad (glitch USB,
"Invalid magic" histórico), todo el tracking RGB se congelaba en silencio: el
bucle del host hacía `sleep(3)` para siempre. Contra el criterio de aceptación
de la FASE 1: «la pérdida de profundidad no bloquea el tracking RGB».

**Cambio implementado** (en `FreenectHost.TryGetFrames` y
`SessionReplayer.TryGetFrames`): la profundidad es opcional en la entrega — si
falta o está vieja se devuelve el vídeo con `depth = null`. El host ya
manejaba `depth == null` correctamente (`depthAvailable = false` → Z por
tamaño de cara; en modo IR, aviso y ruta `TryEstimateGrayPlain`), así que el
cambio es mínimo y aislado.

**Además**: el umbral de obsolescencia deja de ser un 500 hardcoded:
`FreenectHost.MaxAgeMs` (público, defecto 500 ms) configurable con
`--max-age-ms=` en el host; el replayer usa el mismo valor (fuente única).

**Test nuevo** (codifica el criterio): sesión `.skrec` con cabecera de
profundidad activada pero sin eventos de profundidad → el replayer entrega los
3 frames de vídeo con `depth = null` y llega a EOF (antes: `false` en bucle).
Resultado: OK (`deliveries=3, depthNull=True, eof=True`).

## 5. Timestamps (1.3) — ANÁLISIS

- El parámetro `timestamp` nativo de libfreenect en los callbacks
  (`OnVideo`/`OnDepth`) **se ignora**: la antigüedad que mide el sistema es la
  de **llegada al proceso** (`DateTime.UtcNow` en el callback), no la de
  captura en el dispositivo.
- Conceptos hoy mezclados: «timestamp de captura» y «tiempo de llegada» son la
  misma magnitud. La diferencia RGB↔profundidad se mide como diferencia de
  antigüedades de llegada (`depthSkewMs`, puerta ≤80 ms más abajo en el host).
- **Riesgo (no confirmado)**: sin el timestamp nativo no puede afirmarse que
  RGB y profundidad sean del mismo instante; la puerta de 80 ms acota el error
  pero no lo elimina. El reloj de libfreenect (ms desde un epoch no documentado
  en esta API) permitiría estimar la diferencia real de captura, pero su
  semántica exacta no se puede verificar sin sensor: **no se implementa**
  (regla del plan: no inventar sincronización perfecta). Queda como hipótesis
  para validar en vivo (FASE 10.6).
- En `.skrec` los eventos llevan dt relativo de entrega; el replayer marca la
  antigüedad con `DateTime.UtcNow` en la entrega — misma semántica que el
  sensor vivo, coherente para A/B.

## 6. Contradicciones encontradas (1.6) — CONFIRMADAS Y UNIFICADAS

1. **`DepthEnabled`**: los comentarios de `FreenectHost` decían «desactivado
   por defecto» y «320×240 … es el que se pide por defecto», pero el campo es
   `= true` y se pide `freenect_find_depth_mode(1, 5)` = 640×480. El README
   confirma que la profundidad activa es el comportamiento actual (Z por
   profundidad, sesiones de referencia con profundidad). **Resolución**: el
   código y el README son la verdad; los comentarios estaban obsoletos. Se
   reescriben: profundidad activada por defecto a 640×480, historia del USB
   (saturación con el driver antiguo, estable con libusbK) y escape
   `--no-depth`.
2. **Comentario de `CentralDepthMm`** (KinectHost): decía que 320×240 «es el
   que se pide por defecto»; la rama de 320×240 es defensiva. Corregido.
3. **Comentario del test de roundtrip `.skrec`**: describía el bloqueo por
   profundidad vieja como comportamiento esperado; actualizado a la semántica
   nueva (depth opcional).

## 7. Frames obsoletos, repetición y congelación (1.4)

- **Obsoletos**: puerta de antigüedad (antes 500 ms hardcoded; ahora
  `MaxAgeMs` configurable) en ambos `TryGetFrames`.
- **Repetición**: el bucle del host ya salta frames con `VideoFrameCount`
  (no reprocesa el mismo frame de vídeo). Correcto, sin cambios.
- **Congelación**: antes, `TryGetFrames` fallando en bucle era silencioso para
  siempre. **Cambio implementado**: aviso «Captura estancada: sin frames
  nuevos desde hace N ms» tras 5 s de fallo continuado, repetido cada 10 s
  (en el bucle del host; no interfiere con el replay, que termina en EOF).
- **Pérdida de frames / secuencia**: sin números de secuencia del sensor (el
  timestamp nativo se ignora, §5). Riesgo registrado; la detección de huecos
  exige el timestamp nativo (validar en vivo).
- **Recuperación tras interrupción**: `FreenectHost` no reintentca la apertura
  del dispositivo si `freenect_process_events` devuelve <0 (solo `sleep(5)`).
  Riesgo registrado (requiere sensor para reproducir); candidato de FASE 1
  cuando el Kinect v1 vuelva a estar disponible.

## 8. Telemetría de captura (1.7) — estado y huecos

Presentes: FPS, `age50/age95` (antigüedad al procesar), `prof=ok|inestable`
(calidad de profundidad: MAD y muestras), `depthSkewMs` (diff de antigüedades,
puerta 80 ms), contadores de frames, rechazos por causa.

Huecos (pendientes, no implementados en esta auditoría por falta de evidencia
de que haga falta ya): FPS de profundidad por separado, frames descartados por
obsolescencia (contador), tiempo de callback, reconexiones. El contador de
descartes por obsolescencia es el de mayor valor diagnóstico y cabe en un
PR futuro pequeño.

## 9. Pruebas de estrés (1.8) — estado

- Replay largo (sesión de referencia 9 741 frames ≈ 5,5 min) usado repeatedly
  en las fases 1-2 de ROI sin regresiones; bajo saturación de CPU solo fallan
  tests de timing del protocolo `kinect:` (documentado en PRUEBAS §30).
- **Pendiente físico**: 30/60 min de captura continua, interrupción de
  captura, pérdida de profundidad y reanudación — requieren el sensor
  (FASE 10.6). El desacople de profundidad (§4) hace que la prueba crítica
  («profundidad muerta no congela el RGB») sea ahora teóricamente sólida y
  además codificada en test; falta confirmarla en vivo.

## 10. Problemas confirmados, riesgos e hipótesis (resumen)

| # | Tipo | Descripción | Estado |
| --- | --- | --- | --- |
| 1 | Confirmado | Tearing con doble buffer si el consumo > 1 periodo de frame | Corregido (3 slots + publicación atómica) |
| 2 | Confirmado | Profundidad obsoleta bloqueaba todo el tracking RGB | Corregido (depth opcional en entrega) + test |
| 3 | Confirmado | Carrera de cambio de modo RGB↔IR (buffer viejo con longitud nueva) | Corregido (verificación de vigencia bajo lock) |
| 4 | Confirmado | Comentarios obsoletos sobre `DepthEnabled` y resolución de profundidad | Unificados con código/README |
| 5 | Riesgo | Timestamp nativo ignorado: antigüedad = llegada, no captura | Cerrado (PR #53): `nl=` publica el retraso del frame entregado respecto al último capturado en ms del reloj nativo; `nl=0` estable en vivo |
| 6 | Riesgo | Sin detección de pérdida de frames (sin secuencia) | Cerrado (PR #53): `FrameLossDetector` por hueco en el timestamp nativo; `df=` estable en vivo; duplicados y jitter ignorados |
| 7 | Riesgo | Sin reintentos de recuperación del dispositivo | Corregido (PR #47: `Reopen` cada 5 s durante el estancamiento; verificado en vivo) |
| 8 | Hipótesis | El tearing residual (consumidor > 2 frames) es raro pero posible | Reevaluar en FASE 11 con profiling |

## 11. Tests que faltan

- Estrés de buffers con carga (productor/consumidor simultáneos) — requiere
  sensor o un `IKinectSource` sintético de alta tasa.
- Cambio de modo RGB↔IR bajo carga (tormenta de `SetIrMode`).
- Pérdida y reanudación de profundidad en vivo.
- Captura 30/60 min (deriva de memoria, GC, calentamiento).

## 12. Orden de implementación seguido

1. Triple buffer + publicación atómica + guardas de cambio de modo
   (`FreenectHost.cs`).
2. Desacople de profundidad en `FreenectHost.TryGetFrames` y
   `SessionReplayer.TryGetFrames`; `MaxAgeMs` configurable + `--max-age-ms=`.
3. Aviso de captura estancada en el bucle del host.
4. Unificación de comentarios (DepthEnabled, CentralDepthMm, test roundtrip).
5. Test nuevo de profundidad ausente; `FreenectHost.cs` añadido al csproj de
   tests (antes solo se compilaba con csc para el host).
6. Verificación: host csc en verde, suite 152/152 en verde.

Pendiente de FASE 1 (cuando haya sensor): §7 recuperación, §8 contador de
descartes, §9 pruebas físicas.

## 13. Actualización post-reinicio del PC (2026-12-17): sensor verificado

Tras reiniciar el PC, la cámara del Kinect apareció enlazada al driver
Microsoft «Kinect for Windows Camera» (`KinectCamera`, INF oem51-oem55) en vez
de libusbK: `freenect_open_device` fallaba con `LIBUSB_ERROR_NOT_SUPPORTED`
(-12) aunque libusb enumeraba 1 dispositivo. Se reinstaló el driver con Zadig
2.9 (libusbK, INF oem49 ya presente en el almacén) y el sensor quedó operativo:

- RGB 640×480 a 30 fps con profundidad `prof=ok`, poses fluyendo y tilt real
  del motor (-26°). PRUEBAS §32.
- `--no-depth` en vivo: 30/30 poses con Z por tamaño de cara — el criterio
  «la pérdida de profundidad no bloquea el tracking RGB» verificado en el
  hardware, no solo en replay.
- Soak de 5 minutos: memoria 101,5 → 103,8 MB sin fuga, handles y hilos
  estables, sin cortes ni avisos de estancamiento.

Nota operativa: una actualización de Windows o una reenumulación del USB puede
devolver la cámara al driver MS; la recuperación es re-enlazar con Zadig
(libusbK). Las pruebas físicas que siguen pendientes (interrupción/reanudación
del USB, tormenta RGB↔IR, 30-60 min) quedan registradas en §9-§10 y en
PRUEBAS §32.

## 14. Interrupción y reanudación del USB: hueco confirmado y cerrado (PR #47)

Prueba física (usuario desenchufa y reconecta el cable, ~5 s):

- **Antes (hueco confirmado)**: el host sobrevivía a la desconexión (avisos
  «Captura estancada» a 5/15/25 s) pero tras reconectar **no llegaban frames
  nunca**: libfreenect no resucita un dispositivo retirado y no había reapertura.
  Con la primera reapertura intentada, el proceso además **moría en nativo**
  (0xC0000005): el hilo de eventos llamaba a `freenect_process_events` con el
  ctx ya liberado (carrera con `Reopen`).
- **Después (cerrado)**: `FreenectHost.Reopen()` (close + shutdown + init +
  open + configuración), pausa de eventos durante la reapertura y un único
  hilo de eventos. El host reintenta cada 5 s mientras esté estancado.
  Medido: tras reconectar, el intento 3 (~13 s) ve `dispositivos=1`, reabre y
  las poses reanudan (28-31/s, `prof=ok`, `dval=0.74`) sin reiniciar el proceso.

## 15. Tormenta RGB↔IR: conmutación bidireccional verificada (PR #47)

Prueba física (tapar la lente RGB ~5-10 s y destapar):

- Entrada a IR: con la lente tapada el brillo medio cae a `br=2-4` (< 18) y a
  los 1,5 s conmuta («Fusion: poca luz»); el tracking sigue en IR
  (poses 30-31/s, `prof=ok`).
- Vuelta a RGB: con la lente destapada el host volvió a RGB en vivo
  («Fusion: hay luz de nuevo»). Pero el umbral `ir > 70` es dependiente del
  ambiente: se midieron `ibr=24-25` (habitación LED, luces encendidas y
  apagadas: el IR ambiente no reacciona a la luz visible) y `ibr=104` en otra
  ejecución. En una habitación LED sin iluminación IR el umbral no llega y el
  host se quedaría en IR.
- **Sonda RGB** como red de seguridad: en modo IR, cada 20 s se conmuta a RGB
  un instante, se lee un frame estabilizado (250 ms tras el primer frame: el
  primero viene a negro por exposición, medido `br=1` en habitación iluminada)
  y se vuelve a IR; dos sondas consecutivas con `br > 18` devuelven a RGB.
  Telemetría `br=`/`ibr=` para poder auditar estos valores sin repetir pruebas.

Pendiente de verdad: capturas de 30-60 min y timestamps nativos (§9-§10).

## 16. Riesgos 5-6: timestamps nativos y pérdida de frames (PR #53)

El callback de libfreenect ya traía un timestamp nativo que el host ignoraba.
Hecho (FreenectHost + `FrameLossDetector.cs`):

- Unidad medida: 1/30 de microsegundo (delta de 1 000 143 unidades por frame;
  se convierte a ms dividiendo por 30000).
- Periodo medido callback a callback: **~15 fps por flujo con la profundidad
  activada** (deltas 66-67 ms). El `fps=` del host no sirve como referencia: el
  bucle consume el último slot publicado. El detector usa 66 ms; si un flujo
  llegara a 30 fps subcontaría pérdidas simples (limitación documentada).
- `FrameLossDetector`: hueco ≤1,5 periodos = jitter; patrón «hueco 0 seguido de
  2 periodos» = entrega duplicada del mismo frame (medido en vivo) y se ignora;
  el resto cuenta como frames perdidos, acumulado.
- Telemetría `df=` (perdidos, video+profundidad) y `nl=` (retraso del frame
  entregado respecto al último capturado, ms del reloj nativo). El parser
  `HostTelemetry` los expone (`DroppedFrames`/`NativeLagMs`).

Verificación en vivo (PRUEBAS 41): `df=` estable (28, del estancamiento de
arranque) y `nl=0` en ventanas consecutivas; suite 190/190 con 8 tests nuevos
(cadencia, jitter, huecos, duplicados, cuenta hacia atrás).
