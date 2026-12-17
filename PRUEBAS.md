# Tabla de pruebas y mediciones

Estado de las pruebas de calidad (P2 del informe). Rellena la tabla en cada
condición y guarda los CSV si quieres comparar versiones.

## 0. Error absoluto en el banco Biwi (Paso 1)

Objetivo: medir el error ABSOLUTO del pipeline (no el ruido relativo de la
sección 1) contra ground truth, para tener una línea base reproducible antes
de tocar la geometría (Pasos 3-7 del plan).

- Herramienta: `tools/BiwiEval/BiwiEval.cs` (se compila con
  `tools/Build-BiwiEval.ps1`, net48/csc junto a `RgbHeadPose.cs` sin
  modificarlo) y `tools/Get-Biwi.ps1` para descargar/verificar el banco.
- Método: pipeline real (YuNet + LBF 68 + solvePnP, fórmulas de salida de
  producción) sobre los frames RGB de las 24 secuencias; los ángulos GT se
  extraen con las mismas fórmulas Euler ZYX que el pipeline. Por eje: MAE,
  sesgo firmado y RMSE; % de detección por secuencia y global. CSV por frame
  con `--out` (datos crudos guardados).
- Rollback documentado: `--gt-mode cam2head` invierte la rotación GT si el
  baseline revelara una inversión de convención (sin sustitución silenciosa).
  También se registra el yaw del PnP (`LastPnpYawDeg`) como diagnóstico para
  el Paso 3.
- Reproduce:
  1. `powershell -File tools/Get-Deps.ps1`
  2. `powershell -File tools/Get-Biwi.ps1` (o `-Source <archivo>` si se recibe por email)
  3. `powershell -File tools/Build-BiwiEval.ps1`
  4. `.\Simtrack.Kinect\bin\BiwiEval.exe biwi\hpdb --out biwi_eval.csv`

Estado de los datos (14-12-2026): el enlace original
`https://data.vision.ee.ethz.ch/cvl/gfanelli/kinect_head_pose_db.tgz`
devuelve **403** ("Server unable to read htaccess file"). Verificación
exhaustiva de espejos el 14-12-2026, todos sin datos: la página de
datasets de ETH (icu.ee.ethz.ch/research/datsets.html) da 404; la
búsqueda de repos `kinect_head_pose_db` en GitHub da 0 resultados (el
repo shanjiankanhai/BIWI_Matlab, que sí existe, solo contiene código
MATLAB, 8 MB, de 2020); en HuggingFace la cuenta oficial ETHZurich
(ETHZurich/biwi_kinect_head_pose) y unas 13 copias más solo incluyen el
script de carga (0,8 MB en uso; los 6 GB serían los que el script
descargaría de la URL muerta); Wayback Machine no tiene ninguna
instantánea del .tgz; fast.ai y Kaggle eliminaron sus copias.
Licencia: uso no comercial para investigación/educación, sin
redistribución (por eso `biwi/` está en .gitignore y solo hay un script
de descarga). Se ha pedido acceso por email al autor principal
(gabriele.fanelli@gmail.com, punto de contacto oficial de la ficha HF).
Referencia de integridad de la copia que distribuyó fast.ai:
452.316.199 bytes, md5 `00f4ccf66e8cba184bc292fdc08fb237`.

Formato del banco, confirmado con tres fuentes independientes (script HF
recuperado de su historial de git, README del dataset y repo
BIWI_Matlab): `hpdb/01..24/` contiene `frame_*.png` (RGB 640×480),
`frame_*.bin` (profundidad, RLE de enteros con signo de 16 bits),
`frame_*_pose.txt` (líneas 0-2: matriz de rotación 3×3; línea 4: centro
en mm) y `rgb.cal`/`depth.cal` (9 flotantes, 3×3 en orden de filas); a
nivel de `hpdb/` hay plantillas de cabeza `01.obj..21.obj`. Las
intrínsecas de muestra del README coinciden con las del fixture de
prueba del evaluador (RGB fx=fy=517,679, cx=320,0, cy=240,5). Rango de
poses: ±75° de yaw y ±60° de pitch. Segundo canal de GT anotado para el
Paso 2 (disciplina de datos): `db_annotations/01..24/*.bin`, 6
flotantes (x,y,z + pitch,yaw,roll en grados) con composición
R = Rz(roll)·Ry(yaw)·Rx(pitch) — exactamente la que invierte
`ExtractEuler` del evaluador (verificado algebraicamente contra
yrp2rot.m); falta confirmar si viene en el mismo .tgz. Cita oficial del
dataset (verificada en Crossref): Fanelli, Dantone, Gall, Fossati y Van
Gool, "Random Forests for Real Time 3D Face Analysis", IJCV
101(3):437-458, 2013, DOI 10.1007/s11263-012-0549-0.

Baseline (pendiente de datos — la tabla se rellena al ejecutar el evaluador):

| Eje | MAE | Sesgo | RMSE | Detección |
| --- | --- | --- | --- | --- |
| yaw 2D (salida) | | | | |
| pitch (salida) | | | | |
| roll (salida) | | | | |
| yaw PnP (diagnóstico Paso 3) | | | | — |

## 1. Temblor con la cabeza quieta (objetivo < 0,3°)

Medición actual (14-12-2026):

| Medida | Yaw | Pitch | Roll |
| --- | --- | --- | --- |
| Ruido crudo de alta frecuencia (σ, host antes del filtro, 45 s) | **4,97°** | 2,39° | 1,91° |
| Ruido crudo tras promediar centros de la malla | **3,23°** | 2,90° | 2,27° |
| Salida del host (One Euro 0,5 Hz), ventanas tranquilas | ~0,9° | ~0,9° | ~0,7° |

- El yaw crudo baja ~35 % al promediar los centros de ojos/boca/nariz
  (`RgbHeadPose`). Pitch/roll no se tocaron; su variación entre sesiones es
  ruido de la propia medición (la cabeza no está quieta del todo).
- El objetivo de 0,3° **no se alcanza** con este sensor: el yaw de la malla
  tiene ~3° de ruido a 30 fps y la fórmula 2D lo amplifica; conseguir 0,3° solo
  con filtro exige ~0,04 Hz (≈4 s de retardo). Alternativas reales: IMU,
  detector con más resolución, o aceptar ~0,7-0,9° con el filtro actual.
- Para medir el ruido crudo: `Simtrack.KinectHost.exe --freenect --rawlog=crudo.csv`
  y `powershell -File tools/RawNoise.ps1` (ver más abajo).

## 2. Condiciones (rellenar)

Con **LogCsv** activo, 15 s por condición, y `tools/Analyze-Poses.ps1`:

| Condición | Detección (%) | Calidad media | sd yaw | sd pitch | sd roll | Notas |
| --- | --- | --- | --- | --- | --- | --- |
| Normal, luz de día | | | | | | |
| Gafas | | | | | | |
| Gafas + reflejo | | | | | | |
| Barba | | | | | | |
| Gafas + Barba | 75,6 | 0,185 | 1,44 | 2,21 | 1,38 | Sesion 15-12-2026, tramo quieto de 7 s (no 15); saturacion de yaw en extremos, ver seccion 19 |
| Gorra | | | | | | |
| Contraluz (ventana detrás) | | | | | | |
| Luz baja (modo IR) | | | | | | |
| Clip reflectante IR | — | — | — | — | — | No implementado (ver CAMBIOS.md) |

## 3. Latencia

- **Captura → app**: visible en PROBAR ("latencia NN ms"); medido ~6 ms de
  media, p95 ~7 ms (paquete host → recepción en la app).
- **Captura → escritura en FT_SharedMem**: la salida de la app va a ~220 Hz;
  añade como máximo el periodo de 4,5 ms del bucle de escritura.
- **Movimiento → pantalla en el juego**: NO medido. Requiere cámara lenta
  externa (móvil a 120/240 fps): grabar la cabeza y la pantalla a la vez,
  mover la cabeza de golpe y contar los frames entre el primer cambio en la
  cabeza y el primer cambio en la vista del juego. Anotar el resultado y el
  juego/configuración (resolución, VSync).

## 4. Telemetría y banco de regresión (4.1)

**Telemetría por etapas.** El host envía cada segundo un datagrama por UDP
**4251** (loopback) con: `fps`, `poses`, `acc`, rechazos por motivo (`noface`,
`err`, `gate`, `range`, `spike`), y p50/p95 de `det` (YuNet/Haar), `lbf`, `pnp`,
`filtro` (host) y `age` (captura→envío). La misma línea se añade a `kinect.log`
y la app la enseña en **PROBAR** (host + métricas propias: poses/s recibidas,
filtro de la app y Hz de salida).

Medición del host (14-12-2026, 45 s, RGB):

| Etapa | p50 | p95 |
| --- | --- | --- |
| fps reales | 30-31 | — |
| YuNet | ~4,2 ms | ~5,7 ms |
| LBF | ~2,1 ms | ~2,6 ms |
| solvePnP | ~1,0 ms | ~1,4 ms |
| filtro del host (One Euro+EMA) | ~0,001 ms | ~0,001 ms |
| edad captura → envío | ~8,5 ms | ~10 ms |
| rechazos típicos | `err` 3-5/s, `gate`/`spike` 0-2/s | — |

**CSV de poses.** Con `LogCsv: true`, `poses.csv` mantiene las 10 columnas de
siempre (pose cruda recibida + latencia) y añade:
`fused_x/y/z/yaw/pitch/roll` (salida de `PoseFusion`) y
`emitted_x/y/z/yaw/pitch/roll` (última pose escrita en FreeTrack), en paralelo.

**Banco de regresión (sin Kinect).** Replaya poses grabadas por `PoseFusion`
sin tocar el sensor:

```
dotnet run --project Simtrack.Replay -- <rawlog|poses.csv> [--settings simtrack.settings.json] [--out salida.csv]
```

- `rawlog` (`Simtrack.KinectHost.exe --rawlog=crudo.csv`): `ms;yaw;pitch;roll;calidad;ancho_cara`.
- `poses.csv`: filas `kinect`/`external` (pose cruda).
- Saca media, sd, salto medio/p95/max de la salida por eje tras 2 s de
  calentamiento; con `--settings` compara ajustes (suavizado, curvas, deadzone,
  predicción) y con `--out` deja la salida para `Analyze-Poses.ps1`.

Ejemplo (rawlog de 42 s, ajustes por defecto): yaw sd 6,94°, salto p95 4,71°;
pitch sd 8,45°, p95 4,37°; roll sd 6,47°, p95 3,22° (incluye movimiento de la
cabeza durante la grabación).

## 5. PnP actual vs PnP ponderado (4.2)

- `--rawlog` ahora escribe 12 columnas: las 6 de siempre (`ms;yaw2D;pitch;roll;calidad;ancho`)
  + `pnpYaw;altYaw;altPitch;altRoll;err;altErr`. El yaw 2D queda como voto de
  contraste frente al del PnP.
- `--alt-pnp` calcula en paralelo un **PnP ponderado** (nariz y esquinas de ojos
  duplicadas 3x; boca y barbilla 1x) con warm-start desde el PnP actual.
  `--pnp=weighted` sustituiría pitch/roll por el alternativo (yaw sigue 2D).
- `--landmarklog=file.csv`: grabación por frame de los **68 puntos** (ms;ok;faceX;faceY;faceW;faceH;x0;y0;...;x67;y67)
  para probar PnP offline.
- `tools/Compare-Pnp.ps1` lee un rawlog de 12 columnas y saca ruido de alta
  frecuencia de cada estimador y su diferencia.

Medición (14-12-2026, 1280 muestras, 45 s, RGB, cabeza en movimiento):

| Estimador | Ruido HF yaw | Ruido HF pitch | Ruido HF roll |
| --- | --- | --- | --- |
| yaw 2D | **3,02°** | — | — |
| PnP actual (6 puntos) | 4,17° | **1,68°** | **1,66°** |
| PnP ponderado (3x nariz/ojos) | 8,61° | 2,06° | 2,21° |

Error de reproyección medio: **5,25 px** (actual) vs **5,55 px** (ponderado).
Diferencia media yaw 2D↔PnP: 25,96° (el sesgo conocido del PnP con este modelo).

**Conclusión:** el PnP ponderado **no mejora** ninguna magnitud; la salida se
queda como estaba (**yaw 2D + PnP de 6 puntos**). Se mantiene el gate de
reproyección (el host descarta err > 9 px) y se añade **reinicio frío** del
warm-start tras >300 ms sin detección (evita reenganchar desde una rama vieja).
`--pnp=weighted` queda como opción experimental para repetir la prueba en las
demás condiciones de la tabla de PRUEBAS.

## 6. Filtro rotacional: Euler vs cuaterniones (4.3)

- El host filtra la rotacion con One Euro en Euler por eje (beta 0,06 en grados/s)
  y, en paralelo, con un filtro adaptativo sobre **cuaterniones** (slerp con corte
  One Euro; velocidad angular total en grados/s suavizada con dCutoff 1 Hz y beta
  0,012). El rawlog (18 columnas) guarda las dos salidas: 12-14 Euler, 15-17
  cuaterniones. `--rotfilter=euler` vuelve al filtro anterior.
- `tools/Compare-Filters.ps1` lee ese rawlog y saca ruido de alta frecuencia,
  salto medio y diferencia entre ambos.

Medicion (1245 muestras, 45 s, RGB; correlacion con la senal cruda, lag 0):

| Eje | Ruido crudo | Euler | Cuaterniones | Corr. Euler | Corr. cuat. |
| --- | --- | --- | --- | --- | --- |
| yaw | 3,65° | **0,96°** | 0,99° | 0,817 | **0,852** |
| pitch | 2,14° | **0,61°** | 0,64° | 0,867 | **0,896** |
| roll | 2,17° | 0,75° | **0,73°** | 0,947 | **0,952** |

Ruido equivalente y correlacion (respuesta) igual o algo mejor con cuaterniones en
los tres ejes, y ademas interpola la rotacion completa (sin acoplo de ejes en
giros combinados). **Se elige cuaterniones por defecto**; `--rotfilter=euler`
mantiene el anterior. Tests: ida/vuelta Euler-cuaternion (5 poses), yaw grande sin
saltos, suavizado del temblor.

Pendiente de 4.3 (siguiente PR): One Euro tambien sobre landmarks antes del PnP,
control de estabilidad en micro-movimientos separado, zona neutra suave/asimetrica
y meseta central.

## 7. Calibracion con profundidad (4.4)

**Focal automatica.** Con `--auto-focal` (la app lo activa por defecto; casilla
en PROBAR) el host estima f = z * px / 8,9 cm usando la profundidad real y la
distancia en pixeles entre las esquinas externas de los ojos (malla 36-45), con
una distancia real media adulta supuesta de 8,9 cm. Toma la mediana de 300
frames de frente y centrados, limita el cambio a +-5% por lote y guarda el
resultado en `focal_auto.txt` junto al log (se lee al arrancar). El valor viaja
en la telemetria (`focal=`) y se ve en PROBAR.

Medicion (host con `--auto-focal`, 60 s): de 506,0 a 512,7 px en el primer lote y
estable despues; partiendo de 533 px converge a ~501-515 px. Sin el fichero
previo, la primera medida fue 486 px y se estabilizo en ~506 px.

**Aviso de distancia.** La telemetria lleva `dist=` en cm (profundidad de la cara)
y la app avisa en PROBAR si <80 o >150 cm; DIAGNOSTICO tiene un semaforo
"Distancia al sensor". En esta maquina la medida es ~69-74 cm (el aviso
"demasiado cerca" es informativo; el seguimiento funciona).

