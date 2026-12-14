# Estado frente al informe `Simtrack-Bridge-fallos-y-mejoras.md`

Fecha: 2026-12-14. Rama `master` (y `mejoras/kinect-pose`).
Hecho = implementado y compilado; probado cuando se indica.

## P0 · seguridad y robustez

| # | Punto | Estado |
| --- | --- | --- |
| 21 | UDP 4247 en 0.0.0.0 sin autenticacion | **Hecho**: solo 127.0.0.1. Probado con `Get-NetUDPEndpoint`. |
| 22 | Poses no finitas/extremas | **Hecho**: validacion en receptores y `PoseFusion` (NaN se descarta, rangos se recortan) y clamp antes del `(float)` en `FreeTrackWriter`. |
| 23 | Unidades del tracker externo poco claras | **Hecho**: ajustes explicitos `ExternalPositionUnit` (m/cm) y `ExternalAngleUnit` (rad/deg) en PROBAR; probado 0.10 m / 0.70 m / 20 grados. |
| 40 | Clon limpio no compila | **Hecho**: `tools/Get-Deps.ps1` + pasos en README; el SDK de Kinect y freenect/libusb quedan documentados (no redistribuibles o a compilar). |
| 41 | Sin licencia | **Hecho**: `LICENSE` MIT + lista de terceros. |

## A1 · tracking y pose

| # | Punto | Estado |
| --- | --- | --- |
| 1 | Jitter | **Mejorado**: One Euro en rotacion, CLAHE + validacion de malla, yaw 2D, recentrado promediado. Medido con cabeza quieta ~1,2 grados sd (objetivo 0,3 pendiente de afinado fino). |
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
| 18 | Rutas SDK legacy | **No abordado** (se mantienen por compatibilidad). |
| 19 | Modelo facial generico | **No abordado** (medidas personales). |
| 20 | Confianza por eje | **Hecho**: calidad 0..1 por pose en paquete de 72 B; modula el suavizado y se muestra en PROBAR. |

## A2 · red, proceso, logs

| # | Punto | Estado |
| --- | --- | --- |
| 24 | Secuencia UDP | **Hecho**: paquete de 64/72 B con secuencia; el receptor descarta duplicados/fuera de orden. |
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
| 45 | Scripts mezclados | **Parcial**: tablas en README; los scripts viejos de prueba siguen en el repo. |
| 48 | Documentacion desincronizada | **Hecho** en README (cifras y estructura); INFORME/PROBLEMAS son historicos. |
| 53 | Zadig manual | **Mejorado**: boton ZADIG en DIAGNOSTICO con guia. |
| 54 | Sin asistente de primer arranque | **Hecho**: el primer arranque abre el diagnostico. |
| 55 | Diagnostico sin semaforos | **Hecho**: ventana DIAGNOSTICO. |
| 56 | Privacidad | **Hecho**: documentada en README. |
| 57 | Bandeja/autostart | **Hecho**: bandeja + inicio con Windows. |
| 36 | FreeTrack raw/camara | **Parcial**: la pose raw se escribe; CamWidth/Height sin cambiar. |
| 47 | LICENSE | **Hecho**. |
| 49 | Rendimiento | **Mejorado**: no se reprocesa el mismo frame; resto P2. |

## Exploratorio (B) no abordado

- ROI con seguimiento entre detecciones (el sensor RGB va a 30 fps; la app ya
  extrapola con la prediccion).
- Detector facial para infrarrojos y pose por profundidad (ICP/Procrustes).
- Replay offline de recordings, banco de metricas con datos etiquetados,
  modelos ONNX de pose, graficos de ejes por perfil, plantillas de issues/PR.
- Medidas personales del modelo facial.

Estos puntos no afectan a lo que ya funciona y necesitan datos/entrenamiento
adicionales; quedan documentados como siguientes pasos.
