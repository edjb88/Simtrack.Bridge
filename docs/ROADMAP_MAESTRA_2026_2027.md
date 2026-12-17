# SIMTRACK.BRIDGE — Hoja de ruta maestra 2026-2027

Arquitectura multisensor automática, independencia de Microsoft SDK, Kinect V1/V2,
Face Tracking, Body Tracking, Hand Tracking y reconstrucción funcional de Brekel.

**Estado de este documento:** registrado el 2026-12-17 como objetivo global del
proyecto. Se ejecuta al cerrar las fases en curso del plan de tracking adaptable
(`ADAPTIVE_TRACKING_KINECT_V1.md`) y de la auditoría de captura. No comienza
hasta que esas fases estén cerradas; el orden de arranque es el §26.

**Instrucción principal para el agente:** esta hoja de ruta es el objetivo global
del proyecto. No se debe implementar a ciegas ni dar por terminada una función
porque aparezca mencionada en la documentación. Primero hay que auditar el código
existente, identificar qué está implementado realmente, qué funciona, qué está
incompleto, qué requiere investigación y qué no es técnicamente viable.

---

# 0. OBJETIVO GENERAL

Convertir Simtrack.Bridge en una plataforma independiente, modular y multisensor,
capaz de detectar automáticamente los dispositivos conectados, reconocer sus
características y habilitar todas las funciones compatibles con cada uno.

La aplicación debe adaptarse al hardware disponible sin exigir al usuario que
configure manualmente cada característica.

Objetivos fundamentales:

1. Arquitectura independiente del fabricante y del modelo del sensor.
2. Detección automática de dispositivos.
3. Detección automática de capacidades disponibles.
4. Activación dinámica de funciones según las capacidades reales.
5. Compatibilidad con Kinect V1 y Kinect V2.
6. Eliminar progresivamente la dependencia del SDK de Microsoft.
7. Utilizar libfreenect para Kinect V1 y estudiar libfreenect2 como backend
   principal de Kinect V2.
8. Implementar algoritmos propios de seguimiento facial, corporal y de manos.
9. Investigar y reconstruir funcionalmente las capacidades de Brekel con REA y
   Craft Anything.
10. Compatibilidad futura con otros sensores y cámaras.
11. Sistema de grabación, reproducción, calibración, telemetría y diagnóstico
    independiente del hardware.
12. Actualización completa de todos los documentos y apartados del repositorio.
13. Verificación técnica de cada función, distinguiendo entre implementada,
    compilada, probada y validada físicamente.

**Principio de diseño:** el dispositivo determina qué capacidades se pueden
ofrecer. El usuario no debe tener que seleccionar manualmente un modo de
aplicación específico para cada sensor.

# 1. PRIMERA FASE OBLIGATORIA: AUDITORÍA COMPLETA DEL REPOSITORIO

Antes de desarrollar nada, volver a revisar el repositorio completo.

Repositorio: https://github.com/edjb88/Simtrack.Bridge

No limitarse a README, CAMBIOS y documentación principal.

## 1.1 Inventario completo

Inspeccionar:

- Todos los proyectos y soluciones.
- Todos los directorios.
- Todos los archivos de código.
- Todas las interfaces y clases.
- Todos los adaptadores de hardware.
- Todas las bibliotecas externas.
- Todos los paquetes NuGet.
- Todos los archivos de configuración.
- Todos los scripts.
- Todos los instaladores.
- Todos los tests.
- Todos los workflows de CI.
- Todos los documentos Markdown.
- Todos los diagramas.
- Todos los ejemplos.
- Todos los archivos de licencias.
- Todos los recursos de la interfaz.
- Todos los protocolos de comunicación.
- Todas las implementaciones experimentales.
- Todas las funciones obsoletas.
- Todas las referencias a Kinect SDK.
- Todas las referencias a Microsoft Runtime, KinectService y APIs dependientes.
- Todas las dependencias indirectas de Microsoft.

Generar un inventario con:

| Elemento | Estado real | Dependencias | Problemas | Acción |
|---|---|---|---|---|
| Código | Verificado/no verificado | Bibliotecas | Errores | Mantener/cambiar |
| Documentación | Actualizada/desfasada | Código asociado | Contradicciones | Actualizar |
| Tests | Ejecutados/no ejecutados | Entorno | Cobertura | Ampliar |
| Drivers | Funcionales/experimentales | Sistema operativo | Limitaciones | Sustituir/integrar |
| Instaladores | Verificados/no verificados | Runtime | Problemas | Actualizar |

## 1.2 No duplicar trabajo

El repositorio ya contiene implementaciones que deben conservarse y auditarse:

- Triple buffering con publicación atómica.
- Gestión de frescura de frames.
- Detección facial YuNet.
- Landmarks faciales LBF.
- ROI adaptativo.
- Estados Searching, Acquiring, Tracking, Uncertain y Lost.
- EMA, Alpha-Beta y Kalman.
- Gestión de profundidad opcional.
- PnP.
- One Euro y filtros de orientación.
- FakeNect.
- SessionRecorder.
- SessionReplayer.
- Formato SKREC01.
- Telemetría por etapas.
- Estadísticas p50/p95.
- Logs rotativos.
- Watchdog.
- FreeTrack Shared Memory.
- NPClient/TrackIR.
- UDP.
- Calibración.
- Instalación y CI.

Comprobar el código real de cada elemento. No marcarlo como completado
únicamente porque aparezca en CAMBIOS.md o en otro documento.

## 1.3 Informe inicial obligatorio

