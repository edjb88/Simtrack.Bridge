# Problemas, limitaciones y cosas por hacer

> **Documento histórico.** Refleja la revisión de la versión 1.2.3 (commit
> `dd4017f`); no describe el estado actual. Para el estado y los cambios
> recientes, ver [README.md](README.md) y [CAMBIOS.md](CAMBIOS.md).

Documento histórico (1.2.3). Recoge lo que **no funcionaba**, lo que **no es posible con este
hardware** y lo que **hemos intentado y abandonado**, con la evidencia que
tenemos. La idea es que cualquiera pueda coger un punto y continuar sin
repetir los mismos caminos.

Última actualización: versión 1.2.3 (repo `b6674b7`).

---

## 1. Limitaciones del hardware (Kinect v1 de Xbox 360)

### 1.1 Near mode: no existe en el sensor de Xbox

- `NuiImageStreamSetImageFrameFlags(stream, NUI_IMAGE_STREAM_FLAG_ENABLE_NEAR_MODE)`
  devuelve **S_OK**, pero el **flujo de profundidad deja de entregar
  fotogramas** (probado con `0x1` y `0x40000`).
- Confirmado también por el repo `Hashirama1337s/kinect-v1-depth-levels`:
  las llamadas de near mode/proyector apagado/ajuste de color se rechazan con
  `0x8301000F` (`E_NUI_NOTCAPABLE`).
- **Consecuencia:** el modo cerca (0,4-1,2 m) del SDK no está disponible.

### 1.2 El FaceTracker del SDK necesita esqueleto, y sin near mode no lo hay

- El Developer Toolkit FaceTracker construye el modelo a partir del `Skeleton`.
- Sentado de pecho hacia arriba, el esqueleto nunca engancha (el modo sentado
  requiere near mode) → FaceTracker inservible en este montaje.
- **Alternativa actual:** YuNet + LBF + `solvePnP` sobre color, y Haar + LBF
  sobre infrarrojos.

### 1.3 La API nativa no permite color e infrarrojos a la vez

- `NuiImageStreamOpen` con `NUI_IMAGE_TYPE_COLOR` y con
  `NUI_IMAGE_TYPE_COLOR_INFRARED` comparten **el mismo handle de stream**:
  abrir uno sustituye al otro.
- Con libfreenect pasa igual: el stream de vídeo es RGB **o** IR. Nuestra
  solución es conmutar por brillo (RGB con luz, IR a oscuras), no simultanear.

### 1.4 La profundidad de cerca no es fiable

- Por debajo de ~0,6 m el sensor no está diseñado para medir; en nuestras
  pruebas a 0,35 m devolvía la silla/fondo.
- Los valores están cuantizados: 259 escalones entre 1 y 4 m (3 mm a 1 m,
  26 mm a 3 m) y el 1 % de los píxeles concentra el 95 % de la varianza
  (repor `kinect-v1-depth-levels`).
- **Medición en nuestra sesión:** la profundidad dio 35 cm cuando la cara
  estaba a ~1,2 m → se descarta y se usa la estimación por tamaño facial.

---

## 2. Intentado y descartado (no repetir sin motivo nuevo)

### 2.1 UsbDk para no cambiar el driver de Microsoft

- Instalado **UsbDk 1.0.22** (servicio y `UsbDk.sys` activos, probado también
  como administrador).
- `libusb_set_option(NULL, LIBUSB_OPTION_USE_USBDK)` devuelve 0, pero
  `libusb_init` después devuelve **-5 (LIBUSB_ERROR_NOT_FOUND)**; sin la opción
  el mismo libusb arranca bien (7 dispositivos).
- **Conclusión:** el backend UsbDk de libusb 1.0.30 no funciona en este equipo.
  La única vía que ha funcionado es **libusbK en "Xbox NUI Camera" (y Motor)
  con Zadig**.

### 2.2 Triple buffer con timestamps para sincronizar RGB y profundidad

- Se implementó triple buffer + comprobación de diferencia de timestamps
  (`|videoTs - depthTs| < 100/250 ms`).
- Resultado: **dejó de entregar frames**; los timestamps de libfreenect de
  vídeo y profundidad no son comparables de forma directa en esta build.
- Revertido a doble buffer con intercambio de referencias (sin `Clone`).
- **Pendiente:** sincronizar con número de secuencia propio en los callbacks y
  descartar parejas por orden de llegada, no por timestamp del sensor.

### 2.3 Detector de AITrack (ONNX) con OpenCvSharp

- `FaceDetectorYN` de OpenCvSharp rechaza el modelo `detection.onnx` de
  AITrack con `Layer with requested id=-1 not found` (formato/versión de ONNX
  incompatible con el motor de OpenCV 4.x de OpenCvSharp 4.9).
- El modelo de YuNet oficial sí funciona.

### 2.4 YuNet sobre infrarrojos

- YuNet está entrenado con caras en color: sobre IR devuelve **0 caras**
  incluso con CLAHE y umbral 0,3.
- Por eso el modo IR usa Haar + LBF.

### 2.5 FaceTracker con esqueleto sintético

- Imposible instanciar un `Skeleton`/`JointCollection` válido fuera del SDK
  (`JointType index value must match Joint.JointType`), así que no se puede
  alimentar el FaceTracker manualmente.

