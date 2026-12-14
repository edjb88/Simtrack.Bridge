# Tabla de pruebas y mediciones

Estado de las pruebas de calidad (P2 del informe). Rellena la tabla en cada
condición y guarda los CSV si quieres comparar versiones.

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