Crear `docs/AUDIT_FULL_REPOSITORY.md`. Debe contener: inventario, estado real de
cada módulo, dependencias, problemas, código duplicado, funciones incompletas,
documentación contradictoria, funciones inviables o de viabilidad dudosa,
funciones que necesitan pruebas físicas, riesgos de regresión y plan de
actualización. No comenzar una refactorización global hasta terminar este
inventario.

# 2. ARQUITECTURA MULTISENSOR Y DESCUBRIMIENTO AUTOMÁTICO

Esta es una de las modificaciones más importantes de toda la hoja de ruta.
Actualmente no debemos pensar en una aplicación Kinect V1, otra Kinect V2 y otra
para cámaras. Debemos tener una aplicación única que descubra los dispositivos y
active sus características.

## 2.1 Device Discovery

Crear un sistema central `Simtrack.DeviceDiscovery` con responsabilidades:
detectar sensores conectados; identificar fabricante y modelo cuando sea posible;
obtener identificadores USB; detectar interfaces disponibles; detectar resolución
RGB; detectar resolución de profundidad; detectar FPS posibles; detectar
infrarrojos; detectar audio; detectar acelerómetro; detectar motor; detectar
capacidad de seguimiento corporal nativo; detectar capacidad de seguimiento facial
nativo; detectar información de profundidad; detectar número de sensores
conectados; detectar desconexiones; detectar reconexiones; detectar cambios de
configuración; detectar cambios de backend.

No identificar un dispositivo únicamente por su nombre comercial. Utilizar
VID/PID, interfaces, capacidades y pruebas de inicialización.

## 2.2 Capability System

Crear un sistema independiente `Simtrack.Capabilities`. Cada dispositivo debe
publicar un manifiesto de capacidades. Ejemplo conceptual: RGB, Depth, IR,
RegisteredDepth, PointCloud, FaceDetection, FaceLandmarks, FacePose3D,
FaceTracking, FaceBlendShapes, BodyDetection, BodySkeleton, BodyTracking3D,
HandDetection, HandLandmarks, HandTracking3D, FingerTracking,
GestureRecognition, Audio, Accelerometer, MotorControl, MultiSensor,
HardwareSynchronization.

Cada capacidad debe incluir: disponible/no disponible; disponible mediante
hardware o algoritmo propio; dependencias; backend; calidad estimada; resolución;
frecuencia; latencia; limitaciones; estado de inicialización; motivo de
indisponibilidad.

**No confundir capacidad nativa del sensor con capacidad calculada por software.**
Ejemplo: Kinect V2 proporciona profundidad e imagen RGB, pero el seguimiento
facial propio lo calculará nuestro software. El sistema debe indicarlo como
capacidad derivada.

## 2.3 Activación automática de funciones

Crear un sistema de módulos que se habiliten según las capacidades detectadas.

Ejemplos:

**Kinect V1:** RGB, profundidad, IR según disponibilidad del modo de captura,
face tracking propio, body tracking propio, hand tracking propio, pointcloud,
head tracking, grabación y reproducción.

**Kinect V2:** RGB, profundidad, IR, alineación RGB/depth, face tracking propio,
face shapes propios, body tracking propio, hand tracking propio, pointcloud, head
tracking, grabación y reproducción.

**Cámara RGB convencional:** face detection, face landmarks, face pose, head
tracking, hand detection, hand tracking 2D, body pose 2D cuando el modelo lo
permita.

**Cámara RGB-D de terceros:** RGB, profundidad, pointcloud, face/body/hand
tracking 3D según calidad de datos y algoritmos.

La interfaz debe mostrar únicamente las funciones disponibles o indicar
claramente cuáles están desactivadas y por qué.

## 2.4 Registro dinámico de módulos

Crear `Simtrack.ModuleRegistry` que permita: descubrir módulos; registrar
módulos; comprobar requisitos; activar y desactivar módulos; gestionar
dependencias; resolver conflictos de acceso al sensor; reiniciar módulos sin
reiniciar toda la aplicación; seleccionar el mejor backend disponible; mantener
módulos independientes.

Diseñar un sistema de prioridades y fallback. Ejemplo: 1) backend nativo
compatible; 2) backend OpenKinect; 3) backend alternativo; 4) cámara genérica;
5) modo de reproducción de grabaciones.

No utilizar una función de fallback que silenciosamente devuelva datos
incorrectos.

# 3. ELIMINACIÓN DE DEPENDENCIAS DEL SDK DE MICROSOFT

Objetivo: independencia real del Kinect SDK cuando sea técnicamente posible. No
basta con cambiar una referencia de NuGet. Hay que revisar toda la cadena de
dependencias.

## 3.1 Kinect V1: libfreenect

Proyecto oficial: https://github.com/OpenKinect/libfreenect

Investigar e implementar: captura RGB; captura depth; captura IR; cambio de modos
de captura; control del motor; acelerómetro; audio si resulta útil; gestión USB;
reconexión; inicialización; liberación de recursos; gestión de errores;
sincronización de frames.

El repositorio ya utiliza libfreenect en su implementación actual. Auditar el
código existente antes de sustituirlo.

## 3.2 Kinect V2: libfreenect2

Proyecto: https://github.com/OpenKinect/libfreenect2

Investigar: captura RGB; captura depth; captura IR; registro de profundidad y
color; calibración; alineación; procesamiento acelerado; OpenGL; OpenCL; CUDA;
rendimiento; latencia; estabilidad USB; compatibilidad Windows; compatibilidad
con diferentes controladores USB.

El proyecto documenta que libfreenect2 puede funcionar sin Kinect for Windows
SDK. Importante: libfreenect2 no implementa por sí mismo el esqueleto corporal ni
el seguimiento facial de alto nivel. Hay que desarrollar esas funciones o
integrar algoritmos independientes.

## 3.3 Comparativa de backends