**Inclinacion del motor.** Corregido `CompensateTilt`: trataba grados como
radianes y usaba R = Ry*Rx*Rz; ahora usa `RotationMath` (grados, R = Rx(t)·[Rz(roll)·Ry(yaw)·Rx(pitch)])
y rota tambien la posicion. Tests: (0,-20,0) con 20 de inclinacion -> 0; ida y
vuelta con angulos combinados; rotacion de posicion conocida. Nota: con el motor
a 0 grados (uso normal) no hay cambio medible; la correccion elimina el error
latente al inclinar el sensor.

Pendiente de 4.4: pivote de cabeza, offset de camara respecto a la pantalla y
calibracion multiframe persistente de la pose neutral.

## 8. Salida y continuidad (4.5)

**Salida UDP opcional (OpenTrack).** Casilla "Enviar pose" en PROBAR
(`UdpOutputEnabled`; host 127.0.0.1, puerto `UdpOutputPort` = 4252). Envía el
mismo paquete de 48 B (6 double little-endian) que acepta la entrada de tracker
externo: X, Y, Z en cm y yaw, pitch, roll en grados; como maximo a ~120 Hz sobre
el bucle de escritura de 220 Hz. Medido con receptor real en esta maquina: 223
paquetes en 2,0 s (~111 Hz), ultimo `[-0,28, 0,47, 0,03, 0,81, 2,78, -2,16]`.
Tests: codificacion de 48 B y envio/recepcion real por UDP.

**Umbral de confianza.** Deslizador "Confianza minima" (0-100 %) en PROBAR
(`MinQuality`). `PoseFusion` descarta las poses por debajo del umbral y la
salida conserva la ultima pose (continuidad al perder la cara o con calidad
baja). Tests: una pose de calidad 0,2 con umbral 0,5 no cambia la salida; una de
0,8 si la mueve.

**Recentrado rapido (quick views).** Botones RECENTRAR GIRO y RECENTRAR POSICION
junto a RECENTRAR: recentrado parcial con el mismo fundido (~0,25 s) sin tocar
el otro grupo (`RecenterRotation` / `RecenterPosition`). Tests de recentrado
parcial (giro deja X/Z intactas y viceversa) y total; comprobado en la UI real
(el clic muestra "Giro recentrado (posicion intacta)").

Pendiente de 4.5: vistas guardadas tipo Snap View (fijar direcciones con
boton/tecla) y hotkeys para el recentrado parcial.

## 9. Experimento: clip reflectante IR (4.6)

**Preparado.** El host tiene `--ir-video` (IR fijo: ya no vuelve a RGB por
brillo), `--ir-markers` (detector), `--markerlog=file.csv`
(`ms;n;x;y;area;...`, hasta 8 marcas ordenadas por area) y `--dump-frame=ir.png`
(tambien en IR). El detector `IrMarkerDetector` es C# sin OpenCV: umbral 230,
componentes conexas de 4 vecinos, area 3-4000 px, centroide y pico.
`tools/Analyze-Markers.ps1` resume el log: marcas por frame, frames con >=N,
area media y ruido de alta frecuencia del centroide de la marca mayor.

**Linea base sin clip** (30 s, IR forzado, gafas, 811 frames):

| Metrica | Valor |
| --- | --- |
| marcas por frame | media 0,6 / p50 0 / p95 2 / max 4 |
| frames con >=1 marca | 393 (48 %) |
| frames con >=4 marcas | 2 (0,2 %) |
| area media de la mayor | 4,7 px |
| ruido HF del centroide | 7,1 px en X / 6,8 px en Y |

Son destellos pequenos (gafas/ojos), no marcadores. Sin clip, el detector no
encuentra un patron estable de 4 marcas.

**Protocolo con clip** (pendiente de material): 4 marcadores retrorreflectantes
(cinta de chaleco o triangulo de bicicleta) en un rectangulo rigido (~6 x 2 cm)
sujeto con una pinza; ejecutar el host con `--ir-video --ir-markers
--markerlog=...`; repetir con giros +-30 y a oscuras/con luz. Exito: >=4 marcas
en >=95 % de frames, area estable y sin confundirse con ojos/gafas. Si no se
cumple, se descarta el clip (el modo IR facial ya cubre baja luz).

**Estado:** detector, registro, analisis, protocolo y linea base hechos; **falta
la medicion con clip fisico** (no hay material reflectante en esta maquina).
Tests sinteticos del detector (6); total 88.

## 10. Landmarks ONNX frente a LBF (4.7)

**Candidato.** `assets/face_landmarks.onnx` de yinguobing/head-pose-estimation
(repositorio MIT; 28 MB; entrenado con 300-W, LFPW, HELEN, AFW e IBUG, cada
dataset con su propia licencia). Entrada float [N,128,128,3] RGB 0..255 (NHWC),
salida [N,136] con 68 puntos (x,y) en 0..1. Recorte como su codigo: caja de la
cara desplazada 15 % en Y, cuadrada al lado mayor y escalada a 128x128.

**Como se probo.** Captura con el host: `--dump-frames=carpeta --landmarklog=...`
(150 frames RGB en ~5 s y 120 frames con `--ir-video`), emparejando cada frame
con la pose LBF por marca de tiempo. Inferencia con ONNX Runtime 1.32 (CPU);
tambien se comprobo que OpenCV DNN 4.9 carga y ejecuta el modelo con entrada
NHWC (el host usa OpenCvSharp 4.13; no se llego a integrar). Script:
`tools/Evaluate-OnnxLandmarks.py` (herramienta de desarrollo: necesita Python
con numpy, Pillow y onnxruntime; no forma parte de la app). El modelo no se
incluye en el repositorio.

| Metrica | RGB LBF | RGB ONNX | IR LBF | IR ONNX |
| --- | --- | --- | --- | --- |
| ruido HF (px) X/Y, 6 pts de PnP | 1,63 / 1,99 | 1,85 / 1,52 | **0,67 / 0,66** | 0,90 / 0,94 |
| inferencia (mediana) | ~2,1 ms | 1,3 ms | ~1,4 ms | 1,3 ms |

Diferencia ONNX-LBF (media / distancia entre ojos): RGB 0,207 (6 pts) y 0,212
(68 pts), ratio de ojos 1,087 +/- 0,084; IR 0,144 y 0,132, ratio 0,835 +/- 0,027.

**Conclusion.** No hay mejora de ruido: en RGB queda mezclado (ONNX algo mejor
en Y, peor en X) y en IR el ONNX es peor en los dos ejes. Los puntos difieren
un ~20 % (RGB) o ~14 % (IR) de la distancia entre ojos de LBF y sin verdad de
referencia no se puede demostrar que sean mas correctos; el PnP ingenuo con
los puntos ONNX no es comparable sin replicar el filtro y el gate del host. El
modelo anade 28 MB, su licencia de datos no es clara y sustituir LBF obligaria
a validar IR, donde sale peor. **No se adopta**: se mantiene LBF (compartido
RGB/IR, ~2 ms). Queda `--dump-frames` y el script para repetir la evaluacion con
otros modelos (p. ej. PFLD 68, 112x112) o con verdad de referencia.

## 11. Robustez de sesion larga (4.8)

**Cambios.**

- **Watchdog**: si el proceso del host se cierra se reinicia (ya existia, cada 5 s
  con recentrado). Ahora tambien se reinicia si sigue vivo pero deja de mandar
  telemetria (que llega cada segundo aunque no haya cara) durante mas de 10 s;
  espera minima de 60 s entre reinicios y recentrado despues. Solo actua si
  alguna vez se recibio telemetria (no molesta a hosts antiguos).
- **Rotacion de registros**: `kinect.log` pasa a `kinect.log.old` al superar
  2 MB (comprobacion cada 30 s; `--log-max` lo cambia); `latency.log` rota a
  1 MB en cada append; `poses.csv` rota a 10 MB tambien en caliente (cada 500
  filas), no solo al arrancar.
- **Script**: `tools/Test-Soak.ps1 -Minutes N` arranca la app, muestrea cada
  15 s memoria de trabajo/privada, handles, CPU y PID del host (para contar
  reinicios) y los tamanos de los ficheros; deja un CSV y un resumen.

**Pruebas puntuales** (host y app publicados con los cambios):

| Prueba | Resultado |
| --- | --- |
| Rotacion `kinect.log` | host con `--log-max=3000`, 40 s: `kinect.log.old` 8095 B y log nuevo 2075 B |
| Rotacion `latency.log` | prefijado a 1,1 MB: rotado en el primer append (nuevo 117 B) |
| Rotacion `poses.csv` | prefijado a 9,95 MB: en caliente paso a `poses.csv.old` (10.497.320 B) y nuevo con cabecera de 22 columnas |
| Watchdog por cierre | host matado: nuevo PID en menos de 10 s (24960 -> 26464), app viva |
| Watchdog por cuelgue | host suspendido (`NtSuspendProcess`): nuevo PID a los ~25-30 s (26464 -> 21032), app viva y telemetria reanudada |

**Soak de 9,8 min** (40 muestras, app + host publicados, RGB, cara presente):

| Metrica | Inicio | 1 min | Fin | Minimo | Maximo |
| --- | --- | --- | --- | --- | --- |
| App working set (MB) | 170,6 | 206,7 | 211,3 | 170,6 | 214,2 |
| App privada (MB) | 108,4 | 142,6 | 146,5 | 108,4 | 149,1 |
| App handles | 1012 | 1011 | 981 | 978 | 1014 |
| Host working set (MB) | 98,7 | 103,1 | 105,2 | 98,7 | 106,7 |
| Host privada (MB) | 159,8 | 164,1 | 169,2 | 159,6 | 170,7 |
| Host handles | 470 | 474 | 474 | 470 | 479 |

Reinicios del host: **0**. Tras el calentamiento (1 min) la memoria sube ~4-5 MB
en 9 min y los handles quedan planos (ruido de GC). Crecimiento de ficheros:
`poses.csv` ~16 MB/h (rota cada ~40 min), `kinect.log` ~0,9 MB/h (rota cada
~2 h) y `latency.log` ~18 KB/h; con la rotacion ninguna sesion llena el disco.

Nota: la app se calienta en el primer minuto (JIT + modelos + UI); la comparacion
util es de 1 min al final. El host consume ~1,7 nucleos (OpenCV/LBF + preview)
y la app ~17 s de CPU en 10 min. La vista de camara no se compone si no hay
cliente TCP ni snapshot (`PreviewWanted()`): el host recibe `--preview` de la
app siempre, pero en el soak no habia cliente conectado (no se abrio VER CAMARA),
asi que la composicion y el JPEG no estaban gastando CPU; los ~1,7 nucleos son
sobre todo YuNet + LBF + profundidad.

## 12. Asistente de primer arranque (5.1)

**Flujo** (`FirstRunWindow`): 5 pasos con estado en vivo, botones ATRAS /
SIGUIENTE (TERMINAR en el ultimo) y CERRAR; se puede cerrar en cualquier paso
(se puede relanzar desde AJUSTES -> ABRIR ASISTENTE):

1. **Sensor y driver**: dice si el puente responde (telemetria: modo y fps), si
   usa tracker externo o si el motor esta detenido; botones ABRIR ZADIG (busca
   zadig.exe o abre la web) y ABRIR DIAGNOSTICO.
2. **Colocacion**: cara detectada y distancia en cm con aviso si esta fuera de
   80-150 cm.
3. **Prueba de movimiento**: yaw/pitch/roll en vivo y deteccion de amplitud
   (>2,5 grados en algun eje) durante la visita al paso; casillas para invertir
   yaw/pitch/roll (se aplican y guardan) y RECENTRAR.
4. **TrackIR / NPClient**: estado real (instalado/pendiente) y INSTALAR TRACKIR.
5. **Resumen**: sensor, TrackIR y salida FreeTrack; ABRIR PROBAR / ABRIR
   DIAGNOSTICO; TERMINAR.

**Cuando se abre**: al crear `simtrack.settings.json` por primera vez,
`BridgeService` deja `wizard.pending` junto a los datos; `MainWindow` abre el
asistente si existe esa marca. Al cerrarlo se borra `wizard.pending` y se escribe
`wizard.done`. Unas instalaciones existentes (sin la marca) no lo ven
automaticamente; lo relanzan desde AJUSTES. En AJUSTES se anadio la seccion
ASISTENTE y el contenido paso a ScrollViewer (la ventana paso a 680 px).

**Comprobacion** (app publicada + UI Automation): en este entorno la app no
puede escribir fuera del workspace, asi que el primer arranque se simulo
creando `wizard.pending` junto a los ajustes portables. Resultado:

- Paso 1: "Sensor OK: el puente responde (modo RGB, 31 fps)."
- Paso 2: "Cara detectada a 72 cm. Estas algo cerca: lo ideal son 80-150 cm."
- Paso 3: "Yaw -0,3 Pitch 8,8 Roll -5,0" y "Movimiento detectado (amplitud yaw
  3, pitch 3, roll 2)."
- Paso 4: "Instalado: ... 64 bits OK - 32 bits OK."
- Paso 5: "Sensor: Kinect respondiendo / TrackIR/NPClient instalado / Salida
  FreeTrack abierta."; TERMINAR cerro el asistente, borro `wizard.pending` y
  escribio `wizard.done`.
- Al reiniciar la app no se abre solo; AJUSTES -> ABRIR ASISTENTE lo reabre
  (AJUSTES se cierra) y CERRAR lo cierra.

No hay tests unitarios nuevos (es UI); el parseo/estado de la app no cambio.

## 13. Ajustes simple/avanzado y presets (5.2)

**Niveles.** En PROBAR (columna de configuracion) la casilla "Mostrar ajustes
avanzados" (guardada en `AdvancedMode`) oculta o muestra el bloque avanzado. En
**basico** quedan PRESETS, ganancias yaw/pitch/roll, suavizado de rotacion y
posicion, invertir ejes y perfiles por juego. En **avanzado** aparecen focal
(manual/automatica + reiniciar Kinect), curvas, zona muerta, prediccion,
confianza minima, unidades del tracker externo y salida UDP. El bloque avanzado
empieza colapsado; la casilla recuerda el estado al guardar.

**Presets** (`PresetLibrary`, con tests): botones SUAVE, EQUILIBRADO, AGIL y
SIMRACING aplican valores de partida y se guardan al momento. Solo tocan
ganancias, suavizado, curvas, zona muerta, prediccion y confianza minima; no
cambian inversiones, focal, unidades, salida UDP ni perfiles.

| Preset | Suavizado giro/pos | Ganancias | Curvas yaw/pitch/roll | Zona muerta | Prediccion | Confianza min |
| --- | --- | --- | --- | --- | --- | --- |
| Suave | 0,35 / 0,45 | 1 / 1 / 1 | 1 / 1 / 1 | 0 | 0 | 0 |
| Equilibrado | 0,15 / 0,25 | 1 / 1 / 1 | 1 / 1 / 1 | 0 | 0 | 0 |
| Agil | 0,04 / 0,10 | 1 / 1 / 1 | 1 / 1 / 1 | 0 | 0 | 0 |
| Simracing | 0,12 / 0,20 | 1,15 / 1 / 1 | 1,5 / 1,2 / 1,2 | 0,15 | 8 ms | 0,15 |

**Nota:** los valores de los presets son puntos de partida elegidos a mano, no
estan medidos ni optimizados; no se presentan como ajustes ideales.

**Perfiles exportables.** En PROBAR, EXPORTAR copia el JSON del perfil elegido a
un fichero y IMPORTAR lo valida (`ProfileFile.TryParse`) y lo copia a la carpeta
de perfiles (si existe, anade -2, -3... en vez de sobrescribir). Los dialogos
nativos de fichero no se automatizan en los tests; la validacion del JSON si
tiene tests (valido, invalido, vacio).

