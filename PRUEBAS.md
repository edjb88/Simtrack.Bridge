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