Crear una tabla de viabilidad:

| Backend | Kinect V1 | Kinect V2 | RGB | Depth | IR | Skeleton |
|---|---|---|---|---|---|---|
| Microsoft SDK | Investigar | Investigar | Sí | Sí | Según API | Según API |
| libfreenect | Sí | No | Sí | Sí | Según modo | No nativo |
| libfreenect2 | No | Sí | Sí | Sí | Sí | No nativo |
| OpenNI2 | Investigar | Investigar | Según driver | Según driver | Según driver | Según driver |
| Driver propio USB | Investigar | Investigar | Por implementar | Por implementar | Por implementar | No |

No completar esta tabla con suposiciones. Verificar cada característica.

## 3.4 Arquitectura de drivers

Crear `Simtrack.Sensor.Abstractions` con interfaces: ISensorBackend,
ISensorDevice, IColorStream, IDepthStream, IInfraredStream, IAudioStream,
IAccelerometer, IMotorController, IPointCloudProvider, IDeviceCapabilities.

Implementaciones: KinectV1LibfreenectBackend, KinectV2Libfreenect2Backend,
MicrosoftKinectBackend (solo como backend opcional y transitorio),
GenericCameraBackend, GenericDepthCameraBackend.

No permitir que los módulos de Face, Body y Hands dependan directamente de una
implementación concreta de Kinect.

## 3.5 Dependencia residual

Buscar y eliminar progresivamente: Microsoft.Kinect; KinectService; Kinect
Runtime; Microsoft SDK; APIs específicas de Microsoft; dependencias indirectas;
DLLs redistribuidas; instaladores que exijan el SDK.

Si una función requiere Microsoft SDK y no existe alternativa viable, documentarla
como excepción temporal y mantenerla aislada.

## 3.6 Driver USB propio

Investigar si existe alguna ventaja real en implementar un driver o capa USB
propia. No desarrollar un driver desde cero si libfreenect o libfreenect2 cubren
las necesidades.

Investigar: protocolo USB; endpoints; interfaces; control transfers; firmware;
ancho de banda; sincronización; limitaciones de los controladores de Windows;
posibilidad de usar WinUSB, libusb o UsbDk.

No intentar modificar firmware ni eliminar limitaciones físicas sin evidencia
técnica.

# 4. KINECT V1: MEJORAS DEL SISTEMA EXISTENTE

Mantener y mejorar la implementación actual. Auditar: FreenectHost; RgbHeadPose;
captura RGB; captura depth; gestión de memoria; triple buffering; publicación
atómica; gestión de timestamps; frescura de frames; reconexión; shutdown; hilos;
bloqueos; gestión de errores.

## 4.1 RGB e IR

Investigar los modos de captura y las limitaciones reales de Kinect V1. No asumir
que RGB e IR pueden recibirse simultáneamente con la implementación actual.
Estudiar: cambio de modo; tiempo de transición; frames perdidos; sincronización;
calidad de imagen; posibilidad de capturas alternas; consecuencias para face
tracking; consecuencias para hand tracking.

La prioridad es una solución estable, no forzar simultaneidad si el hardware no la
permite.

## 4.2 ROI adaptativo

Auditar la implementación actual. No volver a implementar desde cero las fases que
ya existen.

Pendiente: medición real de precisión; comparación ROI frente a detección global;
error de yaw; error de roll; reacquisición; oclusiones; movimientos rápidos;
iluminación deficiente; cambios de distancia; falsos positivos; estabilidad
prolongada.

Investigar la discrepancia documentada de aproximadamente 3-4 grados respecto a la
ruta global. No dar por solucionado el problema hasta realizar pruebas repetibles.

## 4.3 Mejoras adicionales

Detector adaptativo de exposición; detección de desenfoque; estimación de calidad
facial; predicción de movimiento; control de confianza; detección de pérdida de
rostro; reacquisición inteligente; gestión de oclusiones; compensación de
latencia; estimación de distancia; fusión RGB/depth.

# 5. KINECT V2: BACKEND COMPLETAMENTE INDEPENDIENTE

Crear un adaptador específico basado inicialmente en libfreenect2. Objetivos:
inicialización; detección; RGB; depth; IR; registro RGB/depth; calibración;
pointcloud; timestamps; gestión de memoria; reconexión; diagnóstico USB; control
de errores; pruebas de estabilidad.

Investigar si es viable utilizar varios Kinect V2 simultáneamente y documentar las
restricciones reales de USB, ancho de banda y drivers.

Crear pruebas específicas de: RGB; depth; IR; alineación; distancia; ruido;
oclusiones; latencia; FPS; estabilidad; reinicio; reconexión.

No declarar compatibilidad completa hasta probarlo físicamente.

# 6. FACE TRACKING UNIVERSAL

Crear un módulo independiente `Simtrack.Face` que funcione con cualquier
dispositivo que proporcione datos suficientes.

## 6.1 Funciones

Face detection; face landmarks; face mesh; face pose 2D; face pose 3D; head
position; head rotation; eye tracking cuando sea viable; eye blink detection;
mouth tracking; jaw tracking; eyebrow tracking; cheek tracking; facial expression
estimation; face quality; occlusion detection; multi-face tracking.

## 6.2 Algoritmos

Investigar y comparar: YuNet; LBF; MediaPipe Face Mesh; OpenCV; ONNX Runtime;
modelos ligeros; modelos de landmarks 3D; PnP; soluciones basadas en profundidad;
modelos de estimación facial.

Seleccionar por precisión, latencia, licencia y facilidad de distribución.

## 6.3 Face Shapes