**Comprobacion.** Tests: **98/98 OK** (8 de presets y 3 de ProfileFile: JSON
valido, invalido y vacio). Con la app publicada y UI
Automation: el bloque avanzado no esta al abrir; al marcar la casilla aparecen
"CURVA DE RESPUESTA", "CAMARA - FOCAL (px)" y "SALIDA UDP"; al desmarcarla se
ocultan. SUAVE aplica y guarda 0,35/0,45 (textos `0,35`/`0,45` en la UI y en
`simtrack.settings.json`); EQUILIBRADO vuelve a 0,15/0,25 y guarda.

## 14. CI de exports NPClient, binarios vendorizados e instalador en CI (auditoria 2)

**Exports NPClient (1.6).** El job `shim` de `build.yml` anade, tras compilar
cada DLL, un paso msys2 que extrae con `objdump -p` los nombres `NP*` de los
exports (ordenados y unicos) de la DLL compilada y de
`Simtrack.App/TrackIR/<misma DLL>`, imprime ambas listas y hace `diff -u`; el
paso falla si no hay exports o si las listas difieren. Se esperan 13 funciones
(`NP_GetData`, `NP_GetDataEX`, `NP_GetSignature`, `NP_QueryVersion`,
`NP_ReCenter`, `NP_RegisterProgramProfileID`, `NP_RegisterWindowHandle`,
`NP_RequestData`, `NP_StartCursor`, `NP_StartDataTransmission`,
`NP_StopCursor`, `NP_StopDataTransmission`, `NP_UnregisterWindowHandle`).

**Binarios vendorizados.** `Simtrack.Kinect/vendor/` incluye `freenect.dll`
(compilado de libfreenect; Apache-2.0/GPL-2.0), `libusb-1.0.dll` (libusb 1.0.30;
LGPL-2.1) y sus textos de licencia. `tools/Get-Deps.ps1` los copia a
`deps/lib` si faltan; con eso un clon limpio (y la CI) compila el host y el
instalador sin pasos manuales. `LICENSE` y `vendor/README.md` lo documentan.

**Instalador en CI.** `release.yml` anade el job `installer` (Get-Deps +
Build-Kinect + Inno Setup por Chocolatey + `Build-Installer.ps1`, que deja
`dist/SHA256SUMS.txt`) y lo sube como artefacto. `draft-release` (needs app,
shim, installer) adjunta al borrador `NPClient.dll`, `NPClient64.dll`, el
instalador y `SHA256SUMS.txt`, y reescribe las notas con `RELEASE_NOTES.md` y el
SHA256 del instalador. Tambien se dispara al empujar un tag `v*`.

