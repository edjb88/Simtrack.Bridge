# Datos crudos de mediciones

Ficheros de sesiones reales del 2026-12-14 en el PC de desarrollo (Kinect v1,
misma máquina) y del banco UPNA (corrida completa de los 120 vídeos). Son datos
de **una sesión o corrida por experimento**, no de todas las condiciones de
`PRUEBAS.md` §2 (gorra/contraluz siguen sin medir; gafas + barba medido en la
sesión de saturación del 15-12-2026, sección 19). Se guardan para que las
conclusiones de PRUEBAS.md se puedan reproducir.

| Fichero | Qué es | PRUEBAS |
| --- | --- | --- |
| `pnp_ab.csv` | rawlog de 12 columnas del host (1280 frames, ~45 s): yaw 2D, pitch/roll PnP, calidad, ancho de cara, yaw PnP, PnP ponderado y errores. | §5 y §16 |
| `landmarks.csv` | 68 landmarks LBF por frame de la misma sesión (1282 frames): `ms;ok;faceX;faceY;faceW;faceH;x0;y0;...`. | §5 y §16 |
| `filt_ab3.csv` | rawlog de 18 columnas (1245 frames): crudo, PnP/alternativo, salida Euler y cuaternión. | §6 |
| `ir_markers.csv` | markerlog IR de 30 s sin clip (811 frames). | §9 |
| `ir_lbf.csv` | landmarklog IR (120 frames) para la prueba ONNX en infrarrojos. | §10 |
| `onnx_lbf.csv` | landmarklog RGB (150 frames) para la prueba ONNX en color. | §10 |
| `soak.csv` | muestreo del soak de 9,8 min (cada 15 s): memoria, handles, CPU, reinicios y tamaños. | §11 |
| `focaldisp.txt` | log del host con 100 s de `--auto-focal` (7 lotes con su dispersión). | §15 |
| `upna_baseline.csv` | resumen agregado de la corrida completa UPNA (120 vídeos, 36.000 frames): MAE/sesgo/RMSE por eje y frames. Se deriva de `multi_eval_upna_full.csv`, no es una sesión Kinect. | §18 |
| `saturacion_yaw_raw.csv` | rawlog de 18 columnas de la sesión de saturación (1442 frames, 60 s, gafas + barba): crudo, PnP/alternativo, salida Euler y cuaternión. | §19 |
| `saturacion_yaw_serie.csv` | serie analizada de la misma sesión (7 columnas `ms;yaw2d;yawpnp;pitch;roll;calidad;reprojerr`), generada con `tools/Analyze-Saturacion.ps1`. | §19 |
| `saturacion_yaw_landmarks.csv` | landmarklog LBF de la misma sesión (1802 frames, `ticks;ok;faceX;...` o `ticks;0` sin cara): se usa para el % de detección. | §19 |

Para regenerarlos: host con `--rawlog`, `--landmarklog`, `--ir-markers
--markerlog` o `--auto-focal` (ver README) y `tools/Test-Soak.ps1`. La serie de
saturación se regenera con `tools/Analyze-Saturacion.ps1 -RawLog ... -LandmarkLog ...`. El resumen
UPNA (`upna_baseline.csv`) se agregua de `multi_eval_upna_full.csv` (columnas
`err_*` y `pnp_yaw`, parseo con cultura invariante); la corrida completa se
reproduce verificando la copia del banco con `tools/Get-Upna.ps1` y siguiendo los
pasos de PRUEBAS.md §18. El método y la lectura de cada experimento están en la
sección de PRUEBAS.md indicada.