Crear un sistema propio de parámetros faciales normalizados. Investigar la
equivalencia funcional con los 20 parámetros faciales de Brekel Face v2. No
limitarse a generar 20 valores arbitrarios. Cada parámetro debe tener una
definición geométrica o visual, rango, calibración y comportamiento documentados.

Estudiar: apertura de mandíbula; apertura de boca; sonrisa; fruncimiento;
elevación de cejas; parpadeo izquierdo; parpadeo derecho; apertura ocular;
movimiento de labios; movimiento de mejillas; simetría facial; asimetría facial;
rotación y desplazamiento de cabeza.

Crear un sistema de normalización por usuario.

## 6.4 Face Tracking V2

Objetivo prioritario: reproducir funcionalmente las capacidades de Brekel Face v2
utilizando Kinect V2. Investigar: seguimiento de varios rostros; 3D face
tracking; 20 face animation units; asimetría izquierda/derecha; parpadeos;
seguimiento de ojos; expresiones; distancia; precisión; latencia; streaming;
grabación; exportación.

La aplicación propia debe ser independiente de la tecnología interna de Brekel.

## 6.5 Face Tracking V1

Desarrollar una alternativa propia para Kinect V1. No asumir que Face v2 es
compatible con V1. Investigar las capacidades históricas de Face v1 y diseñar una
implementación equivalente adaptada a las limitaciones del sensor.

# 7. BODY TRACKING UNIVERSAL

Crear `Simtrack.Body` sin depender del esqueleto proporcionado por Microsoft.

## 7.1 Detección corporal

Detección de personas; seguimiento de varias personas; identificación temporal;
segmentación corporal; estimación de pose; estimación de profundidad;
reconstrucción 3D; seguimiento de articulaciones; gestión de oclusiones;
reidentificación; predicción de movimiento.

## 7.2 Esqueleto

Implementar un modelo normalizado de articulaciones: cabeza; cuello; hombros;
codos; muñecas; manos; columna; caderas; rodillas; tobillos; pies.

Cada articulación tendrá: posición 2D; posición 3D si existe profundidad;
rotación cuando pueda estimarse; confianza; visibilidad; estado; timestamp.

## 7.3 Algoritmos

Investigar: MediaPipe Pose; ONNX; OpenPose; modelos ligeros de pose; estimación
monocular 3D; fusión RGB/depth; seguimiento temporal; filtrado de articulaciones.
Comparar precisión, velocidad y consumo.

## 7.4 Brekel Body v3

Reproducir funcionalmente las capacidades de Body v3 que sean pertinentes:
seguimiento corporal; esqueleto; múltiples personas; seguimiento continuo;
calibración; fusión de sensores; exportación; streaming; grabación; gestión de
sensores diferentes. Investigar las diferencias entre los algoritmos de Body v3 y
nuestra implementación.

# 8. HAND TRACKING UNIVERSAL

Crear `Simtrack.Hands`, independiente de cualquier juego, simulador o aplicación
externa. Debe funcionar como sistema general de captura y seguimiento de manos.

## 8.1 Dispositivos compatibles

Investigar e implementar según viabilidad: Kinect V1; Kinect V2; cámaras RGB;
cámaras RGB-D; Ultraleap / Leap Motion; otros sensores compatibles. No exigir un
sensor específico para utilizar el módulo.

## 8.2 Seguimiento de manos

Detección de mano izquierda y derecha; seguimiento simultáneo; landmarks; dedos;
falanges; articulaciones; orientación; posición 2D; posición 3D; profundidad;
velocidad; confianza; oclusiones; reidentificación; gestos.

## 8.3 Modelo de mano

Crear un esqueleto normalizado con: wrist; palm; thumb; index; middle; ring;
pinky; distintas articulaciones por dedo. Añadir: pinch; grip; open hand; fist;
point; thumbs up; gestos personalizados; distancia entre dedos; ángulo de
articulaciones; velocidad de movimiento.

## 8.4 Kinect V1 y V2

Investigar específicamente las limitaciones de resolución y profundidad. No asumir
que Kinect V1 puede proporcionar precisión de dedos equivalente a Ultraleap.
Implementar distintos niveles de calidad: hand detection; hand tracking 2D; hand
tracking 3D; finger tracking; fine finger tracking.

La aplicación activará automáticamente el nivel máximo que el sensor y el
algoritmo permitan.

## 8.5 Independencia absoluta

El módulo de manos no debe conocer el destino de sus datos. Debe generar
información normalizada y publicarla mediante una API independiente.

# 9. RECONSTRUCCIÓN FUNCIONAL DE BREKEL

**Prioridad alta y objetivo obligatorio del proyecto.**

Se dispone de autorización de Brekel para realizar el trabajo indicado por el
usuario. Antes de empezar, registrar y conservar la autorización, su alcance, los
productos cubiertos y cualquier condición aplicable. No tratar el permiso como una
autorización ilimitada para cualquier uso imaginable. El agente debe respetar
exactamente el alcance concedido.

Productos de referencia: Brekel Face v2; Brekel Body v3; Brekel PointCloud v3;
Brekel Hands; Brekel OpenVR Recorder.

Páginas oficiales: https://brekel.com/face-v2/ ; https://brekel.com/body-v3/ ;
https://brekel.com/pointcloud-v3/ ; https://brekel.com/hands/ ;
https://brekel.com/openvr-recorder/ ; https://brekel.com/licensing/

## 9.1 Objetivo

No se busca simplemente estudiar Brekel o copiar algunas funciones visibles. Se
busca investigar sus capacidades y reconstruir una alternativa propia que cubra
todas las funciones relevantes, adaptándolas a nuestra arquitectura, hardware,
necesidades y posibilidades de evolución. El resultado debe ser una implementación
independiente, documentada y mantenible.