**Verificacion.** CI del PR #20: shim 64/32 en verde con la comparacion (13
exports `NP_*` identicos en ambas DLL; los dos primeros intentos fallaron por el
formato de extraccion y porque el MSYS2 minimo no trae `diffutils`, y se
comprobo con bash/`grep`). Workflow `release` sobre el tag `v1.3.1` (runs
49337761607 y, tras anadir los PR #21/#23 al tag, 49341061146): app, shim 64/32,
`installer` y `draft-release` en verde. El asset final corresponde a `master`
`0dc27ad`: `SimtrackBridge-1.3.1-Setup.exe` 108.9 MB, SHA256
`b87ff056ab0fce1716f37ca2a36bfcc71cf53130212197429d2a13451c1d75a0` (en las
notas y en `SHA256SUMS.txt`), con las DLL NPClient regeneradas. Release
**v1.3.1 publicada** el 2026-12-14; `GET /releases/latest` devuelve
`tag_name=v1.3.1` y `UpdateCheck.IsNewer("v1.3.1", 1.3.0)` es cierto (test)
frente a 1.3.1 (falso). El instalador tambien se genero en local desde el mismo
master con `Build-Installer.ps1` (deja `dist/SHA256SUMS.txt`; sha256
`64842b2eb05a16ad023b5df838eb5c6f1e5008597851cab112f7427f707296ca`); el hash
difiere del de CI por el empaquetado de Inno Setup/entorno, por eso el asset
publicado es el de CI y su hash va en las notas.

**Reconstruccion local del instalador con las correcciones de #25/#26.**
Verificacion completa desde un clon limpio de GitHub con ambas ramas fusionadas
(`verify/installer`): `Get-Deps.ps1` descargo OpenCvSharp del .nupkg
(extraccion con `ZipFile`; `Expand-Archive` falla en PS 5.1, fix de #26) y los
tres modelos, con YuNet desde `media.githubusercontent.com` (fix de #25). El
sha256 de `face_detection_yunet_2023mar.onnx` es
`8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4` (232589
bytes, el esperado); Haar y LBF superan los gates minimos del payload.
`Build-Kinect.ps1` compilo el host y `Build-Installer.ps1` genero
`SimtrackBridge-1.3.1-Setup.exe` (104 MB, sha256
`1d03ef99e3e796ad05cdc762e96face396aba5096e90c60cedf9a3ed14a708fd`) con
payload de 17 ficheros. Prueba en vivo del host del clon (60 s, usuario
delante): `poses=26-29/31`, `noface=0`, YuNet ~3,1 ms, profundidad ok a
67 cm. Instalacion silenciosa sobre la v1.3.1 existente (los hashes de disco
coinciden con los del clon) y arranque de la app: lanza el host solo y la
telemetria llega a `poses=31/31`, `noface=0` en las ventanas finales (YuNet
~3,4 ms). La maquina no tenia .NET SDK ni Inno Setup previos: se instalaron
por winget (SDK 10.0.405 e Inno 7.1.1); Inno quedo en
`%LOCALAPPDATA%\Programs` (instalacion por usuario), ruta que #26 anade a los
candidatos de ISCC.

## 15. Incertidumbre de la focal automatica (4.4)

- La focal se guarda en `focal_auto.txt` con dos lineas: valor y dispersion del
  ultimo lote (`(p84 - p16) / 2` de 300 muestras, ~1 sigma). La telemetria anade
  `focalerr=` y PROBAR muestra "focal X +- Y px". `--eye-cm=` cambia el supuesto
  de distancia entre ojos (6-10 cm; 8,9 por defecto) para el host.
- Medicion (host `--auto-focal`, 100 s, 7 lotes): focales de lote 506,4 /
  513,7 / 488,0 / 490,7 / 515,2 / 493,9 / 504,8 px (media ~502, sd entre lotes
  ~11 px) y dispersion dentro del lote +-29,8 / +-17,4 / +-21,8 / +-20,1 /
  +-8,7 / +-15,4 / +-22,5 px. `focal_auto.txt` quedó en `504.8\n22.5` y un
  segundo arranque registro "Focal: 504.8 px (auto, +-22.5 px, ojo 8.9 cm)".
- Lectura: el valor por lote oscila ~+-10-15 px entre lotes; el +-Y es la
  dispersion de las muestras del lote, no un intervalo de confianza del valor
  final. La distancia entre ojos no se mide aun en la calibracion guiada: se
  asume 8,9 cm y se puede cambiar con `--eye-cm=` (pendiente de un paso con
  regla/referencia).

## 16. Sesgo del yaw de PnP frente al yaw 2D (auditoria 2, punto 9)

Datos: `docs/mediciones/pnp_ab.csv` + `landmarks.csv`, 1280 frames emparejados
por marca de tiempo (+-25 ms), una sesion de ~45 s con giros de +-15 grados y
ladeos. El yaw PnP es la estimacion del solvePnP de 6 puntos (no se usa en la
salida; la salida usa yaw 2D) y se compara con el yaw 2D de la malla.

- `yaw2D - pnpYaw`: media 2,6 grados, sd 26,2 grados (min -43,6, max 42,1); media
  de |diferencia| 25,96 grados y 99 % de frames con |diferencia| > 15 grados.
- `pnpYaw = 3,80 * yaw2D + 6,00` con sd residual 18,5 grados; sd(yaw2D) 6,66 y
  sd(pnpYaw) 31,31 con corr(yaw2D, pnpYaw) 0,807. No es un sesgo constante de
  26 grados: es un yaw con ~3,8x la escala del 2D y mucho mas ruido.
  `corr(yaw2D - pnpYaw, roll)` = 0,965; el yaw 2D se correlaciona -0,77 con el
  roll PnP en esta sesion (la cabeza se ladeaba al girar), asi que parte de esa
  correlacion es de la propia sesion y no se puede separar del todo con estos
  datos.
- Frente a proxies 2D de la malla: `pnpPitch` vs angulo nariz/ojos: corr 0,877,
  pendiente 0,98, sd residual 1,8 grados (residuo sin correlacion con yaw);
  `pnpRoll` vs angulo de la linea de ojos: corr 0,917, pendiente 1,87, sd
  residual 3,1 grados (residuo correlacionado -0,34 con yaw).

Lectura: se mantiene el yaw 2D para la salida (ya era asi); el sesgo no se
arregla con un offset sino con mas puntos o un modelo/focal mejor calibrados.
El pitch PnP acompana bien al proxy 2D; el roll PnP sale ~1,9x el angulo 2D de
los ojos, pero sin verdad de referencia no hay base para cambiarlo. Queda
pendiente un banco con verdad de referencia (patron fisico o reconstruccion 3D)
para decidir sobre pitch/roll. No se cambia el tracking por este analisis.

## 17. Datos crudos y reproducibilidad

Las mediciones de este documento (secciones 5-16) tienen sus ficheros crudos de
sesion en `docs/mediciones/` con un README que mapea cada CSV a su seccion.
Son datos de una sesion concreta (misma maquina, 2026-12-14) y no sustituyen a
la tabla de condiciones pendiente (gafas, barba, gorra, contraluz, IR) ni al
soak de >=4 h; no se han medido la latencia movimiento->pantalla en juego ni el
clip reflectante fisico. Todas las conclusiones "equivalente" o "no mejora" se
refieren a la sesion: ver las tablas de cada seccion.

## 18. Evaluador multi-dataset (banco UPNA) y validacion de convencion

**Decision de banco.** El banco de evaluacion pasa a ser **UPNA + Pandora +
DAD-3DHeads** (Biwi queda como legacy: su enlace de descarga esta muerto, ver
seccion 0). AFLW2000-3D, ICT-3DHP y SASE se descartan por descargas muertas.
Pandora (~200 GB) se esta descargando por su cuenta; UPNA ya esta local.

**Herramienta.** `tools/MultiEval/MultiEval.cs` + `tools/MultiEval/UpnaAdapter.cs`
(se compila con `tools/Build-MultiEval.ps1`, net48/csc junto a `RgbHeadPose.cs`
sin modificarlo). Diseno de **adaptadores**: un `IDatasetAdapter` por dataset
(UPNA ya; Pandora y DAD-3DHeads anadiran el suyo) que entrega las secuencias y su
GT; el motor (`EvaluateSequence`) es compartido y solo consume la API publica de
`RgbHeadPose` (YuNet + LBF 68 + solvePnP, formulas de salida de produccion).
Anadir un dataset = anadir un adaptador + una linea en el switch de `--dataset`.
Metricas por eje: MAE, sesgo firmado y RMSE; % de deteccion global y por
secuencia; CSV crudo por frame con `--out`. `--selftest` corre pruebas
deterministas internas (wrap de angulos, acumuladores, parser de GT y conversion
Mat->BGR) sin dataset ni camara: **21/21 OK**.

**Adaptador UPNA.** Head Pose Database UPNA (Ariz et al., CVIU 148 (2016)
201-210; CC BY-NC-SA 4.0), local en `Desktop\Head_Pose_Database_UPNA`:
User_01..User_10 x 12 videos `user_NN_video_MM.mp4` (1280x720). GT 3D por frame
en `*_groundtruth3D.txt` (300 filas): `Tx Ty Tz` (mm) y `Roll Yaw Pitch`
(grados), **poses absolutas** (la variante `*_zeroed` son rotaciones relativas al
primer frame y no se usa). Focal de `Camera_parameters.mat` (fx, fy a 1920x1080)
escalada a la resolucion del video (x2/3 -> ~927,6 px). Frames en orden
secuencial, instancia nueva de `RgbHeadPose` por secuencia (arranque en frio) y
hint = centro de la ultima deteccion (como el host); si YuNet no carga se aborta
la secuencia (sin caida a Haar).

**Limitaciones del modelo de camara (del pipeline, no del evaluador).**
`RgbHeadPose` asume centro optico en el centro de la imagen y distorsion 0. UPNA
tiene pp=(658,381) y distorsion real en 720p; no son inyectables hoy. La
traslacion del pipeline (x/y/z = tvec/10, escala del modelo generico de 6
puntos) NO es comparable en mm con Tx/Ty/Tz: se registra cruda en el CSV como
diagnostico, sin metrica de error de traslacion. El yaw del pipeline es la
formula 2D; tambien se registra el yaw del PnP (`LastPnpYawDeg`) como diagnostico.

**Validacion de convencion (baseline UPNA, 14-12-2026).** Mapeo por defecto
"natural": pipeline yaw<->GT Yaw, pitch<->GT Pitch, roll<->GT Roll. Se midio
sobre secuencias estaticas (User_01 video_01/02, GT de yaw ~0-5 grados) y sobre
las de mayor rotacion del banco (User_10 video_05 yaw 69 grados, User_04
video_12 roll 39 grados, User_09 video_11 pitch 32 grados; 300 frames cada una,
deteccion 100 %):

| Eje | MAE | Sesgo | RMSE |
| --- | --- | --- | --- |
| yaw 2D (salida) | 5,89 | -0,53 | 8,90 |
| pitch (salida) | 5,54 | -0,29 | 6,65 |
| roll (salida) | 2,38 | +0,22 | 2,71 |
| yaw PnP (diagnostico) | 18,04 | +0,79 | 18,99 |

(totales de las 3 secuencias dinamicas, 900 frames; grados)

Lectura: con rotaciones de hasta +-35 grados el MAE queda en 2-7 grados por eje
y el **sesgo global es ~0**, asi que la convencion natural es la correcta y **no
hace falta un flag de sustitucion** (a diferencia del caso Biwi, donde se
documento `--gt-mode`). Los sesgos por secuencia (~6 grados, p. ej. pitch +5,7 en
User_10/video_05 y -6,4 en User_04/video_12) se cancelan entre videos: son del
registro (posicion de la cabeza en cuadro + la aprox. pp=centro/distorsion 0),
no de convencion ni de focal. Hallazgo: el GT Yaw coincide con el **yaw 2D** de
la salida (MAE 5,9) y no con el yaw del PnP (MAE 18,0), coherente con que la
salida de produccion use yaw 2D (seccion 16). Roll es el eje mas preciso (2,4).

**Corrida completa UPNA (120 videos, 36.000 frames, 14-12-2026).** Ejecucion del
banco entero (`--dataset upna <raiz>` sin `--sequences`): 120/120 secuencias,
36.000 frames intentados, **35.998 detectados (99,99 %)**, solo 2 frames perdidos.
Cifra representativa del banco completo (grados):

| Eje | MAE | Sesgo | RMSE |
| --- | --- | --- | --- |
| yaw 2D (salida) | 3,31 | -1,31 | 4,81 |
| pitch (salida) | 4,86 | -1,75 | 6,31 |
| roll (salida) | 2,00 | +0,81 | 3,24 |
| yaw PnP (diagnostico) | 15,82 | -4,16 | 17,88 |

(totales de las 120 secuencias; 35.998 frames con GT). Los sesgos globales siguen
siendo pequenos (~1-2 grados): la convencion natural queda validada **a escala del
banco completo**, sin intercambio de ejes ni signos. Sale mejor que la muestra de 3
secuencias de alta rotacion (yaw 5,89) porque la mayoria de UPNA tiene movimiento
moderado. CSV crudo por frame: `multi_eval_upna_full.csv` (4,6 MB, ignorado por
git, queda local).

**Reproduce:**
1. `powershell -File tools/Get-Deps.ps1` (modelos YuNet/Haar/LBF)
2. `powershell -File tools/Build-MultiEval.ps1`
3. `.\Simtrack.Kinect\bin\MultiEval.exe --selftest`
4. `.\Simtrack.Kinect\bin\MultiEval.exe --dataset upna <raiz_UPNA> --sequences User_10/user_10_video_05 --out upna.csv`

**Estado del banco y problemas (14-12-2026).**
- **UPNA**: hecho. Evaluador + adaptador + corrida completa (cifra representativa
  arriba). Solo quedaria, para mas exactitud, inyectar el pp/distorsion reales de
  UPNA; hoy `RgbHeadPose` no los admite (asume pp=centro y distorsion 0).
- **Pandora** (~200 GB): en descarga (por cuenta del usuario), aun sin carpeta
  local visible. Adaptador pendiente hasta disponer de los datos.
- **DAD-3DHeads** (~39,8 GB, HF `t-martyniuk/DAD-3DHeadsDataset`): **bloqueado por
  acceso gated**; exige solicitud con email institucional + aceptacion de terminos,
  no es descargable sin el. Ademas es un dataset de **alineamiento denso 3D (malla
  FLAME, 5023 vertices)**: la pose es un subproducto (matriz de rotacion 3x3,
  metrica ||I - R_pred*R_GT^T||_F) y la profundidad absoluta se declara poco
  fiable, por lo que encaja flojo en la metrica de pose 6-DOF.
- **Biwi** (legacy): enlace de descarga muerto (seccion 0); el email al autor
  (Fanelli) esta en pausa, sin respuesta.
- **AFLW2000-3D, ICT-3DHP, SASE**: descartados por descargas muertas.

## 19. Saturacion del yaw en extremos (sesion gafas + barba, 15-12-2026)

**Sintoma reportado.** Rango de giro lateral muy corto: al girar sobre el eje del
cuello la malla "se queda mirando al centro, como si estirase de vuelta". Subir
GainYaw no lo arregla. Hipotesis a validar: saturacion del estimador 2D (la
formula de yaw), no de ganancia.

**Protocolo.** Sesion real con gafas + barba, 60 s a ~24 fps (1442 frames de
rawlog): 7 s quieto al inicio + giros a tope a ambos lados con sostenimiento de
varios segundos en el extremo (forzando ahi mas giro del habitual). Host de
master 3456372 con `--rawlog` + `--landmarklog`; analisis con
`tools/Analyze-Saturacion.ps1` (parseo invariante, cruce rawlog/landmarklog por
ventana temporal: el campo `ms` de ambos logs esta en la misma escala).

**Resultado: saturacion confirmada** (el extremo real se toma del yaw PnP, que
no tiene GT en una sesion propia, pero si sigue el giro):

| | yaw 2D (salida) | yaw PnP (diagnostico) |
| --- | --- | --- |
| Maximo alcanzado | 18,2° | 53,1° |
| Media en el sostenimiento del extremo (36 frames) | 5,8° | 47,9° |

Con la cabeza sostenida a ~45-48° la formula 2D marca ~6°: el hueco es de ~42°.
El yaw 2D no satura en plano (aun varía 6→18° en toda la sesion) pero esta muy
comprimido; GainYaw solo escala la señal colapsada, de ahi que no arregle el
sintoma. En los 60 s el 2D nunca pasa de ±10° sostenidos.

**Causa (medida en UPNA, seccion 18).** Con los mismos landmarks el PnP sigue el
extremo (error medio 5-9° con GT > 30°) mientras la formula 2D colapsa: NO son
los landmarks, es la normalizacion nariz/ancho-de-ojos + `asin` de
`TryEstimateYuNet`, que se rompe con el escorzo de perfil. Bines de UPNA
(|GT| → media 2D): 20-30° → 17,0; 30-40° → 10,0; 40-50° → 3,3. Ojo: a >40° el
2D no solo comprime, **colapsa** (no monotono), asi que una curva de compensacion
2D→real tiene techo.

**Efecto de gafas + barba en esta sesion.** Deteccion 80,4 % global (1442/1802
frames con cara) y 75,6 % en el tramo quieto, frente al 99,99 % de UPNA sin
gafas. La calidad (error de reproyeccion PnP) media 0,185 en reposo y cae a
0,05-0,22 en los extremos: esta baja en todo momento, asi que un "gate de
calidad que congee el ultimo yaw bueno" no discriminaria y queda descartado. El
PnP, ademas, vailea ±20-35° en frontal (cara simetrica, seccion 16), asi que
tampoco es sustituto directo del yaw 2D.

**Fila de condiciones (§2).** Tomada del tramo quieto de 7 s (no llega a los
15 s del protocolo): deteccion 75,6 %, calidad media 0,185, sd yaw 1,44 /
pitch 2,21 / roll 1,38. En reposo el yaw 2D es estable; lo que falla es el
extremo.

**Datos.** `docs/mediciones/saturacion_yaw_raw.csv` (rawlog de 18 columnas,
1442 filas), `saturacion_yaw_serie.csv` (serie analizada de 7 columnas:
`ms;yaw2d;yawpnp;pitch;roll;calidad;reprojerr`) y
`saturacion_yaw_landmarks.csv` (landmarks LBF por frame, 1802 filas).

**Pendiente (actualizado 15-12-2026, decision en seccion 20).** Vias de arreglo
decididas: (a) curva de compensacion DESCARTADA — la 2D→GT no es monotonica mas
alla de ~25-30° (un mismo valor de 2D corresponde a ~12-15° y ~30-40° reales y en
el extremo el signo puede invertirse), asi que ninguna curva f(2D) la puede
deshacer (motivo completo en seccion 20); (b) hibrido 2D-bajo / PnP-alto con
corte ~25-30° es la via principal, con criterio de aceptacion previo: yaw
sostenido >=35° en el extremo de la sesion de Eduard, MAE por bines sin empeorar
el centro y sin salto >2° al cruzar el corte; el PnP nunca se usa crudo (antes
hace falta recalibrar su escala contra UPNA); (c) OpenSeeFace queda en sombra:
A/B con dump-frames de gafas + barba (deteccion, yaw en extremo, jitter, lag,
p95 ms) y entra solo si gana en deteccion sin empeorar lo demas. Tras el arreglo,
verificacion en Assetto Corsa evo mirando espejos a ambos lados y anotacion del
yaw maximo sostenido; sin esa prueba no se declara resuelto.

## 20. Caracterizacion de la formula 2D: curva yaw2D vs GT y termino que colapsa (15-12-2026)

**Metodo.** `tools/Analyze-Formula.ps1` (nuevo). Parte 1 (UPNA, anclada a GT):
`multi_eval_upna_full.csv` (35.998 frames con ok=1 y gt_ok=1; se regenera como en
§18), bines firmados de 5°. Parte 2 (sesion de Eduard, sin GT): recalculo de los
terminos de la formula (`RgbHeadPose.TryEstimateYuNet`: `eyeDx = p[45]-p[36]`,
centros de ojos 36-47 / boca 48-67 / nariz 30-35, `sinEye = -noseEye*450/135`,
`sinMouth = -noseMouth*300/125`, `yaw = asin((sinEye+sinMouth)/2)`) desde
`saturacion_yaw_landmarks.csv`, unido al rawlog por marca temporal.
**Validacion: diff max del yaw2D recalculado vs rawYaw = 0,01° (100 % dentro de
0,05°)** — el recalculo reproduce la formula del host exactamente. La sesion no
tiene GT: los bines usan |yaw PnP| como proxy de angulo; los bines bajos quedan
contaminados por el vaiven de PnP en frontal (§16) y los de >35° son fiables
(error PnP 5-9° con GT, §18).

**Curva UPNA (bines firmados de 5°; la etiqueta es el limite inferior del GT).**

| bin | n | GT | 2D | abs2D | sesgo | RMSE | absPnP | signo% |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| -45 | 4 | -42,09 | -1,35 | 3,29 | 40,73 | 40,87 | 47,48 | 66,7 |
| -40 | 44 | -36,72 | -10,13 | 10,13 | 26,58 | 26,83 | 48,82 | 100 |
| -35 | 82 | -32,09 | -9,38 | 9,42 | 22,71 | 23,30 | 44,76 | 100 |
| -30 | 401 | -27,21 | -17,26 | 17,27 | 9,95 | 11,26 | 42,48 | 100 |
| -25 | 573 | -21,96 | -18,42 | 18,43 | 3,54 | 6,40 | 41,48 | 99,8 |
| -20 | 918 | -17,68 | -18,16 | 18,16 | -0,48 | 5,07 | 38,21 | 100 |
| -15 | 978 | -12,20 | -13,30 | 13,30 | -1,09 | 4,82 | 30,23 | 100 |
| -10 | 1801 | -7,11 | -7,75 | 8,02 | -0,64 | 4,51 | 24,70 | 96,2 |
| -5 | 11368 | -1,56 | -2,00 | 2,97 | -0,44 | 3,35 | 15,53 | n/a |
| 0 | 14190 | 1,80 | -0,28 | 2,17 | -2,08 | 3,82 | 16,06 | n/a |
| 5 | 2361 | 7,06 | 5,46 | 5,96 | -1,60 | 4,41 | 23,46 | 95,7 |
| 10 | 1527 | 12,37 | 10,08 | 10,20 | -2,29 | 4,61 | 28,84 | 99,1 |
| 15 | 886 | 17,10 | 13,27 | 13,73 | -3,83 | 6,70 | 32,74 | 96,9 |
| 20 | 544 | 22,18 | 15,50 | 15,58 | -6,68 | 8,42 | 36,30 | 99,3 |
| 25 | 187 | 27,28 | 16,46 | 16,46 | -10,82 | 12,62 | 38,18 | 100 |
| 30 | 116 | 32,60 | 10,56 | 10,56 | -22,05 | 22,43 | 38,82 | 100 |
| 35 | 18 | 35,39 | 8,92 | 8,99 | -26,47 | 26,70 | 38,30 | 100 |

`signo%` = fraccion de frames con |GT|>=5 y |2D|>=2 cuyo signo coincide con el del
GT; n/a = no aplica (bin con |GT|<5). Monotonicidad por |GT| (bines con n>=20):

| binGT | n | absGT | abs2D | absPnP |
| --- | --- | --- | --- | --- |
| 0-5 | 25558 | 1,69 | 2,53 | 15,83 |
| 5-10 | 4162 | 7,08 | 6,85 | 23,99 |
| 10-15 | 2504 | 12,31 | 11,41 | 29,38 |
| 15-20 | 1805 | 17,39 | 15,99 | 35,52 |
| 20-25 | 1117 | 22,07 | 17,04 | 38,96 |
| 25-30 | 588 | 27,23 | 17,01 | 41,11 |
| 30-35 | 198 | 32,39 | 10,09 | 41,28 |
| 35-40 | 62 | 36,33 | 9,80 | 45,77 |

La |2D| **deja de crecer a partir del bin 30-35** (pico ~17° en 20-30° y caida a
~10°): el crecimiento se detiene hacia |GT| 25-30° y colapsa desde ~30°. El GT
maximo del banco es 42,5°: los bines >±42,5° no tienen datos en UPNA (el objetivo
"hasta ±60°" no es alcanzable en UPNA; la sesion de Eduard llega a ~53° de proxy
sin GT). El signo se conserva en todos los bines con |GT|>=5 salvo [-45,-40)
(n=4, 66,7 %): en el extremo la 2D no solo comprime, puede invertir.

**Que termino colapsa** (sesion de Eduard, bines por |PnP|; los bines <35° estan
contaminados por el vaiven frontal del PnP):

| absPnP | n | eyeLen/W | noseEye | sinEye | noseMouth | sinMouth | sinYaw | yaw2D |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 0-5 | 3 | 0,57 | -0,02 | 0,07 | 0,02 | -0,04 | 0,02 | 1,05 |
| 5-10 | 8 | 0,57 | -0,05 | 0,16 | 0,03 | -0,07 | 0,05 | 2,65 |
| 10-15 | 27 | 0,59 | -0,08 | 0,27 | 0,06 | -0,15 | 0,06 | 3,28 |
| 15-20 | 57 | 0,59 | -0,07 | 0,25 | 0,07 | -0,16 | 0,04 | 2,53 |
| 20-25 | 142 | 0,59 | -0,06 | 0,19 | 0,04 | -0,09 | 0,05 | 2,78 |
| 25-30 | 361 | 0,58 | -0,04 | 0,13 | 0,02 | -0,04 | 0,04 | 2,45 |
| 30-35 | 310 | 0,54 | -0,01 | 0,02 | -0,01 | 0,02 | 0,02 | 1,33 |
| 35-40 | 306 | 0,52 | 0,01 | -0,02 | -0,04 | 0,09 | 0,04 | 2,12 |
| 40-45 | 121 | 0,53 | 0,01 | -0,02 | -0,01 | 0,02 | 0,00 | 0,11 |
| 45-50 | 88 | 0,52 | 0,04 | -0,14 | 0,00 | -0,01 | -0,08 | -4,36 |
| 50-55 | 19 | 0,49 | 0,07 | -0,23 | 0,00 | 0,01 | -0,11 | -6,35 |

- **Posicion de nariz (`noseEye`→`sinEye`): colapsa.** La calibracion propia de la
  formula (anclaje UPNA: GT 12,4° → 2D 10,1° → sinYaw 0,175) exige desplazamientos
  normalizados del orden de 0,05-0,07 ya a ~12° y ~4x mas (geometria tangente) a
  45°; medido en los bines 40-55°: |noseEye| <= 0,07 y `noseMouth` ~0,00. El
  senal compuesta |sinYaw| <= 0,11 frente a sin(45-55°) = 0,71-0,82 esperado:
  colapso de ~6-8x. Con PnP marcando 40-55°, la 2D sale en -0,1..-6,4°.
- **Ancho de ojos (`eyeLen/W`): no colapsa.** 0,57-0,59 en frontal → 0,49-0,53 en
  el extremo (~15 % de descenso, menos del cos(45°)≈0,71 fisico porque la W de
  YuNet tambien se encoge con el escorzo). La formula divide por eyeLen: si el
  desplazamiento de nariz aguantara, esa division lo amplificaria; no es el caso.
- **`asin`: no es el limitante.** |sinYaw| <= 0,11 en todos los bines; el clamp
  ±1 queda lejos. La compresion ocurre aguas arriba, en los desplazamientos.

Consistencia con GT (UPNA): el sesgo se acerca a 0 a medida que crece |GT| (bin
+25: -10,8°; +30: -22,1°; +35: -26,5°; espejo en el negativo) sin invertir el
signo (salvo n=4 en [-45,-40)), mientras |PnP| crece monotonamente por bin (15,5°
→ 48,8°) pero pasándose ~10-14° en los extremos (GT 25-30° → |PnP| 41,1°). La
calidad (reproyeccion) cae a 0,18-0,20 en los bines extremos de la sesion (§19).

**Via A (curva de compensacion): DESCARTADA.** La aplicacion 2D→GT es no
monotonica a partir de ~25-30°: un mismo valor de 2D (~10°) corresponde a un giro
real de ~12-15° (rama ascendente) y de ~30-40° (rama descendente) y en el extremo
el signo puede invertirse. Una curva f(2D) no puede deshacer una aplicacion
muchos-a-uno: la informacion esta perdida y no existe inversa unica. El criterio
del plan (>=35° sostenidos sin empeorar el centro) es inalcanzable con un preset
sobre la senal 2D.

Nota: esto concreta el "NO son los landmarks" de §19. La configuracion de 68
puntos sigue portando la pose (el PnP la sigue con error 5-9°), pero la razon
normalizada desplazamiento-nombre/ancho-de-ojos que usa la formula 2D colapsa en
perfil. Si eso se debe a la colocacion de los puntos LBF en perfil o a la propia
geometria de la razon no se puede separar con estos logs; en cualquier caso el
arreglo no puede vivir dentro de la formula 2D.

**Consecuencias para la via B (hibrido 2D/PnP).** La 2D es util hasta ~20-25°
(|sesgo| <= 4°, RMSE <= 8,4°); desde 30° esta muerta (|est| <= 10,6° con GT
32,6°). El PnP sigue el giro monotonamente pero requiere recalibrar su escala
contra UPNA antes de usarlo como yaw (sobre-paso ~10-14° en extremos + vaiven
±20-35° en frontal, §16). El corte ~25-30° debe mezclar con suavidad: ahi las dos
ramas erran en direcciones opuestas (sesgo 2D -10,8°; sobre-paso PnP +14°). El
PnP crudo nunca es la salida.

**Regeneracion.** `pwsh -File tools\Analyze-Formula.ps1 -FullCsv
multi_eval_upna_full.csv -RawLog docs\mediciones\saturacion_yaw_raw.csv
-LandmarkLog docs\mediciones\saturacion_yaw_landmarks.csv` (el CSV de UPNA se
regenera como en §18; los CSVs de la sesion estan commiteados en docs/mediciones).

## 21. FakeNect: sesiones reproducibles (grabar + reproducir sin sensor)

**Objetivo.** Grabar sesiones crudas del Kinect (video RGB o IR + profundidad en
mm) y reproducirlas en un host sin sensor, para que las vias B y C (y cualquier
comparacion futura) se ejecuten sobre el mismo input. Las grabaciones son datos
locales: las ignora git (`*.skrec`) y el instalador usa lista blanca explicita
(`$hostFiles` en tools\Build-Installer.ps1), asi que nunca entran ahi.

**Formato (SKREC01).** Binario little-endian, sin compresion:

- Cabecera (28 bytes): magico `SKREC01\0` (8), int32 ancho, int32 alto, int32
  profundidad activada (1/0), double angulo del motor (grados) al grabar.
- Evento (repetido): int32 dtMs (ms desde el evento anterior), int32 tipo
  (0 = video RGB BGR 640×480×3; 1 = video IR 640×480×2, 10 bits empaquetados;
  2 = profundidad 640×480 shorts en mm), int32 longitud del payload, payload.

El recorder copia el buffer del sensor antes de escribir (bit-exacto; el doble
buffer se sobrescribe al llegar el frame siguiente) y hace flush por evento. El
replayer entrega en el mismo orden y con el mismo ritmo (dt), aplica las mismas
reglas de frescura que el sensor (500 ms) y al agotar el fichero marca Eof y el
bucle del host termina solo. `GetTilt` devuelve el angulo grabado; `SetTilt` y
`SetIrMode` son no-op (el modo de video lo marca cada frame grabado).

**Tamano (640×480, 30 fps).** Cabecera 28 B; cada evento suma 12 B sobre su
payload: RGB 921.600 B, IR 614.400 B, profundidad 614.400 B.

- RGB + profundidad: ~46,1 MB/s ≈ 2,77 GB/min; 60 s ≈ 2,76 GB.
- Solo RGB: ~27,6 MB/s ≈ 1,66 GB/min.
- IR + profundidad: ~36,9 MB/s ≈ 2,21 GB/min.

Requisito de disco: ~50 MB/s de escritura sostenida. Si el disco no llega, el
bucle se atrasa y la grabacion refleja los saltos reales (dt lo documenta).

**Uso.**

- Grabar (con sensor): `Simtrack.KinectHost.exe --record=sesion.skrec
  [--rawlog=... --landmarklog=...]`.
- Reproducir (sin sensor): `Simtrack.KinectHost.exe --replay=sesion.skrec
  --rawlog=... --landmarklog=...`.
- `--record` y `--replay` son incompatibles (salida 2). `--dump-frames`,
  `--preview` y los logs funcionan igual sobre un replay (los frames que ven son
  los grabados).

**Criterios de aceptacion (escritos antes de medir).**

1. Determinismo: dos replays del mismo .skrec → landmarklog identico desde la
   columna 2 (la 1 es marca de tiempo) y tasa de deteccion identica; rawlog con
   diferencia <= 0,05°.
2. Fidelidad: sesion grabada con luz estable (sin conmutacion RGB↔IR) → el
   landmarklog del replay coincide bit-exacto con el del live desde la columna 2
   (los landmarks salen de LBF sobre frames bit-exactos y son stateless por
   frame), tasa de deteccion identica y rawlog <= 0,05° (los filtros temporales
   —One Euro, ruido de profundidad— dependen del dt, que el Sleep de Windows
   desvia unos ms). Caveat: las sesiones con conmutacion RGB↔IR pueden divergir
   en el momento de la conmutacion (usa DateTime.UtcNow, no se puede grabar).
3. El replay funciona con el Kinect desenchufado (no requiere sensor).
4. Tamano medido en la primera sesion real, para confirmar los MB/s de arriba.

**Verificado (sintetico, sin sensor).** Compilacion OK con tools\Build-Kinect.ps1
(csc de .NET Framework, C# 5). Grabacion sintetica de 60 frames RGB+profundidad
(92.161.468 bytes = 28 + 60×(12+921.600) + 60×(12+614.400), exacto): replay con
salida 0, 60/60 frames de video y 60 de profundidad entregados, terminacion por
EOF, 3,8 s de duracion. Validaciones: `--record` + `--replay` juntos → salida 2;
fichero inexistente → "Replay no disponible" + salida 6. Pendiente: criterios 1-2
con sesion real (Eduard, gafas+barba) y 4.

**Implementacion.** `Simtrack.Kinect\SessionRecording.cs` (interfaz
`IKinectSource`, `SessionRecorder`, `SessionReplayer`); `FreenectHost` pasa a
implementar `IKinectSource` (sin cambios en el); en `KinectHost.cs` la grabacion
se engancha despues del dedup de frame (se graba exactamente lo que consume el
bucle: video nuevo + profundidad vigente solo si ha cambiado).

## 22. Protocolo de medicion: nada de capturas oportunistas (decision 15-12-2026)

**Reglas acordadas con Eduard.**

- **0a.** Prohibido usar capturas "de paso" (sesiones sueltas captadas mientras
  se programa) como datos de desarrollo ni de validacion: contaminan el ciclo de
  prueba y no son reproducibles.
- **0b.** Despues de cada cambio del algoritmo, seccion de prueba temporal dentro
  de la app: sesion guiada (centro, extremos sostenidos, pitch), instrucciones en
  pantalla y registro automatico. Se elimina de la build de release.
- **0c.** Las sesiones de referencia son grabaciones `.skrec` hechas con el
  guion guiado de la seccion 23 (una sola persona, una sola sesion, un solo
  guion). Son la UNICA entrada de datos para desarrollar y validar.

**Forense de `docs/mediciones/saturacion_yaw_serie.csv` (por que el pivote).**
La sesion antigua (gafas+barba, sin guion) no sirve como referencia:

- El PnP de esa sesion es inestable: en QUIETO frontal lee +28,7°; en MEDIO
  (yaw real ~40-45°segun el offset de nariz) el PnP marca solo +12°.
- Offset de nariz por segmento: QUIETO +0,011±0,025; EXTNEG 9-17 s +0,028;
  EXTPOS 17-25 s -0,062 (~25° reales); MEDIO 25-43 s -0,102 (~40-45°);
  EXTNEG 43-49 s +0,105 (~45°); FIN 49-60 s -0,049 (~19°).
- Conclusión: los datos de la Vía B (bines UPNA + sesion) se usan solo como
  referencia estadistica de la formula; el criterio definitivo se mide sobre las
  grabaciones de la seccion 23.

## 23. Captura de referencia guiada (seccion de desarrollo)

**Objetivo.** Eduard graba UNA vez, siguiendo un guion en pantalla, una sesion
completa en crudo (`.skrec` §21) que pasa a ser la entrada unica de pruebas del
algoritmo. La app reinicia el puente con `--record`, guia paso a paso y finaliza
el fichero con el cierre limpio del host (UDP quit).

**Implementacion.**

- `BridgeService.BeginReferenceRecording(ruta)` / `EndReferenceRecording()`:
  reinician el puente con/sin `--record`. El tracking sigue funcionando durante
  la grabacion (pose por UDP). Guardas: `EnsureKinectHostAlive` y
  `RestartKinectHost` no reinician el puente mientras hay grabacion en curso
  (un reinicio automatico la perderia).
- `ReferenceCaptureWindow`: guia los 29 pasos del guion, con indicador
  `● GRABANDO mm:ss · MB`, cuenta atras, pitidos y valores en vivo. Si se pierde
  la senal >20 s o el puente cae, aborta (la sesion parcial se marca como no
  valida). El cierre limpio del host finaliza el `.skrec`.
- Entrada: boton `GRABAR SESIÓN DE REFERENCIA` en Ajustes, visible solo si
  existe `devtools.flag` junto a la app (o en `%LocalAppData%\Simtrack`). Asi la
  seccion no aparece en release (regla 0b) sin tocar codigo.
- Fichero: `referencia_{luzbuena|luzmala}_{aaaamm-dd_hhmmss}.skrec` en la carpeta
  de logs portable. Requisitos: >=4 GB libres (se bloquea por debajo); sesion
  ~3,5 min ≈ 10 GB (RGB+profundidad ~46 MB/s).

**Guion (29 pasos, ~3,5 min).**

| # | Paso | Duracion |
|---|------|----------|
| 1 | Siéntate recto (prep) | 6 s |
| 2 | Centro quieto (base) | 10 s |
| 3-6 | Giro maximo izquierda / centro / giro maximo derecha / centro | 12+4+12+4 s |
| 7-18 | Intermedios gateados 35° izq, 35° der, 25° izq, 25° der, 15° izq, 15° der, con centro entre cada uno | hold 8 s en banda, max 30 s |
| 19-24 | Pitch arriba/abajo y roll izq/der, con centro entre cada uno | 8+4 s cada uno |
| 25-27 | Cerca (~30 cm), lejos (~80 cm), centro final | 8+8+8 s |

Los intermedios estan **gateados**: la cuenta atras solo avanza con la cara
dentro de la banda (objetivo ±6°); el signo de izquierda/derecha se aprende de
los pasos de extremo (mediana del yaw sostenido). Sin senal, el tiempo se pausa.

**Criterios de aceptacion de una sesion de referencia (escritos antes de medir).**

1. Los 29 pasos completan sin avisos (ningun paso gateado agota su maximo).
2. En el replay, el paso 2 (centro) sostiene |yaw| <= 3°.
3. El replay cumple los criterios de la seccion 21 (determinismo y fidelidad).
4. La sesion se reproduce con `--replay` sin sensor y con el mismo resultado de
   deteccion que en la grabacion en vivo.

**Verificado.** Compilacion de la solucion en Release y suite de tests OK.
Pendiente de prueba con Eduard: grabar la primera sesion real (luz buena y luz
mala) y medir contra ella los criterios de la Vía B (§19/§20: yaw sostenido
>=35° en el extremo, MAE por bines sin empeorar el centro, salto <=2° al cruzar
el corte).

## 24. Primera grabacion de referencia guiada (luz buena): verificacion de los gates (15-12-2026)

**Sesion.** `referencia_luzbuena_2026-12-15_120320.skrec` — 14.606.050.852 bytes
(~14,6 GB), 12:03:20–12:08:46 (5 min 26 s), RGB+profundidad @30 fps, solo luz
buena; la de luz mala queda pendiente. Grabada con el host en vivo con sensor
(PR #36). El .skrec contiene solo frames crudos (§21): las poses se recalculan
en el replay. Duro mayor que el estimado de §23 (~3,5 min / 10 GB) porque los
gates agotaron su maximo y alargaron la sesion.

**Metodo de verificacion.** Replay sin sensor (`Simtrack.KinectHost.exe
--replay=... --log=...`) con pose a 1 Hz (315 muestras): `tools/replay_pose_log.txt`
(crudo) y `tools/replay_yaw_series.csv` (parseado). Contraste con la curva §20 y
el guion §23.

**Hechos.**

1. **Arranque limpio — no hay contaminacion.** Los primeros ~27 s leen
   yaw/pitch/roll ≈ 0,0° (|yaw| <= 0,4°) tras el recentrado. La grabacion
   comienza con el host recién iniciado y los filtros de cero: no hay estado
   residual de sesiones anteriores. Criterio §23.2 (centro |yaw| <= 3°) cumplido.
2. **Los extremos leen 14–22,8°.** En los pasos de giro maximo la 2D marca
   13,9–17,8° y el maximo sostenido es 20,7–22,8° (~10 s) — coherente con §20
   (GT 30–35° → 2D ~10,6°; GT 35°+ → ~8,9°). El usuario giro ~35–40° reales.
3. **El gate 35° era inalcanzable.** Banda ±6° ⇒ rango exigido 29–41°; la 2D no
   paso de 22,8° ⇒ agotamiento garantizado (30 s). El gate 25° (19–31°) solo se
   rozó (meseta 20,7–22,8°); el 15° (9–21°) era alcanzable pero con vaiven.
4. **La duracion confirma los agotamientos.** El guion fijo de §23 suma 144 s
   (los pasos temporizados avanzan siempre); la sesion duro 326 s ⇒ ~182 s
   restantes en los 6 pasos gateados ≈ 6 × 30 s: prácticamente todos los gates
   agotaron su maximo (como mucho un hold borderline). Criterio §23.1 ("sin
   avisos") NO cumplido: la pantalla final debia mostrar avisos "no se alcanzo
   el rango antes del maximo".
5. **Perdida de cara en los extremos.** 221 eventos `noface` en el replay
   (perfil a yaw extremo → YuNet/LBF pierden la cara): la pose se degrada justo
   donde el gate la necesita; afecta tambien al futuro banco de landmarks.
6. **El .skrec esta intacto y es reproducible**: replay completo (315 s), salida
   0, fps 26–28, sin crashes → valido como referencia (entrada cruda para Vía B
   offline, regla 0c).

**Conclusion.** Los grados que fallaban **no eran contaminacion de antes**: la
causa es el colapso de la 2D por encima de ~25–30° (§20) + el vaiven en el
extremo + la perdida de cara. El gate comparaba el yaw fundido de la app
(retenido adicional menor). Con el pipeline 2D actual los objetivos 35°/25° del
guion no son alcanzables; el 15° es inestable.

**Acciones derivadas.**

- Guion guiado: bajar los objetivos gateados a <=20° (donde la 2D es fiable,
  §20), o gatear sobre yaw PnP calibrado (Vía B), o volver los gates
  informativos (no bloqueantes). Decidir despues de la sesion de luz mala
  (mismo guion; si se cambia el guion, regrabar luz buena tambien).
- La Vía B hibrida queda reforzada: la 2D solo es util hasta ~20–25° y los
  extremos exigen PnP (consecuencias §20). Esta grabacion es el primer banco
  limpio y reproducible para ello.
- Pendiente: grabacion de luz mala con el mismo guion.

**Nota de cambios sin documentar antes.** La PR #35 (quitar la doble conversion a
grados en la confianza por eje qPitch/qRoll, 753fc19) no tenia seccion propia:
afecta solo a la confianza por eje del paquete de pose, no al yaw emitido; las
mediciones de §19-§20 no se ven afectadas.

## 25. Reset total por grabacion y gates alcanzables (auditoria PR #36, 15-12-2026)

Correcciones pedidas en la auditoria de la captura guiada ANTES de grabar la
sesion de luz mala, mas la regla nueva de reset total. Todo en la app instalada
(Program Files); el portable `_publish` no se usa.

**Regla de reset total (nueva, decide Eduard).** Cada grabacion de referencia
parte de cero: los .skrec guardan frames crudos y las poses se recalculan en
replay, pero los ajustes persistidos, la baseline/recentrado, la focal y el
estado de los filtros SI arrastran error entre sesiones. El resultado debe
depender solo de esa grabacion. Implementado:

- `PoseFusion.Reset()`: olvida suavizado, baseline, recentrado y velocidad; la
  primera muestra posterior vuelve a capturar la baseline desde cruda (centrada).
  Se invoca en `BridgeService.BeginReferenceRecording` (fusion de Kinect).
  Tests nuevos en Simtrack.Tests (7 checks).
- El puente se reinicia para grabar (proceso nuevo, filtros del host limpios) y
  ahora se le fuerza `--auto-focal` en toda grabacion de referencia: la focal
  persistida no interviene; se recalcula desde la profundidad de la sesion.
- El recentrado nuevo al centro ya existia en la fase de preparacion
  (`Recenter("Captura de referencia")` tras 3 s de senal).

**Gates intermedios alcanzables.** El guion gateaba 35°/25°/15° absolutos
(±6°) sobre el yaw fundido 2D, que colapsa sobre ~25-30° (§20, confirmado en
§24: extremo sostenido maximo 22,8°). Ahora los intermedios se gatean por
FRACCION del extremo que la propia senal alcanza en los pasos de giro maximo
de la misma sesion (mediana de las muestras sostenidas, umbral 8°):

- 75 % del extremo (≈ el objetivo fisico de 35°), 50 % (≈ 25°), 30 % (≈ 15°),
  cada lado con su signo aprendido en los pasos 3-6.
- Banda escalada: ±clamp(0,35·objetivo, 3°, 6°) — exige proporcionalmente en
  los intermedios altos y no afloja de mas cerca del centro.
- Si un giro maximo no produce mediana fiable (<=8°), se usa un extremo por
  defecto de 20° (orden de magnitud de la senal en extremos reales, §24).

Con esto los seis gates pasan a ser alcanzables por construccion (el objetivo y
la senal del gate estan en la misma unidad) y el criterio 1 de §23 ("los 29
pasos sin avisos") deja de nacer incumplido.

**Consecuencia para las referencias.** La sesion de luz buena de §24 se grabo
con el guion ANTIGUO (objetivos fijos). Su banco crudo sigue valido como
entrada de desarrollo (los frames no dependen del guion), pero la luz mala se
grabara con el guion nuevo; si luego se quiere simetria perfecta de guion, la
luz buena se regraba. Decidido por Eduard al grabar.

**Umbral de disco.** La grabacion ahora se bloquea por debajo de 12 GB libres
(antes solo 4 GB): una sesion son ~10-15 GB y con 5 GB libres la sesion podia
llenar el disco a mitad e invalidarse. El aviso naranja de <12 GB ya existia.

**devtools.flag.** El codigo solo miraba `%LocalAppData%\Simtrack`; ahora
tambien junto al ejecutable, alineado con lo documentado (junto a la app o en
%LocalAppData%\Simtrack).

**Pendiente tras esto.** Grabar la luz mala con el guion nuevo (reset total
automatico al pulsar el boton) y volver a evaluar el criterio §23 sobre esa
sesion.

## 26. Bloqueos de captura 32-35: tilt real, IR sin profundidad, replay RGB/IR y verificacion de grabacion (auditoria, 15-12-2026)

Cuatro bloqueos de la auditoria que impedian grabar la luz mala con fiabilidad.
Rama `mejoras/bloqueos-captura-32-35`. Criterio escrito antes de medir en cada
uno; una variable por eje.

### 26.1 Bloqueo 32 - la lectura de tilt estaba mal (P/Invoke roto)

**Sintoma.** `FreenectHost.GetTilt()` declaraba `int freenect_get_tilt_degs(IntPtr dev)`,
pasando el puntero del *dispositivo* donde la API espera el puntero del *estado
de tilt*, y leyendo un `int` donde la funcion devuelve un `double`. El valor
leido empiricamente era 0, y como 0 cae dentro del rango valido `[-27, 27]`, se
aceptaba como si fuera real.

**Forense de la sesion de luz buena (§24).** La cabecera del `.skrec` de luz
buena lleva `tilt = 0`; `kinect_angle.txt` guardaba `-5` (escrito el 14/12) pero
no se uso; `kinect.log` registra `Motor: angulo real 0 grados`. Es decir: la
lectura rota devolvio 0, se acepto, y ese 0 se uso a la vez para la compensacion
en vivo y para la cabecera del `.skrec`. **Consecuencia:** en vivo y en replay se
compensaron los dos con tilt 0, asi que son internamente consistentes; si el
angulo real del motor en esa sesion no era 0, ambas llevan el mismo desplazamiento
constante no compensado, que queda en buena parte absorbido por la linea base de
reciente. No se regraba luz buena (los frames crudos no se tocan, §22); se documenta.

**Arreglo.** Cadena correcta de libfreenect: `freenect_update_tilt_state(dev)` ->
`freenect_get_tilt_state(dev)` (devuelve `IntPtr` del estado) ->
`freenect_get_tilt_degs(state)` (devuelve `double`). Se verifico que el
`freenect.dll` vendorizado exporta las tres funciones (busqueda ASCII en las tres
copias: `Simtrack.Kinect\bin`, `deps\lib`, `vendor`). `GetTilt()` ahora devuelve
`double.NaN` cuando no hay dispositivo o no hay estado, en vez de 0. Todos los
consumidores tratan el NaN:

- Arranque: solo usa el angulo leido si `!IsNaN` y esta en `[-27, 27]`; si la
  lectura no es fiable, cae al ultimo angulo guardado y lo registra.
- Grabacion: cabecera con el tilt leido; si es NaN, cabecera con 0 y aviso en log.
- `ApplyAngleDelta`: la base pasa a ser el angulo actual del motor, y solo se
  sobrescribe con la lectura si no es NaN. Antes un NaN convertia la base en
  `int.MinValue` y mandaba el motor a -27.

**Neutralizacion sin regrabar.** La luz buena sigue valiendo: en vivo y replay
usaron el mismo tilt (0), la reproduccion es fiel a la captura. El arreglo garantiza
que las *proximas* grabaciones lleven el angulo real del motor y que el replay lo
devuelva, de modo que la compensacion de pose en replay coincida con la de la sesion
en vivo. No hay offset nuevo que corregir en la luz buena; solo deja de propagarse un
0 falso.

### 26.2 Bloqueo 33 - IR sin profundidad tumbaba el proceso

**Sintoma.** En `KinectHost.cs` (~1436) la rama IR desreferenciaba `depth[i]` sin
comprobar que `depth` no fuera null. Con `--no-depth` a oscuras (IR automatico) o
con un replay sin profundidad, el bucle lanzaba referencia null y mataba el proceso.

**Arreglo.** La conversion de profundidad se envuelve en
`depthAvailable = depth != null && depth.Length >= 640*480`. Si no hay profundidad
no se calcula caja de cabeza; la pose cae a `TryEstimateGrayPlain` (degradada, no
silenciosa) y se registra en log como mucho cada 10 s: `IR sin profundidad: sin caja
de cabeza, pose degradada (TryEstimateGrayPlain)`. El flujo `depthOk ?
TryEstimateGrayRoi : TryEstimateGrayPlain` existente no cambia. `CentralDepthMm` ya
era null-seguro (devuelve 0 si `depth == null`), no requirio cambio.

**Verificacion.** La rama sin profundidad se alcanza con `--no-depth` + replay IR o
a oscuras; el proceso no debe caer y la pose debe quedar marcada como degradada por
el log, no en silencio. (Prueba de no-regresion en la sesion de luz mala.)

### 26.3 Bloqueo 34 - FakeNect no sobrevivia al conmutar RGB->IR

**Sintoma.** La cabecera `.skrec` guarda un solo tamano (640x480), pero los frames IR
del modo `IR_10_BIT` de libfreenect son 640x**488** (624.640 bytes), no 640x480. El
replayer comparaba todo frame IR contra `width*height*3`/`*2` de la cabecera, asi que
al conmutar a IR declaraba la sesion danada y terminaba.

**Arreglo.** El replayer infiere el alto IR del primer evento IR
(`_irHeight = length / (width*2)`), lo valida contra los IR siguientes y usa ese alto
para la longitud esperada. La propiedad `VideoHeight` devuelve el alto del frame
*actual* (IR -> `_irHeight`, RGB -> alto de cabecera), que es lo que el bucle del host
usa para convertir el frame. La rama RGB y la de profundidad siguen con el alto de
cabecera.

**Verificacion (test roundtrip, `Simtrack.Tests`).** Grabacion sintetica con
conmutacion RGB->IR->RGB->IR y profundidad antes de cada frame; se reproduce y se
comprueba: tamano exacto de fichero, tilt de cabecera conservado (-5,5), conmutacion
sobrevive (al menos 1 RGB y 1 IR entregados), contenido bit-exacto, alto por frame
correcto (488 en IR, 480 en RGB), EOF limpio. Ademas un `.skrec` antiguo solo
RGB+profundidad (sigue reproduciendo sin cambios), confirmando compatibilidad con
los ya grabados.

**Nota de robustez (CI).** El bucle de reproduccion del test reintenta hasta EOF en
vez de cortar en el primer `false`: `TryGetFrames` devuelve false sin EOF cuando la
profundidad que acompana al video tiene mas de 500 ms (la misma regla de frescura
del sensor vivo). Con discos lentos el dt grabado entre el evento de profundidad y
el de video puede superar ese umbral y el frame se descarta, igual que en vivo; el
test lo tolera y exige EOF, no un conteo exacto. asi fallo CI en el push de la PR
(run 49536895642: 0 frames, sin EOF) mientras el run identico anterior pasaba.

### 26.4 Bloqueo 35 - la captura guiada podia anunciar «COMPLETADA» sin .skrec

**Sintoma.** `ReferenceCaptureWindow` anunciaba «GRABACION COMPLETADA» al terminar el
guion aunque el `.skrec` no existiera o estuviera vacio, porque `Finish()` leia el
tamano pero no lo validaba.

**Arreglo.** Doble verificacion:

- **Durante la grabacion** (`CheckRecordingGrowth`, cada 2 s): si el `.skrec` no
  aparece 45 s despues del inicio, o deja de crecer 10 s seguidos, se aborta con
  mensaje en pantalla («sesion invalidada»). Si no se puede comprobar (excepcion de
  disco), no interrumpe.
- **Al terminar** (`Finish()`): si el fichero no existe o pesa 0, la fase pasa a
  `Failed` y se muestra «GRABACION FALLIDA» en rojo con la ruta y el aviso de que la
  sesion NO vale; no se anuncia completada. Si existe pero pesa menos de ~500 MB
  (una sesion completa son ~10-15 GB), se anade una advertencia de archivo sospechosamente
  pequeno pero si se completa.

**Criterio.** La ventana solo puede anunciar «COMPLETADA» habiendo un `.skrec` que
existe, pesa >0 y crecio durante la grabacion; en cualquier otro caso lo dice en
pantalla y no completa.

### 26.5 Estado tras esto

Build de la solucion en Release: 0 errores (quedan 2 avisos preexistentes de
nullability en `IrMarkerDetector.cs`, ajenos a estos cambios). Suite de tests: todos
OK, incluidos los nuevos del roundtrip `.skrec`. Pendiente: grabar la luz mala con el
guion nuevo y evaluar el criterio §23; despues Via B (hibrido 2D/PnP) sobre luz buena
y luz mala. El yaw seguira sin resolverse hasta la prueba del espejo en Assetto Corsa
con yaw maximo sostenido anotado en PRUEBAS.

## 27. Via B: validacion offline del hibrido 2D/PnP (datos pregrabados)

**Diseno (§19-§20).** Hibrido: por debajo del corte, yaw 2D; por encima, PnP
corregido (recalibrado con nudos con signo contra UPNA), mezclado con smoothstep.
Nunca PnP crudo (§19). Herramientas: `tools/Analyze-ViaB.ps1` y
`tools/Analyze-ViaB-Triggers.ps1` (8 variantes: disparo Mag/Dis × cortes). Los
criterios de aceptacion C1-C7 se escribieron antes de medir (van en la cabecera de
`Analyze-ViaB-Triggers.ps1`).

**Datos y caveat.** Bines UPNA (`multi_eval_upna_full.csv`, ~48k frames, 14 nudos)
y la sesion antigua `docs/mediciones/saturacion_yaw_serie.csv`. Segun §22 la sesion
antigua NO es referencia (PnP inestable: +28,7° en QUIETO frontal), asi que sus
resultados por segmento (C5-C7) son solo indicativos; el criterio definitivo son las
grabaciones de la seccion 23.

**Resultado UPNA (C1-C4).** El hibrido reduce el MAE en los bines extremos: -35°
pasa de 22,7 (2D) a 4,9-8,2 en las variantes que sostienen C6; +30° de 22,1 a
8,0-10,2. El MAE global (C4) no se degrada (3,17-3,33 vs 3,26 del 2D puro). C1
(centro) y C2 (medio 20-25°) las pasa Dis 20/35. C3 (extremo >=30°) la falla todas
las variantes por el termino «<= 2D - 8°» en el bin -30, donde el MAE de 2D es solo
10,0: el criterio esta mal calibrado para ese bin y hay que reescribirlo antes de
medir sobre la seccion 23.

**Resultado sesion (C5-C7).** C5 (|media| QUIETO <=5°) la pasan todas salvo Dis 8/18
(6,6°). C6 (EXTNEG 43-49 s media <=-30°) la pasan Dis 12/25 (-31,4), 10/22 (-32,1) y
8/18 (-32,6). C7 (salto maximo entre frames consecutivos <= 2D puro +2°, o sea
<=16,4°) la fallan todas (41,5-48,6°): el disparo se conmuta cuando el PnP corregido
vaivia. Dada la inestabilidad de PnP de la sesion antigua (§22), estos saltos estan
probablemente exaggerados por datos no-referencia y han de re-medicirse sobre las
grabaciones de la seccion 23 antes de sacar conclusion.

**Conclusion.** El hibrido mejora el yaw extremo a coste global ~0. Los problemas
visibles (C7 continuidad, C3 calibracion) son en parte artefacto de datos no-
referencia y de un criterio mal calibrado, no necesariamente del diseno. Segun
§26.5 la forma final de la Via B se mide sobre luz buena + luz mala (seccion 23) y se
resuelve con la prueba del espejo en Assetto Corsa; implementar en el host antes de
tener datos limpios es prematuro. **No se ha tocado codigo del host en esta seccion**;
las herramientas offline quedan como arnes de validacion.

## 28. Plugin de Amethyst/K2VR para el tracker externo (2026-12-17)

- `amethyst/plugin_SimtrackBridge` implementa `IServiceEndpoint` del contrato
  `Amethyst.Plugins.Contract` 1.3.0 (net8.0, x64): en cada `Heartbeat()` lee
  `Host.GetHookJointPose()` (posicion + cuaternianion de la cabeza) y envia por
  UDP 48 bytes a 127.0.0.1:4247: x, y, z (m, Z negada por la convencion
  OpenVR) y yaw, pitch, roll (rad) descompuestos del cuaternion con la misma
  formula que el plugin OSC oficial de Amethyst. El receptor de Simtrack
  (`ExternalPoseReceiver`) ya admite ese formato (unidades m/rad por defecto),
  asi que no hace falta tocar la app.
- Configuracion por clave del plugin (`host`, `port`) con valores por defecto;
  sin interfaz de ajustes. Aviso en el log si no hay nada escuchando.
- **Verificado**: compilacion en CI (job `amethyst-plugin` de build.yml,
  0 errores) y en local contra el paquete NuGet; el ensamblado generado es
  `plugin_SimtrackBridge.dll` (13 KB, sin dependencias bundladas: el contrato
  lo aporta Amethyst).
- **Pendiente de prueba en vivo**: la cadena completa Amethyst + sensor
  (Kinect v2/360 u owoTrack) -> plugin -> Simtrack.Bridge -> juego requiere
  hardware que no esta en el PC de desarrollo (ahi solo hay Kinect v1, que
  Amethyst no usa directamente). Hasta entonces, la conversion de ejes y la
  latencia del plugin no estan medidas; si algun eje sale invertido en el
  juego, se corrige con los ajustes de inversion de ejes de Simtrack.Bridge.

## 29. ROI con seguimiento para YuNet: fase 1 detras de `--roi` (2026-12-17)

Implementacion de la fase 1 de `docs/ADAPTIVE_TRACKING_KINECT_V1.md`
(pendiente 10 de CAMBIOS): `RoiTracker` (logica pura, con tests) + ruta de
deteccion por recorte en `RgbHeadPose.TryEstimateYuNet`, desactivada por
defecto y activada con `--roi` en el host.

- Diseno: la ROI es una ventana de busqueda en coordenadas GLOBALES del frame
  (640x480). El rastreador suaviza centro y tamano de la caja (EMA), estima la
  velocidad por EMA y predice la caja del frame siguiente con margen que crece
  con la velocidad y con los frames perdidos; el ROI se recorta al frame y, si
  queda casi tan grande como el frame (>90 %), no se usa. La pose y los
  landmarks se calculan SIEMPRE en coordenadas globales: la ROI solo decide
  donde buscar, no transforma la salida.
- Respaldo global: si la busqueda en ROI no encuentra cara, o el estado esta
  rancio (>3 frames sin actualizacion) o perdido (>4 frames), se ejecuta la
  ruta historica de frame completo; tras MaxMissed el estado se invalida.
- Telemetria: campo `roi=` (porcentaje de frames con busqueda en ROI) ademas
  de los contadores RoiFrames/GlobalFrames/RoiMisses/Updates del rastreador.
- Tests: 10 casos nuevos en Simtrack.Tests (prediccion, cobertura de la caja
  anterior, recorte al frame, rancio, perdidos, deshabilitado, caja invalida,
  contador); suite completa 134/134 OK.

### Metodo de medicion (A/B por replay, sin sensor disponible)

El sensor Kinect v1 no estaba disponible en el momento de la medicion
(`freenect_open_device` fallo con -12), asi que la comparacion se hizo con el
protocolo de la propuesta: la misma sesion `.skrec` grabada
(`referencia_luzbuena_2026-12-15_120320.skrec`, RGB + profundidad, 640x480,
9741 frames de video) reproducida con el mismo binario: una vez sin `--roi`
(base) y otra con `--roi`. La reproduccion va al ritmo real de la grabacion
(~30 fps, ~5,5 min por pasada). Se comparan: telemetria agregada (fps,
noface, det50/95, `roi=`), error de reproyeccion por frame (via
`--roi-debug`) y poses crudas/filtradas del rawlog.

### Hallazgos del desarrollo (importan para el diseno final)

Con `--roi-debug` (CSV: ROI usada, caja global seleccionada y error de
reproyeccion por frame) se midieron tres disenios sucesivos sobre la misma
sesion (20-25 s por pasada):

1. **Recorte estirado a 416x312** (primer intento): la cara se deformaba
   (el recorte 197x227 no tiene la relacion 4:3 de YuNet) y el detector
   devolvia cajas holgadas (193 px de alto para una cara de 133). Error
   mediano 10,7 px; 40 % de los frames por encima del gate de 9 px; casi
   ninguna pose publicada.
2. **Recorte a 4:3** (padding del lado menor): la deformacion desaparecía,
   pero la cara quedaba ~1,7x mas grande en la imagen que en el frame
   completo y YuNet segueda dando cajas holgadas: error mediano 8,8 px,
   9-40 % sobre 9 px segun el pasillo.
3. **Letterbox a la escala del frame completo** (diseno final): el recorte se
   escala con el mismo factor 416/640 que el frame completo y se centra en
   un lienzo 416x312, de modo que la cara conserva el mismo tamano en pixeles
   (~67 px) que ve YuNet en la ruta global. Con margen base 0,35: error
   mediano 7,4 px y 9,4 % sobre 9 px.

Sensibilidad al margen base del ROI (mismo diseno 3, 20 s por pasada):

| `--roi-margin` | n | err mediano | err p95 | err max | >9 px |
| --- | --- | --- | --- | --- | --- |
| 0,15 (ajustado) | 538 | 6,68 | 8,30 | 9,12 | 0,6 % |
| 0,35 | 554 | 7,36 | 9,20 | 10,18 | 9,4 % |
| 1,0 (holgado) | 558 | 7,26 | 8,99 | 10,15 | 4,7 % |
| ruta global (base) | 701 | 5,84 | 8,17 | 9,72 | 1,0 % |

Margin 0,15 queda como defecto: es el que mas se acerca a la ruta global y
el unico que no empeora el gate de 9 px (0,6 % frente al 1,0 % de la base).
Los margenes mayores meten mas fondo negro en el letterbox y YuNet responde
con cajas mas holgadas. El margen de velocidad/perdidos (2,5 px por px/frame
y 12 px por frame perdido) sigue cubriendo el movimiento rapido.

### Resultado del A/B completo

Pasada completa de cada rama sobre la misma sesion (342 s de reproduccion,
9741 frames), con medicion de CPU del proceso:

| metrica | base (sin `--roi`) | `--roi` |
| --- | --- | --- |
| CPU (media) | 162 % | 164 % |
| fps (media) | 29,31 | 29,25 |
| frames con `roi=` medio | 0 % | 98,8 % |
| rechazos noface (total) | 221 | 160 |
| rechazos por err >9 px (total) | 538 | 479 |
| rechazos por gate (total) | 37 | 12 |
| det50 / det95 (ms) | 3,34 / 4,25 | 3,20 / 4,43 |
| poses publicadas (rawlog) | 8945 | 9090 |

Lectura: la ruta ROI se usa en el 98,8 % de los frames, mantiene fps y CPU
(YuNet sigue llamandose una vez por frame a 416x312; el ahorro de CPU real
llegara en fase 2 con salto de frecuencia) y **mejora la retencion**: menos
noface (-28 %), menos rechazos por error (-11 %) y menos por gate (-68 %).

Equivalencia de pose (poses alineadas por marca de tiempo, 8843 pares;
ventana estable 120-240 s entre parentesis), |diff| en grados:

| eje | mediana | p95 | max |
| --- | --- | --- | --- |
| pitch | 0,16 (0,17) | 0,55 (0,59) | 0,95 |
| yaw | 2,51 (3,63) | 13,25 (15,62) | 40,90 (29,23) |
| roll | 4,00 (4,00) | 14,00 (13,00) | 61,00 (45,00) |

Pitch equivale; **yaw y roll difieren ~3-4 grados de mediana** incluso en
ventana estable: el recorte en letterbox cambia la deteccion de YuNet (caja
ligeramente distinta -> landmarks y PnP distintos) y el historial de
aceptacion (hint) tampoco es identico. No es un error de mapeo (pitch y el
centro de la caja coinciden), es la huella propia de otro input para YuNet.

### Decision

`--roi` queda **opt-in** (defecto apagado): la ruta global sigue siendo la
referencia de precision. La fase 1 deja la base puesta (rastreador con tests,
ruta de recorte con respaldo global, telemetria `roi=`, depuracion
`--roi-debug`, knob `--roi-margin=`) y documenta lo que falta para activarla:
fase 2 (salto de frecuencia de YuNet para el ahorro de CPU real), resolver la
diferencia de yaw/roll frente a la ruta global y validar en vivo con sensor
(esta medicion es por replay porque el Kinect v1 no estaba disponible).

## 30. Tracking adaptativo fase 2: predictores, estados y reacquisition (2026-12-17)

### Qué se implementó

Sobre la base de la fase 1 (PR #40), fase 2 de la propuesta:

- **Predictores intercambiables** (`--predictor=ema|alphabeta|kalman`):
  - `ema`: el de la fase 1 (referencia).
  - `alphabeta`: filtro alpha-beta (α=0,4, β=0,3) sobre centro + velocidad.
  - `kalman`: Kalman constante-velocidad de 8 estados
    `[cx,cy,vx,vy,w,h,vw,vh]` con medicion de `[cx,cy,w,h]`, implementado en
    logica pura (matrices planas, Gauss-Jordan 4x4 para la innovation).
- **Maquina de estados** `Searching → Acquiring → Tracking`, con `Uncertain`
  (perdida reciente) y `Lost` (perdida larga, busqueda global). Tres
  detecciones limpias consecutivas para pasar a `Tracking` (nada de saltar a
  una deteccion aislada).
- **Reacquisition progresiva**: tras `Lost`, el estado se acerca a la nueva
  deteccion una fraccion (`RecenterGain=0,5`) en vez de saltar; vuelve a
  `Acquiring` y necesita confirmar antes de `Tracking`.
- **Margen adaptativo**: crece con la velocidad (ya existia), las perdidas
  (ya existia) y el **cambio de escala** `|vw|+|vh|` (nuevo, `ScaleGainPx=3`).
- **Telemetria**: campo `est=` (S/A/T/U/L) en la linea de telemetry.
- 11 tests unitarios nuevos (estados, reacquisition progresiva, comparacion
  de predictores en sinteticos, margen de escala); suite completa en verde.

### Profiling de CPU (complemento de la fase 0)

Replay de 30 s midiendo el proceso host: completo 172 %, `--no-depth` 144 %,
`--ir-video` 170 %. La lectura ingenua senalaria que la profundidad cuesta
~28 puntos, pero el analisis estatico no lo cierra: en modo RGB el host no
ejecuta la conversion depthRaw/FindHeadBox (rama IR) y `CentralDepthMm` es
<1 ms. La varianza entre pasadas es de ~10 puntos, asi que la conclusion es
provisional: **YuNet+LBF+PnP son ~5 ms/frame (~6 % de la CPU) y el resto del
coste esta en la ruta de captura/conversion/CLAHE/GC**. Saltar la frecuencia
de YuNet (pendiente) ahorro pequeno; la palanca grande de CPU es la captura.

Nota de infraestructura: tres tests del protocolo `kinect:` fallan cuando la
maquina esta saturada (el job de replay de fondo compite por CPU) y pasan en
reproduccion limpia; son tests de timing, no regresiones.

### Comparacion de predictores (propuesta 3.3 / fase 2)

A nivel unitario (sinteticos deterministas, en la suite):

- Rampa limpia (+4 px/frame): **EMA y alpha-beta son ambos insesgados** — la
  velocidad de la EMA compensa su retardo de posicion en regimen permanente
  (premisa inicial del test corregida con la simulacion).
- Rampa con ruido determinista: alpha-beta mejora la **cola** del error de
  prediccion (p95 3,3 px frente a 4,5 px de la EMA).
- Inversion de direccion: la EMA es mas robusta (error medio 3,0 px frente a
  4,7 px de alpha-beta, que sobrepasa); ninguno domina.
- Kalman constante-velocidad: converge a <2 px en rampa constante.

A nivel de replay (misma sesion `.skrec`, `--roi --roi-debug`, primera
ventana de la grabacion; error de prediccion = distancia centro ROI
propuesto ↔ centro de la caja realmente detectada):

| predictor | pasadas | frames ROI | err pred med | err pred p95 | err pred max |
| --- | --- | --- | --- | --- | --- |
| ema | 35 s | 965 | 2,2 | 6,0 | 8,7 |
| alphabeta | 35 s | 995 | 2,5 | 6,4 | 10,5 |
| kalman | 35 s | 997 | **1,6** | **4,0** | 9,4 |

Ventana de 60 s (retencion, mismos frames de inicio):

| config | CPU | poses | rechazos err>9px |
| --- | --- | --- | --- |
| base (sin `--roi`) | 156 % | 1677 | 30 |
| `--roi --predictor=ema` | 168 % | 1580 | 135 |
| `--roi --predictor=alphabeta` | 149 % | 1604 | 118 |
| `--roi --predictor=kalman` | 168 % | **1640** | **46** |

Lectura: **Kalman es el mejor predictor en ambas pasadas** (error de
prediccion mas bajo y retencion casi igual a la base; en la ventana de 60 s
publica 1640 poses frente a 1580/1604 de EMA/alpha-beta). Mecanismo
consistente con la hipotesis de §29: mejor centro previsto → ROI mejor
centrada → cajas de YuNet mas ajustadas → menos estiramiento de LBF → menos
rechazos por error. La CPU de la ruta ROI sigue siendo ~12 puntos por encima
de la base (overhead del letterbox); el ahorro real requiere el salto de
frecuencia (pendiente) y la palanca grande esta en la captura (profiling
arriba).

### Decision

`--predictor=kalman` queda como **defecto de la ruta `--roi`** (la ruta sigue
opt-in por la diferencia yaw/roll de §29). Pendientes honestos: salto de
frecuencia de YuNet, resolver la diferencia yaw/roll, validar en vivo con
sensor y estudiar la ruta de captura como palanca de CPU.

## 31. Auditoría de captura (FASE 1 del plan maestro) y correcciones (2026-12-17)

Informe completo en `docs/AUDITORIA_CAPTURA.md` (diagrama del pipeline, doble
buffering, concurrencia, timestamps, profundidad, contradicciones, problemas
confirmados y riesgos, tests que faltan, orden de implementación). Resumen de
lo verificado y cambiado:

### Hallazgos confirmados por inspección (sin sensor)

1. **Tearing en el doble buffer**: con dos slots, el productor reescribe el
   slot que el consumidor lee en cuanto completa dos frames; con el consumo
   (~30-60 ms) superando un periodo de frame (33 ms), el consumidor podía leer
   un frame a medio escribir. Demostrable por la secuencia de locks.
2. **La profundidad obsoleta bloqueaba el RGB**: `TryGetFrames` devolvía
   `false` si la profundidad tenía >500 ms aunque el vídeo estuviera fresco →
   un glitch del stream de profundidad congelaba todo el tracking en silencio.
   Contra el criterio «la pérdida de profundidad no bloquea el tracking RGB».
3. **Carrera en el cambio de modo RGB↔IR**: `ApplyVideoMode` reasignaba los
   buffers bajo lock, pero el callback copiaba sin lock; un frame en vuelo
   podía ir al buffer viejo con la longitud del nuevo (921 600 vs 624 640 B).
4. **Contradicciones de documentación**: los comentarios de `FreenectHost`
   decían «profundidad desactivada por defecto» y «320×240 por defecto», pero
   el campo es `true` y se pide 640×480 (el README confirma el comportamiento
   actual). Unificados con código y README.

### Cambios implementados (mínimos y aislados)

- **Triple buffer con publicación atómica** (`FreenectHost`): tres slots por
  flujo, `Volatile.Write` del slot publicado, copia fuera del lock y verificación
  de vigencia (`_video[slot] == target`) que además cierra la carrera de cambio
  de modo. El tearing residual solo aparece si el consumidor se atrasa más de
  dos frames completos (~66-100 ms); se reevaluará en FASE 11 con profiling.
- **Profundidad opcional en la entrega** (`FreenectHost` y `SessionReplayer`):
  si falta o está vieja se devuelve el vídeo con `depth = null`; el host ya
  caía a Z por tamaño de cara. El arranque (`WaitForFrames`) ya no depende de
  la profundidad.
- **`--max-age-ms=`**: umbral de obsolescencia configurable
  (`FreenectHost.MaxAgeMs`, defecto 500 ms); el replayer usa el mismo valor.
- **Aviso de captura estancada**: tras 5 s sin frames nuevos, log cada 10 s
  (antes el fallo era silencioso para siempre).
- **`FreenectHost.cs` añadido al csproj de tests**: antes solo se compilaba con
  csc para el host; ahora la suite lo compila y el test de profundidad ausente
  es posible.

### Verificación

- Host (csc C#5) y tests (Roslyn) en verde tras los cambios.
- Suite completa: **152/152** (151 previas + 1 nueva: «captura: profundidad
  declarada pero ausente no bloquea el RGB» — sesión `.skrec` con cabecera de
  profundidad activada y sin eventos de profundidad; el replayer entrega los 3
  frames de vídeo con `depth = null` y llega a EOF; antes devolvía `false` en
  bucle).
- Replay de la sesión de referencia (9 741 frames) tras el cambio: sin
  regresiones en la ruta de entrega (la suite de protocolo `kinect:` pasa sin
  carga de fondo).

### Pendientes de FASE 1 (requieren sensor o más evidencia)

- Pruebas físicas: captura 30/60 min, interrupción/reanudación, pérdida de
  profundidad en vivo, tormenta de cambios RGB↔IR bajo carga.
- Timestamp nativo de libfreenect: semántica por validar (hoy la antigüedad es
  de llegada; la diferencia real de captura RGB↔depth sigue sin medirse).
- Contador de frames descartados por obsolescencia (mayor valor diagnóstico;
  cabe en un PR pequeño futuro).
- Recuperación/reapertura del dispositivo tras `freenect_process_events < 0`.

## 32. Verificación física de la captura: el sensor vuelve (2026-12-17)

Tras reiniciar el PC, el sensor Kinect v1 apareció pero **la cámara estaba
enlazada al driver Microsoft «Kinect for Windows Camera»** (servicio
`KinectCamera`, INF oem51-oem55 del SDK v1.6.0.476), no a libusbK/WinUSB.
Síntoma: `freenect_init` ve 1 dispositivo (`Freenect: dispositivos=1`) pero
`freenect_open_device` falla con `LIBUSB_ERROR_NOT_SUPPORTED` (-12): el
libusb-1.0.30 vendorizado necesita una interfaz WinUSB o libusbK en el
dispositivo, y el driver MS la tapa.

**Corrección (a instancias del usuario, con Zadig 2.9 portable)**: se reinstaló
el driver de la cámara con Zadig → el nodo vuelve a «Xbox NUI Camera» con
servicio `libusbK` (el INF `oem49.inf` de libusbK para `VID_045E&PID_02AE` ya
estaba en el almacén de drivers; Zadig lo volvió a aplicar). Nota operativa:
una actualización de Windows o una reenumulación puede devolver la cámara al
driver MS; la recuperación es repetir el enlace con Zadig (libusbK).

### Mediciones en vivo (sensor disponible)

- **Apertura**: `Freenect: dispositivos=1` → `video RGB 640x480 (921600 bytes)`
  → `Freenect abierto`. Telemetría `fps=30`, `prof=ok`, `dist=61`,
  `age50=6 ms`, poses fluyendo; el motor lee el tilt real (-26°).
- **Criterio «la pérdida de profundidad no bloquea el RGB»**: ejecución de 30 s
  con `--no-depth` → 30/30 poses, `prof=inestable`, Z por tamaño de cara. El
  tracking RGB sigue vivo sin profundidad (antes de la corrección de §31 esto
  habría congelado el bucle si la profundidad fallaba en vivo).
- **Soak de 5 minutos**: memoria de trabajo 101,5 → 103,8 MB (sin tendencia de
  fuga), handles 451-460, hilos 25-28, 291 líneas de telemetría (~1/s) sin
  cortes; ningún aviso de «captura estancada» ni excepción en el log.
- **Fix de mensaje** (descubierto en estas pruebas): el host anunciaba
  «Freenect abierto (RGB/IR + profundidad)» también con `--no-depth`; ahora el
  anuncio refleja el estado real de la profundidad.

### Sigue pendiente de FASE 1

Interrupción/reanudación del USB en vivo, tormenta de cambios RGB↔IR bajo
carga, capturas de 30-60 min, semántica del timestamp nativo y contador de
frames descartados por obsolescencia (§31).

## 33. FASE 2 del plan maestro: capa de asociación independiente (2026-12-17)

Primera entrega de la FASE 2 (separación detección/asociación): la selección de
cara deja de ser «la más cercana al hint o la mayor» y pasa por
`FaceAssociation.cs`, que combina distancia al hint normalizada por el tamaño
de referencia, consistencia de tamaño con la cara anterior y la confianza de
YuNet (columna 5, antes ignorada), con puertas duras de 260 px y de relación de
áreas [0.35, 2.8] y respaldo a la caja mayor. Auditoría completa de la ruta de
tracking en `docs/AUDITORIA_TRACKING.md`.

### Mediciones

- **Tests unitarios** (6 nuevos, candidatas sintéticas): sin hint → caja mayor;
  candidata única → esa; tamaño+confianza ganan a la cercana pequeña (el código
  viejo elegía la cercana); empate de distancia y tamaño → mayor confianza;
  puerta de tamaño penaliza escala erronea aunque sea la más cercana; todas
  fuera de la puerta de distancia → mayor. Suite: **158/158**.
- **Regresión por replay** (sesión de referencia, ventana de 75 s): host viejo
  vs nuevo con el mismo perfil — frames/poses 26/25, `err` 3-5, `prof=ok`,
  `dist=72`, `roi=0`, `est=-`, `age50/95` 6/7. En sesión de una cara la
  selección no cambia; la variación de `det50` (3.0→3.4 ms) es ruido de CPU.

### Pendientes registrados (AUDITORIA_TRACKING §4 y §7)

Puerta de distancia consciente de escala (T2), predicción de velocidad para el
hint de la ruta global (T1), consistencia de profundidad en la asociación (T3)
y prueba física multi-cara (requiere sensor y segunda persona).

## 34. FASE 2: hint con velocidad y puerta consciente de escala (T1+T2, 2026-12-17)

Cierre de dos huecos de la auditoría de tracking (`docs/AUDITORIA_TRACKING.md`):

- **T1 — `SpatialHint`**: el hint global ya no es el último centro plano; una
  EMA de la velocidad del centro (recortada a ±60 px por eje y frame) predice el
  centro del siguiente frame y se reinicia en pérdida de detección. Antes, en
  movimiento rápido el detector buscaba donde la cara estuvo, no donde está.
- **T2 — puerta consciente de escala**: la puerta de distancia de la asociación
  pasa de 260 px absolutos a `clamp(2.6 × tamaño de referencia, 260, 520)` px.
  Con caras cercanas (grandes) la puerta se relaja (antes cortaba la cara
  correcta en movimiento rápido); con caras lejanas se mantiene el suelo de
  260 px y mandan tamaño y confianza.

### Mediciones

- **Tests unitarios** (8 nuevos): puerta escalada deja pasar a la cara correcta
  en cara cercana (con 260 px absolutos quedaba fuera de puerta); cara pequeña
  conserva el suelo de 260 px; `SpatialHint`: primer centro en el centro,
  convergencia de la EMA al movimiento real, recorte por eje con saltos de
  300 px, reinicio tras pérdida. Suite: **166/166**.
- **Regresión por replay** (sesión de referencia, ventana de 75 s) con el
  binario de PR #45: mismo perfil que PR #44 — frames/poses 27-28, `err`
  3.9-4.4, `prof=ok`, `dist=72`, `roi=0`, `est=-`, `age50/95` 6/7.

### Pendientes registrados

Consistencia de profundidad en la asociación (T3), prueba física multi-cara y
validación física del `SpatialHint` en movimiento rápido real (el replay de
referencia es lento; el recorte a ±60 px/eje es conservador por diseño).

## 35. FASE 3: profundidad auxiliar con métrica de validez (2026-12-17)

Capa de estadística de profundidad nueva (`DepthStats.cs`, plan del repo
Fase 3): mediana + MAD sobre la región central facial (como siempre) más
**razón de validez** (muestras válidas entre los píxeles de la región). Con
validez < 0.10 la medida se descarta y la Z cae al respaldo existente (último
valor o tamaño de cara), que queda intacto. La telemetría publica `dval=`.

### Mediciones

- **Tests unitarios** (5 nuevos): región densa (mediana exacta, validez alta,
  MAD 0); región dispersa descartada por validez (1200 muestras en 120×120 =
  0.083 < 0.10); oclusión parcial (validez 0.5 conserva la medida); fuera de
  rango de cabeza descartado; región recortada por el borde mide sobre la
  región real. Suite: **171/171**.
- **Replay de referencia (75 s)**: `dval=0.94` en sesión limpia — la puerta de
  validez queda inactiva donde la captura es buena y el perfil no cambia
  (frames/poses 25-27, `err` 4-5, `prof=ok`, `dist=72`, `roi=0`, `est=-`).

### Pendientes registrados

Uso de la profundidad para escala/ROI «solo si mejora lo medido» (requiere A/B
en sensor físico), consistencia de profundidad en la asociación (T3) y prueba
física multi-cara.

## 36. Bloque de verificación física: USB y tormenta RGB↔IR (2026-12-17)

Pruebas con el sensor en vivo y el usuario manipulado el hardware (desenchufar,
tapar la lente, apagar luces). Dos hallazgos con código nuevo (PR #47):

### Interrupción/reanudación USB

- Antes: tras reconectar el cable no llegaban frames nunca (sin reapertura);
  con una reapertura intentada, el proceso moría en nativo (0xC0000005) por
  carrera entre `Reopen` y el hilo de eventos.
- Después (`FreenectHost.Reopen` + pausa de eventos + hilo único): reintento
  cada 5 s; medido en vivo: intento 3 (~13 s) reabre y las poses reanudan
  (28-31/s, `prof=ok`, `dval=0.74`) sin reiniciar.

### Tormenta RGB↔IR

- Tapado: `br=2-4` < 18 → conmuta a IR en 1,5 s; tracking sigue en IR.
- Destapado: vuelta a RGB verificada en vivo. Umbral `ir>70` medido como
  dependiente del ambiente: `ibr=24-25` en habitación LED (luces encendidas y
  apagadas: el IR ambiente no reacciona a la luz visible) y `ibr=104` en otra
  ejecución → sonda RGB cada 20 s (frame estabilizado 250 ms: el primero viene
  a negro, medido `br=1`) con dos lecturas > 18 como vuelta a RGB.
- Telemetría nueva `br=`/`ibr=` para auditar sin repetir pruebas físicas.

Suite: 171/171 (sin tests unitarios nuevos: el comportamiento es nativo; la
evidencia es la medición en vivo de arriba). Pendientes que siguen: capturas
30-60 min, timestamps nativos, A/B de profundidad para escala/ROI, prueba
multi-cara.

## 37. Fase 4 slice 1: perfiles de comportamiento (2026-12-17)

`TrackingProfile.cs` (perfiles `precision`/`extended` del plan, fase 4) y flag
`--profile=` del host. `precision` = defaults medidos (margen 0.15, Kalman,
sin global programada); `extended` = margen adaptativo más amplio, más
tolerancia a pérdida/rancio y global programada cada 30 frames
(`GlobalSearchEveryFrames`). Sin flag, el comportamiento de referencia no
cambia.

- Tests: 7 nuevos (perfil desconocido, igualdad de `precision` con defaults,
  margen/cadencia de `extended`, ROI más amplia con igual detección, global
  programada en la cadencia). Suite: **178/178**.
- Replay de referencia (75 s) con defaults: perfil idéntico al establecido
  (frames/poses 26/26, `err` ~5, `prof=ok`, `dist=73`, `roi=0`, `est=-`,
  `dval=0.93`).

Pendiente de Fase 4: A/B físico `extended` vs `precision`, máquina de estados
y preview visibles.

## 38. Fase 4 slice 2: motivos y contadores del rastreador (2026-12-17)

`RoiTracker.LastGlobalReason` (motivo del último fallo de predicción) y
contadores `Misses`/`Reacquires`; la telemetría publica `g=`, `m=`, `r=` y
`gr=` y el parser los expone. Tests (4): motivos sin cara/éxito/`lost` y
conteo de reacquisition. Suite: **182/182**. Replay (75 s, ROI apagada):
`g=0;m=0;r=0;gr=-`, perfil idéntico al establecido.

Pendiente: preview visible (slice 3) y A/B físico de perfiles.

## 39. Fase 4 slice 3: overlay de diagnóstico en el preview (2026-12-17)

`ComposePreview` dibuja (solo con cliente de preview): rectángulo de ROI
amarillo (`RoiTracker.LastRoi*`), cruz magenta del centro predicho y banda
oscura con `est <estado>  roi <W>x<H>  <motivo>  g= m= r=`. El fondo oscuro
corrige texto blanco ilegible sobre ventanas claras (visto en replay).
`SIMTRACK_PREVIEW_SNAPSHOT_EVERY=1` reescribe el snapshot por frame para
verificación.

- Verificación con replay `--roi --preview --preview-snapshot=` y cara
  detectada: overlay `est T  roi 230x173  -  g=1 m=0 r=0`, rectángulo y cruz
  visibles; perfil intacto (frames/poses 27/27, `prof=ok`, `roi=100`,
  `est=T`, `dval=1.00`).
- Snapshot por defecto sigue escribiéndose una sola vez (sin regresión).

Pendiente: A/B físico de perfiles (slice 4).

## 40. Fase 4 slice 4: A/B físico de perfiles (2026-12-17)

Sensor en vivo, dos corridas del host instalado con `--roi` y perfiles
diferentes, mismos movimientos guiados (quieto, giros rápidos de cabeza,
cubrir la cara 2 s, brazo cruzando la cara, quieto):

- `precision` (50 s): `est=T` todo el periodo; `m=0 r=0 g=1`; poses 9-23 por
  ventana de 31 frames (las caídas coinciden con los giros: el detector sigue
  la cara pero el gate de error rechaza poses); `gate=0`.
- `extended` (60 s): global programada activa (`g=84`), pérdidas absorbidas y
  recuperadas (`m=80 r=3`, `est=T` todo el periodo, incluido cubrir la cara);
  `roi=94-95` (el global programado es la fracción esperada); poses 21-30;
  `gate=0` (sin falsas asociaciones).

Lectura honesta: `extended` muestra el comportamiento previsto del plan
(global programada + recuperación tras pérdida sin falsas asociaciones).
`precision` no llegó a perder el rastro en esta sesión, así que la diferencia
de pérdidas bajo estrés no quedó aislada: haría falta una corrida donde
`precision` pierda (giros más extremos sin cubrir la cara) para medir el
criterio completo del plan (§9). Queda registrado como pendiente.

Logs: `_tools/roiprobe/ab_prec.log`, `ab_ext.log`.

## 41. Riesgos 5-6: timestamps nativos y pérdida de frames (2026-12-17)

Medición del timestamp nativo del callback de libfreenect (unidad 1/30 µs,
delta 1 000 143 por frame) y del ritmo real por callback: **~15 fps por flujo
con la profundidad activada** (deltas 66-67 ms; el `fps=` del host miente porque
consume el último slot publicado). `FrameLossDetector` con periodo 66 ms, jitter
≤1,5 periodos ignorado y patrón duplicado (hueco 0 + 2 periodos) ignorado.
Telemetría `df=`/`nl=`.

- En vivo (20 s, `--roi`): `df=28` estable en ventanas consecutivas (estancamiento
  de arranque, sin crecimiento) y `nl=0`; perfil intacto.
- Suite **190/190** (8 nuevos: primer timestamp, cadencia, jitter 40 ms, hueco
  100 ms = 2 perdidos, cuenta hacia atrás, duplicados 0/+66 ignorados, salto de
  2 periodos sin duplicado sí cuenta).

Limitación documentada: si un flujo llegara a 30 fps el detector subcontaría
pérdidas simples de un frame (AUDITORIA_CAPTURA §16).
