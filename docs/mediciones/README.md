# Datos crudos de mediciones

Ficheros de sesiones reales del 2026-12-14 en el PC de desarrollo (Kinect v1,
misma máquina). Son datos de **una sesión por experimento**, no de todas las
condiciones de `PRUEBAS.md` §2 (gafas/barba/gorra/contraluz siguen sin medir).
Se guardan para que las conclusiones de PRUEBAS.md se puedan reproducir.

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

Para regenerarlos: host con `--rawlog`, `--landmarklog`, `--ir-markers
--markerlog` o `--auto-focal` (ver README) y `tools/Test-Soak.ps1`. El método y
la lectura de cada experimento están en la sección de PRUEBAS.md indicada.