## 9.2 REA dentro del propio agente

Repositorio: https://github.com/wd4x/REA

Instalar y configurar REA como herramienta de investigación del agente. Utilizarlo
para estudiar: ejecutables; bibliotecas; aplicaciones .NET; dependencias;
estructura interna; interfaces; flujos de ejecución; configuración; protocolos;
archivos; formatos de datos; comportamiento observable; comunicación entre
procesos; rendimiento; consumo; funciones; resultados.

Investigar tanto la estructura estática como el comportamiento en ejecución. El
agente debe poder utilizar REA para formular investigaciones concretas y aportar
evidencias, no limitándose a análisis superficiales.

## 9.3 Craft Anything

Repositorio: https://github.com/storytold/craft-anything

Instalar y probar Craft Anything como herramienta complementaria del agente.
Utilizar su flujo: 1) Study; 2) Build; 3) Check; 4) Refine.

Investigar las aplicaciones de Brekel, identificar sus funciones y reconstruir
versiones independientes. Utilizar sus herramientas MCP y CLI cuando sean
adecuadas. Comprobar qué funcionalidades están realmente disponibles en la
versión instalada. No asumir que todas las funciones anunciadas están terminadas o
verificadas.

## 9.4 Metodología obligatoria de reconstrucción

Para cada producto Brekel:

**Fase A: documentación** — descargar manuales; obtener documentación; registrar
versiones; registrar requisitos; registrar dispositivos compatibles; registrar
funciones; registrar limitaciones; registrar formatos; registrar protocolos.

**Fase B: análisis funcional** — instalar; ejecutar; probar cada función; capturar
entradas; capturar salidas; registrar configuraciones; medir latencia; medir FPS;
registrar comportamiento; registrar errores; identificar dependencias.

**Fase C: análisis mediante REA** — inspeccionar componentes; analizar
dependencias; analizar estructura; identificar bibliotecas; analizar interfaces;
investigar formatos; investigar comunicaciones; documentar evidencias y nivel de
confianza.

**Fase D: reconstrucción mediante Craft Anything y el agente** — crear
especificaciones propias; diseñar arquitectura; implementar funciones; crear
interfaces; crear pruebas; comparar resultados; corregir diferencias; repetir
hasta alcanzar los criterios de aceptación.

**Fase E: integración** — integrar en Simtrack.Bridge; crear adaptadores; exponer
API; incorporar telemetría; añadir grabación; añadir reproducción; añadir
configuración; añadir documentación.

## 9.5 Brekel Face v2

Crear una matriz de equivalencia de todas sus funciones. Investigar
especialmente: 20 face shapes; multi-face tracking; head pose; eye tracking;
asimetría; blinks; distancia; calibración; streaming; recording; exportación;
protocolos; configuración. Objetivo: alternativa propia de face tracking con
Kinect V2.

## 9.6 Brekel Body v3

Investigar todas las funciones: sensores compatibles; body tracking; multi-person
tracking; esqueletos; seguimiento temporal; calibración; fusión; streaming;
grabación; exportación; procesamiento; configuración; rendimiento. Objetivo:
alternativa universal de body tracking.

## 9.7 Brekel PointCloud v3

Investigar: captura de profundidad; conversión a nube de puntos; registro
RGB/depth; alineación; transformaciones; calibración; fusión de sensores;
filtrado; meshing; grabación; exportación; formatos; procesamiento; rendimiento.
Objetivo: crear nuestro propio módulo pointcloud.

## 9.8 Brekel Hands

Investigar: detección; seguimiento; dedos; articulaciones; gestos; tracking 3D;
calibración; latencia; streaming; exportación; formatos; interfaz; comportamiento.

Brekel Hands utiliza hardware Ultraleap/Leap Motion. Si no disponemos del sensor,
estudiar primero el funcionamiento y formatos disponibles, y dejar las pruebas
físicas de esa ruta pendientes hasta tener hardware compatible.

Objetivo: desarrollar un sistema universal de seguimiento de manos, con soporte
para Ultraleap y sensores alternativos.

## 9.9 Brekel OpenVR Recorder

Investigar: HMD; controllers; trackers; posiciones; rotaciones; botones; ejes;
datos de dedos cuando estén disponibles; timestamps; coordenadas; calibración;
OSC; CSV; TXT; FBX; grabación; reproducción.

Objetivo: sistema propio de captura y grabación de datos de dispositivos de
tracking. No utilizar sus resultados como verdad absoluta sin calibrar sistemas de
coordenadas, escalas y desfases temporales.

## 9.10 Entregables de la investigación Brekel

Crear:

- `docs/BREKEL_MASTER_ANALYSIS.md`
- `docs/BREKEL_FACE_V2_EQUIVALENCE.md`
- `docs/BREKEL_BODY_V3_EQUIVALENCE.md`
- `docs/BREKEL_POINTCLOUD_V3_EQUIVALENCE.md`
- `docs/BREKEL_HANDS_EQUIVALENCE.md`
- `docs/BREKEL_OPENVR_RECORDER_EQUIVALENCE.md`
- `docs/BREKEL_RECONSTRUCTION_STATUS.md`

Cada característica tendrá uno de estos estados: pendiente de investigar;
investigada; implementable; en desarrollo; implementada; probada; validada; no
implementable; no justificada. Debe incluirse evidencia, dependencias,
dificultad, precisión y limitaciones.

## 9.11 Instaladores y licencias

Incluir los instaladores de referencia que se hayan recibido o puedan obtenerse
legítimamente. Verificar cada instalador: nombre; versión; arquitectura; firma;
hash SHA-256; origen; fecha; requisitos; licencia asociada.