---

## 3. Problemas abiertos (código actual)

### 3.1 Calibración de ejes y de cámara (P1)

Comparación de ejes, 86 s de rotación
(`poses.csv`, script de comparación incluido más abajo):

| Eje | Correlación | Ganancia | Estado |
| --- | --- | --- | --- |
| yaw | 0,42 | 1,02 | correcto (1° real = 1° medido, 0 ms de lag) |
| X | -0,60 | -0,55 | invertido (convención de la fuente) |
| roll | -0,41 | -0,19 | invertido |
| pitch | 0,36 | 0,04 | corregido con pitch geométrico; **falta validar** |
| Y | ~0 | — | sin relación clara |
| Z | 0,06 | 0,49 | ruidoso; ahora por tamaño de cara |

- **Focal fija de 533 px y distorsión nula**: no es la calibración real del
  Kinect. Falta tablero de ajedrez y guardar intrínsecos en configuración.
- X/roll invertidos: hay que fijar el mapa de signos por fuente (los ajustes
  `InvertX`/`InvertRoll` existen, pero la calibración automática no).

### 3.2 Z: mezcla de medidas

- La Z puede venir de tres sitios: profundidad, tamaño facial o `solvePnP`.
  Ahora se elige por calidad y coherencia (±40 cm), pero **no se registra en
  la pose cuál se usó**.
- **Pendiente:** añadir un campo de origen/confianza de Z a la pose y al CSV.

### 3.3 Latencia sin medir

- No hay marca de tiempo desde la captura hasta la escritura en FreeTrack.
- La salida escribe a 250 Hz, pero la pose real se actualiza a ~25-30 Hz (RGB)
  y ~6-8 Hz (IR). **No son 250 mediciones por segundo.**

### 3.4 Sin seguimiento entre detecciones

- Cada frame pasa por YuNet completo (416×312). No hay tracker ni ROI
  adaptativo; cuando se pierde la cara se mantiene la última pose 600 ms.

### 3.5 Sincronía RGB/profundidad

- Ver 2.2: no hay garantía de que el par vídeo/profundidad sea del mismo
  instante; para movimientos rápidos puede haber desfase.

---

## 4. Cómo ayudar (tareas concretas)

1. **Calibración de cámara**: generar `intrinsics_rgb.yml` e
   `intrinsics_depth.yml` con tablero (OpenCV `calibrateCamera`) y abrir un PR
   con los valores + tamaño del patrón. Con eso se sustituye el 533 fijo.
2. **Mapa de ejes**: ejecutar `LogCsv` con la secuencia de rotación y adjuntar
   `poses.csv` (o solo las líneas `kinect` y `external`) para ajustar signo y
   ganancia por eje.
3. **Modelo de detección para IR**: un detector entrenado con infrarrojos
   (o fine-tuning de YuNet con pares IR) resolvería la detección en oscuridad
   sin depender de Haar.
4. **Pruebas con otros Kinects** (modelo 1414, Kinect for Windows): ver si
   near mode responde ahí y si libfreenect entrega `FREENECT_DEPTH_REGISTERED`.
5. **Sincronía de flujos**: implementar contador de secuencia por callback y
   descartar parejas desalineadas (el intento por timestamp está descrito en
   2.2 y no funcionó).

---

## 5. Cómo medimos

- Ajuste `"LogCsv": true` en `%LocalAppData%\Simtrack\simtrack.settings.json`
  → `poses.csv` con una línea por pose cruda de `kinect` o
  `external`, con el mismo reloj.
- Formato: `utc;ms;source;x_cm;y_cm;z_cm;yaw_deg;pitch_deg;roll_deg`.
- El tracker externo (OpenTrack) se usa como referencia independiente de rotación y
  desplazamiento relativo.
- Scripts de comparación usados en el análisis: correlación con barrido de
  lag sobre rejilla de 50 ms (disponibles en el historial de la sesión de
  desarrollo; se pueden añadir a `tools/` si alguien los quiere versionados).

## 6. Requisitos que no son obvios

- **Driver libusbK** en `Xbox NUI Camera` (y opcionalmente `Xbox NUI Motor`)
  vía Zadig: sin él `freenect_open_device` devuelve `LIBUSB_ERROR_NOT_SUPPORTED`.
- Con ese driver, **el SDK de Microsoft deja de ver el sensor** (Kinect
  Studio, FaceTracker y el modo `"ir"`).

## 7. Historial de versiones relevante

| Versión | Cambio |
| --- | --- |
| 1.0.x | Modo IR nativo (SDK), instalador, filtro de ruido en profundidad |
| 1.1.0 | libfreenect: RGB + profundidad, YuNet |
| 1.1.1 | Fusión RGB/IR por brillo; calibración sin fase de motor |
| 1.2.0 | Guardas de pose (profundidad 400-2000 mm, rechazo, Z acotada) |
| 1.2.1 | Z por tamaño de cara validada con profundidad |
| 1.2.2 | Pitch geométrico por proporciones del rostro |
| 1.2.3 | Suavizado real (se guardaba el valor crudo antes de filtrar) y máscara `valid` en `FindHeadBox` |