Las licencias de evaluación facilitadas tienen como fecha límite indicada el 1 de
enero de 2027. Comprobar individualmente: Face v2; Body v3; PointCloud v3; Hands;
OpenVR Recorder. No asumir que todas tienen el mismo estado o fecha de expiración
sin verificarlo. No distribuir instaladores ni licencias de evaluación de Brekel
con Simtrack.Bridge.

# 10. ARQUITECTURA POINTCLOUD

Crear `Simtrack.PointCloud`. Funciones: depth to XYZ; RGB to XYZ; registro de
cámaras; transformaciones; filtrado de ruido; eliminación de outliers; reducción
de puntos; normal estimation; surface reconstruction; meshing; fusión multisensor;
grabación; reproducción; exportación.

Investigar formatos: PLY, OBJ, XYZ, PCD, LAS si resulta pertinente, otros formatos
utilizados por Brekel. Comparar precisión y rendimiento con PointCloud v3.

# 11. MULTISENSOR Y FUSIÓN

Crear un sistema común de coordenadas. Cada sensor tendrá: identificador;
posición; rotación; calibración; timestamp; offset; calidad; confianza.

Implementar: calibración entre sensores; sincronización; transformación de
coordenadas; fusión RGB; fusión depth; fusión pointcloud; fusión de esqueletos;
fusión de manos; fusión de rostros; gestión de sensores perdidos.

Investigar sincronización por hardware y software. No asumir que dos sensores
están sincronizados por compartir reloj del sistema.

# 12. GRABACIÓN Y REPRODUCCIÓN UNIVERSAL

Ampliar SessionRecorder y SessionReplayer. Mantener compatibilidad con SKREC01
cuando sea posible. Diseñar un formato versionado que pueda almacenar: RGB; depth;
IR; pointcloud; face tracking; body tracking; hand tracking; gestos; audio si se
utiliza; timestamps; calibración; configuración; identificación del sensor;
capacidades; datos de telemetría.

Añadir: grabación selectiva; grabación completa; compresión; reproducción; pausa;
avance; búsqueda; sincronización; comparación de sesiones; reproducción sin
hardware.

Debe ser posible reproducir una sesión grabada y ejecutar nuevos algoritmos sobre
los mismos datos para comparar resultados.

# 13. CALIBRACIÓN UNIVERSAL

Crear `Simtrack.Calibration`. Calibración para: RGB; depth; IR; intrínsecos;
extrínsecos; face; body; hands; pointcloud; multisensor. Guardar perfiles por
dispositivo. Añadir: calibración automática; calibración asistida; calibración
manual; recalibración; verificación de calidad; detección de calibración
incorrecta. No utilizar calibraciones de un dispositivo en otro sin validación.

# 14. ALGORITMOS Y LIBRERÍAS

Crear una matriz comparativa de librerías y modelos. Investigar: OpenCV;
MediaPipe; ONNX Runtime; YuNet; LBF; OpenPose; libfreenect; libfreenect2;
OpenNI2; Ultraleap SDK; CUDA; OpenCL; OpenGL; modelos de pose 2D; modelos de pose
3D; modelos de landmarks faciales; modelos de manos.

Para cada dependencia registrar: licencia; compatibilidad; arquitectura;
requisitos; tamaño; rendimiento; GPU; CPU; distribución; estado de mantenimiento;
riesgos. Priorizar bibliotecas mantenidas, portables y compatibles con distribución
comercial cuando corresponda.

# 15. TELEMETRÍA Y DIAGNÓSTICO

Ampliar el sistema existente. Medir: FPS; latencia; p50; p95; tiempo de captura;
tiempo de procesamiento; tiempo de detección; tiempo de inferencia; tiempo de
publicación; edad de frame; desfase RGB/depth; uso de CPU; uso de GPU; memoria;
frames perdidos; rechazos; calidad de tracking; confianza; estado de cada sensor.
Añadir perfiles de diagnóstico por dispositivo y módulo.

# 16. PROTOCOLOS Y API UNIVERSAL

Crear una API independiente de los destinos externos. La aplicación debe producir
datos normalizados que puedan consumirse desde cualquier aplicación compatible.
Mantener: FreeTrack Shared Memory; NPClient/TrackIR; UDP.

Investigar: OSC; TCP; WebSocket; API local; plugin SDK; JSON; protobuf.

Exponer datos de: head tracking; face tracking; body tracking; hand tracking;
pointcloud; sensores; calibración; estado; telemetría. Ningún módulo debe depender
de una aplicación de destino concreta.

# 17. INTERFAZ Y EXPERIENCIA DE USUARIO

Crear una interfaz basada en capacidades. Al conectar un dispositivo: 1) detectar;
2) identificar; 3) inicializar backend; 4) consultar capacidades; 5) activar
módulos compatibles; 6) mostrar funciones disponibles; 7) mostrar limitaciones;
8) permitir configuración avanzada.

Mostrar: sensores conectados; backend utilizado; capacidades disponibles;
funciones activas; funciones derivadas por software; calidad; FPS; latencia;
estado; errores.

Permitir cambiar manualmente de backend cuando existan alternativas compatibles.
La selección manual debe ser una herramienta de diagnóstico y control avanzado, no
un requisito para utilizar el sistema.

# 18. RENDIMIENTO

Optimizar especialmente para CPU y GPU modernas, incluyendo NVIDIA RTX.
Investigar: inferencia GPU; ONNX CUDA; CUDA; OpenVINO; CPU AVX2; SIMD;
multithreading; zero-copy; buffer pooling; reducción de copias; paralelización;
pipeline asíncrono.

No introducir aceleración GPU si la transferencia de datos hace que el resultado
sea más lento. Comparar CPU frente a GPU con benchmarks reproducibles.

# 19. SEGURIDAD, LICENCIAS Y DISTRIBUCIÓN

Comprobar: licencias de todas las bibliotecas; licencias de modelos; dependencias
nativas; redistribución; avisos de terceros; licencias de sensores; instaladores;
permisos de investigación Brekel; separación de material de evaluación; seguridad
de protocolos; gestión de datos grabados.

Crear una distribución que no necesite instalar Microsoft Kinect SDK cuando se
utilicen los backends independientes. Si un backend requiere un driver USB
específico, instalarlo o documentar su instalación de forma controlada y
reversible. No cambiar drivers USB del usuario sin advertirlo y obtener
confirmación.

# 20. TESTING Y VALIDACIÓN

Crear pruebas por niveles.

## 20.1 Unit tests

Detección; landmarks; filtros; predicción; calibración; coordenadas;
transformaciones; sincronización; capacidades; gestos; grabación.

## 20.2 Integration tests

Kinect V1; Kinect V2; RGB; depth; IR; face; body; hands; pointcloud; multisensor;
protocolos.

## 20.3 Hardware tests

Realizar pruebas físicas con los dispositivos disponibles. No declarar una prueba
física superada por haber compilado el proyecto.

## 20.4 Pruebas comparativas Brekel

Cuando sea posible, utilizar el mismo sensor, distancia, iluminación, posición y
escena. Comparar: FPS; latencia; precisión; estabilidad; error de posición; error
de rotación; calidad de landmarks; calidad de esqueleto; calidad de manos;
pointcloud; pérdidas de tracking. Registrar resultados y condiciones.

## 20.5 Pruebas prolongadas

30 minutos; 1 hora; 4 horas; reconexiones; suspensión; reinicio; cambio de sensor;
pérdida temporal de USB. Detectar fugas de memoria, bloqueos y degradación
progresiva.

# 21. ACTUALIZACIÓN COMPLETA DE TODOS LOS APARTADOS DEL REPOSITORIO

Esta tarea es obligatoria y no debe limitarse a los documentos nuevos. Después de
cerrar la auditoría y actualizar el diseño, revisar todos los documentos
existentes. Inventariar todos los archivos Markdown y demás documentación del
repositorio. Revisar individualmente: README.md; CAMBIOS.md; PRUEBAS.md;
CONTRIBUTING.md si existe; documentación de instalación; de arquitectura; de
Kinect V1; de Kinect V2; de drivers; de face tracking; de body tracking; de hand
tracking; de pointcloud; de calibración; de protocolos; de grabación; de
telemetría; de benchmarks; de dependencias; de licencias; de instalación y
distribución; de pruebas; de desarrollo; de API; diagramas; ejemplos; workflows;
scripts de construcción; configuraciones de CI.

No asumir que todos estos archivos existen. Inventariar los reales y crear los que
falten cuando estén justificados.

## 21.1 Coherencia entre documentación y código

Cada afirmación técnica debe estar respaldada por: código existente; test;
resultado de ejecución; prueba física; documentación oficial. Identificar
claramente qué nivel de evidencia tiene cada afirmación.

Eliminar: funciones que ya no existen; versiones incorrectas; referencias
obsoletas; instrucciones de instalación antiguas; dependencias que ya no se
utilizan; características atribuidas a hardware que no las ofrece; funciones
marcadas como terminadas sin pruebas.

## 21.2 Versionado

Unificar la versión del proyecto. Actualmente existe una discrepancia documentada
entre README y CAMBIOS. Establecer una única fuente de versión y sincronizar:
README; CAMBIOS; instalador; assembly version; informes; documentación; releases.

## 21.3 Documentos nuevos

Además de los documentos específicos de Brekel, crear:
`docs/MASTER_ARCHITECTURE.md`; `docs/DEVICE_DISCOVERY.md`;
`docs/CAPABILITY_SYSTEM.md`; `docs/SENSOR_BACKENDS.md`;
`docs/MICROSOFT_SDK_INDEPENDENCE.md`; `docs/KINECT_V1.md`; `docs/KINECT_V2.md`;
`docs/FACE_TRACKING.md`; `docs/BODY_TRACKING.md`; `docs/HAND_TRACKING.md`;
`docs/POINTCLOUD.md`; `docs/MULTISENSOR_FUSION.md`;
`docs/UNIVERSAL_CALIBRATION.md`; `docs/RECORDING_FORMAT.md`;
`docs/API_AND_PROTOCOLS.md`; `docs/DEPENDENCIES_AND_LICENSES.md`;
`docs/HARDWARE_COMPATIBILITY_MATRIX.md`; `docs/IMPLEMENTATION_FEASIBILITY.md`;
`docs/MASTER_TEST_MATRIX.md`; `docs/REPOSITORY_DOCUMENTATION_AUDIT.md`.

No duplicar documentos si ya existe uno equivalente. En ese caso, actualizar el
existente.

# 22. VIABILIDAD: QUÉ SE PUEDE IMPLEMENTAR Y QUÉ NO

Crear obligatoriamente `docs/IMPLEMENTATION_FEASIBILITY.md`. Clasificar cada
función en:

**A. Implementable directamente** — existe acceso a los datos y hay algoritmos o
métodos conocidos.

**B. Implementable con investigación** — es viable, pero requiere comparar
algoritmos, desarrollar prototipos o validar rendimiento.

**C. Implementable parcialmente** — el hardware permite una aproximación, pero no
alcanzar la calidad de otro dispositivo.

**D. Requiere hardware adicional** — por ejemplo, funciones de Ultraleap que
necesitan su sensor físico.

**E. Requiere dependencia externa** — no existe una alternativa independiente
demostrada.

**F. No viable o no justificado** — existe una limitación física, técnica, legal o
de rendimiento que impide justificar su implementación.

Para cada función indicar: motivo; evidencia; dependencias; dificultad;
rendimiento esperado; precisión esperada; limitaciones; alternativas; pruebas
necesarias. No prometer equivalencia con Brekel o Microsoft si no se ha medido.

# 23. PRIORIZACIÓN DE DESARROLLO

## Fase 0: Auditoría

Inventario completo; análisis de dependencias; estado real de módulos;
documentación desfasada; viabilidad; informe de auditoría.

## Fase 1: Arquitectura común

Device discovery; capability system; module registry; sensor abstractions; gestión
de dispositivos; API común.

## Fase 2: Independencia de Microsoft

Auditoría libfreenect; backend Kinect V1; backend Kinect V2; libfreenect2;
eliminación progresiva del SDK; instaladores y drivers.

## Fase 3: Face Tracking

Universal face; Kinect V1; Kinect V2; face shapes; face v2 equivalence;
comparación con Brekel.

## Fase 4: Body Tracking

Universal body; esqueleto normalizado; fusión RGB/depth; multi-person; comparación
con Body v3.

## Fase 5: Hand Tracking

Universal hands; Kinect V1; Kinect V2; RGB; Ultraleap; finger tracking; gestos;
comparación con Brekel Hands.

## Fase 6: PointCloud y multisensor

Pointcloud; calibración; fusión; registro; sincronización; comparación con
PointCloud v3.

## Fase 7: Grabación y OpenVR

Recording universal; reproducción; datos de tracking; comparación con OpenVR
Recorder.

## Fase 8: Interfaz, rendimiento y distribución

UI dinámica; aceleración; instaladores; pruebas; documentación final.

Las fases pueden solaparse cuando las dependencias estén resueltas.

# 24. DOBLE VERIFICACIÓN OBLIGATORIA

Antes de dar por terminado cada apartado:

1. Comprobar que la función existe.
2. Comprobar que compila.
3. Ejecutar sus tests.
4. Comprobar dependencias.
5. Comprobar errores.
6. Comprobar rendimiento.
7. Comprobar compatibilidad.
8. Comprobar documentación.
9. Comprobar que no rompe funciones existentes.
10. Registrar el resultado.

Para funciones dependientes de hardware, distinguir entre: código implementado;
compilación correcta; test simulado; test con datos grabados; test físico;
validación final. No marcar una característica como validada físicamente si no se
ha probado con el sensor real.

# 25. REGLAS PARA EL AGENTE

- No realizar refactorizaciones masivas sin auditoría.
- No duplicar módulos existentes.
- No eliminar funciones que ya funcionan.
- No introducir dependencias sin analizar sus licencias.
- No asumir capacidades de un sensor.
- No confundir capacidades nativas y derivadas.
- No declarar equivalencia sin comparación.
- No dar por hecho que Kinect V1 y V2 funcionan igual.
- No exigir Microsoft SDK cuando exista una alternativa viable.
- No mantener dependencias de Microsoft innecesarias.
- No implementar drivers USB propios sin justificarlo.
- No distribuir licencias ni instaladores de evaluación de terceros.
- Registrar evidencias de las investigaciones con REA.
- Utilizar Craft Anything para prototipos y reconstrucciones cuando aporte valor.
- Mantener la implementación propia independiente.
- Mantener todos los módulos desacoplados.
- Actualizar todos los documentos afectados.
- Mantener una única versión coherente.
- No dejar documentación antigua contradiciendo la nueva.
- No inventar resultados de pruebas.

# 26. PRIMERA TAREA QUE DEBE EJECUTAR EL AGENTE

No comenzar implementando todas las funciones de golpe. Primero:

1. Auditar completamente el repositorio.
2. Crear inventario de archivos.
3. Auditar todas las dependencias de Microsoft.
4. Analizar el backend actual de Kinect V1.
5. Investigar libfreenect2 y la viabilidad de Kinect V2 sin Microsoft SDK.
6. Diseñar Device Discovery y Capability System.
7. Instalar y verificar REA en el propio entorno del agente.
8. Instalar y verificar Craft Anything.
9. Inventariar los cinco productos Brekel.
10. Verificar instaladores y licencias de evaluación.
11. Investigar cada producto mediante REA y Craft Anything.
12. Elaborar la matriz de equivalencia funcional.
13. Elaborar la matriz de viabilidad.
14. Actualizar todos los documentos del repositorio.
15. Ejecutar compilación, tests y verificaciones disponibles.
16. Presentar un informe final con lo que se puede implementar, lo que necesita
    investigación, lo que requiere hardware y lo que no es viable.

**No dar por finalizada esta primera tarea hasta que el inventario del repositorio
y la matriz de documentación estén completos.**

# 27. RESULTADO FINAL

Simtrack.Bridge debe terminar siendo una plataforma propia de captura y seguimiento
multisensor. Conectar un dispositivo debe activar automáticamente sus capacidades
compatibles. Kinect V1 y V2 deben funcionar mediante backends independientes de
Microsoft siempre que sea técnicamente viable. Face Tracking, Body Tracking, Hand
Tracking y PointCloud deben ser módulos universales y desacoplados. Las funciones
de Brekel deben haber sido investigadas sistemáticamente y reconstruidas
funcionalmente en implementaciones propias, aprovechando la autorización facilitada
y las herramientas REA y Craft Anything. El repositorio debe quedar completamente
actualizado, coherente, documentado y verificado.

**El objetivo no es construir una colección de parches para Kinect. Es construir
nuestra propia plataforma de captura, percepción y tracking, capaz de adaptarse
automáticamente al hardware que tenga conectado.**