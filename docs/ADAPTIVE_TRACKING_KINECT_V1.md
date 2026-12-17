# Propuesta: seguimiento adaptativo de cabeza para Kinect v1

**Estado:** fases 1 y 2 implementadas en el host detrás de `--roi` (opt-in):
RoiTracker con predictores intercambiables (`--predictor=ema|alphabeta|kalman`),
máquina de estados con reacquisitions progresivas, detección por recorte
letterbox con respaldo global, telemetría `roi=`/`est=`, depuración
`--roi-debug`, 151 comprobaciones unitarias y A/B por replay `.skrec`
(PRUEBAS §29-§30). Kalman es el predictor por defecto de la ruta ROI (mejor
error de predicción y retención en dos pasadas de replay).
El A/B muestra mejor retención y CPU/fps iguales, pero yaw/roll difieren ~3-4°
de mediana frente a la ruta global, así que sigue apagada por defecto.
Pendiente: resolver esa diferencia, validación en vivo con sensor y la palanca
de CPU real (la ruta de captura, no YuNet — PRUEBAS §30).  
**Fecha:** 2026-12-17  
**Ámbito:** `Simtrack.Kinect` / host libfreenect.  
**Objetivo:** mejorar a la vez la precisión en la zona habitual de uso y la libertad de movimiento dentro de todo el campo de visión físico del Kinect v1.

> Esta propuesta toma como inspiración la estabilización electrónica de cámaras de acción (capturar el encuadre completo y trabajar sobre una región interior móvil), pero **no propone estabilizar ni recortar la pose de salida**. En Simtrack necesitamos conservar el movimiento real de la cabeza. La ROI solo debe acelerar y robustecer la detección; las coordenadas y la pose se calculan siempre en el sistema de referencia de la imagen/cámara completa.

## 1. Situación actual del proyecto

El repositorio ya dispone de una base funcional que debe conservarse:

- Captura Kinect v1 mediante **libfreenect**, con RGB/IR conmutables y profundidad en milímetros.
- RGB a 640×480 y aproximadamente 30 fps; la aplicación puede publicar la última pose a mayor frecuencia, pero eso no aumenta la frecuencia real de captura.
- Detección YuNet + landmarks LBF en RGB; Haar + LBF en modo IR.
- Profundidad usada para Z, con validaciones y caída a estimación por tamaño de cara cuando no hay profundidad fiable.
- Sincronización/validación de antigüedad de RGB y profundidad, guardas de pose, calidad, reacquisition gate y One Euro / filtrado de pose.
- Telemetría por etapas, CSV de poses y banco de grabación/reproducción FakeNect mediante sesiones `.skrec`.

La lista de mejoras ya identifica como pendiente la **ROI con seguimiento para YuNet**. Esta propuesta amplía ese punto y lo convierte en un diseño de seguimiento adaptativo RGB + profundidad, con recuperación global y pruebas reproducibles.

## 2. Objetivos y no objetivos

### Objetivos

1. Mantener la precisión y estabilidad en la posición habitual frente al monitor.
2. Permitir desplazamientos laterales, verticales y longitudinales más amplios sin perder innecesariamente la detección.
3. Reducir el coste de detección cuando la cara está localizada, sin quedar atrapados en una ROI incorrecta.
4. Recuperar la cara de forma controlada después de una o varias detecciones perdidas.
5. Aprovechar la profundidad como evidencia adicional, sin asumir que el mapa de profundidad identifica por sí solo una cabeza.
6. Mantener la pose expresada en coordenadas de cámara completas y preservar el protocolo UDP actual.
7. Poder comparar el algoritmo nuevo con el actual mediante los mismos ficheros `.skrec`.

### No objetivos / límites físicos

- No amplía el campo de visión óptico ni recupera una cabeza que haya salido del encuadre del sensor.
- No aumenta los 30 fps reales de captura RGB.
- No debe aplicar estabilización de imagen a la pose publicada ni cancelar los movimientos reales de cabeza.
- No debe depender de Near Mode, del esqueleto del SDK de Microsoft ni de una IMU: el camino actual del proyecto es libfreenect y el Kinect v1 no proporciona una IMU utilizable por este diseño.
- No se cambia el formato UDP, los puertos, FreeTrack/NPClient ni la lógica de fusión de la aplicación.

## 3. Diseño propuesto

### 3.1 Captura completa como referencia inmutable

Conservar cada frame RGB y profundidad completos. Toda ROI se define como una ventana de búsqueda en coordenadas del frame original.

Cada detección debe guardar:
- Caja facial y landmarks en coordenadas globales de imagen.
- Centro, tamaño y escala de la cara.
- Timestamp/edad del frame y, cuando exista, referencia al frame de profundidad asociado.
- Calidad de detección, confianza de landmarks y calidad de profundidad por separado.

Si el detector se ejecuta sobre un recorte, sumar el offset de la ROI a todos los puntos y cajas antes de cualquier cálculo de pose. Nunca alimentar a PnP con coordenadas locales del recorte sin transformarlas.

### 3.2 ROI dinámica y pirámide de búsqueda

Mantener una ROI principal alrededor de la última cara válida, predicha al timestamp del frame nuevo.

La ROI se adapta según:
- Velocidad y aceleración estimadas del centro facial.
- Tamaño y variación de escala de la cara.
- Incertidumbre del predictor.
- Calidad de YuNet/Haar y de LBF.
- Tiempo desde la última detección válida.

Comportamiento:
- **Tracking estable:** ROI compacta, con margen suficiente para movimientos normales.
- **Movimiento rápido o incertidumbre creciente:** ampliar la ROI en función de la covarianza/ incertidumbre y la velocidad estimada.
- **Detección débil:** ampliar ROI y relajar temporalmente la restricción espacial, sin aceptar automáticamente cualquier cara.
- **Pérdida:** ejecutar búsqueda global y mantener el gate de reacquisición existente.
- **Reacquisición:** tras validar la nueva cara, recentrar la ROI progresivamente; no saltar a una detección aislada.

No usar un tamaño fijo de recorte como única estrategia. Debe existir siempre una ruta de búsqueda global para evitar el bloqueo permanente en una ROI equivocada.

### 3.3 Predicción de movimiento

Evaluar un predictor ligero (Kalman o alpha-beta) para el estado 2D de la cara:

`[cx, cy, vx, vy, w, h, vw, vh]`

La predicción sirve para colocar la ROI y asociar detecciones, no para sustituir los landmarks medidos ni para inventar una pose cuando no hay evidencia.

Comparar al menos:
- Predictor actual / extrapolación existente como baseline.
- Kalman constante-velocidad con ruido adaptativo según calidad.
- Opcionalmente alpha-beta como alternativa de menor complejidad.

La predicción debe limitarse temporalmente y reiniciarse o degradarse cuando la incertidumbre supere un umbral. Evitar extrapolaciones largas que produzcan una ROI fuera de imagen.

### 3.4 Profundidad como evidencia auxiliar

Usar profundidad para:
- Estimar Z y su dispersión en una región asociada a la cara.
- Rechazar muestras incompatibles con la distancia/continuidad esperada.
- Ayudar a distinguir una detección facial de un fondo claramente más lejano, cuando la geometría y la sincronización lo permitan.
- Ajustar el tamaño esperado de la cara y el margen de la ROI.

Investigar una máscara de profundidad local robusta (mediana, MAD, percentiles y conectividad) alrededor de la cara. No asumir que el punto central de la caja es profundidad facial válida: pelo, gafas, huecos, fondo y bordes pueden contaminarla.

La profundidad no debe convertirse inicialmente en un detector autónomo de cabeza. La segmentación 3D/ICP/Procrustes queda como experimento posterior, separado del camino principal.

Respetar el comportamiento actual de sincronización y no mezclar frames RGB/profundidad cuya antigüedad exceda el límite configurado. No asumir que los timestamps nativos de vídeo y profundidad son directamente comparables: la documentación actual registra esa limitación.

### 3.5 Modos de operación

Ofrecer dos perfiles seleccionables, compartiendo el mismo motor:

**Precision**
- Prioriza estabilidad y precisión en la zona habitual.
- ROI inicial más conservadora y predictor menos agresivo.
- Reacquisición global disponible.
- No añade suavizado de pose por el mero hecho de usar ROI.

**Extended FOV**
- Prioriza tolerancia a desplazamientos laterales/verticales y cambios de distancia.
- ROI con margen adaptativo más amplio y crecimiento más rápido ante incertidumbre.
- Búsqueda global periódica o activada por incertidumbre, con frecuencia configurable.
- Mantiene las mismas validaciones de identidad geométrica, calidad y reacquisición.

Los nombres son perfiles de comportamiento, no promesas de ampliar el FOV físico. Los parámetros concretos deben salir de mediciones, no de valores arbitrarios.

## 4. Pipeline de referencia

1. Recibir frame RGB completo y el frame de profundidad disponible.
2. Consultar el estado temporal del tracker y predecir el centro/escala de cara.
3. Construir ROI acotada al frame completo.
4. Ejecutar YuNet en ROI; ejecutar búsqueda global según estado, incertidumbre y política anti-deriva.
5. Asociar detecciones usando posición, escala, geometría facial y calidad; no solo cercanía al centro.
6. Ejecutar LBF y validar landmarks.
7. Convertir todos los puntos a coordenadas globales del frame.
8. Estimar pose con los métodos actuales, sin alterar su sistema de referencia.
9. Evaluar profundidad y sincronización; estimar Z o aplicar el fallback existente.
10. Actualizar predictor, tamaño/margen de ROI y estado de tracking.
11. Pasar la pose y sus métricas al pipeline actual de calidad, filtrado y salida.
12. Registrar métricas para comparar contra el baseline.

El modo IR debe conservar su detector actual Haar + LBF. La estrategia de ROI debe poder compartirse, pero los umbrales de detección/calidad no deben asumirse idénticos a YuNet RGB.

## 5. Estados del tracker

Propuesta de máquina de estados:

- **Searching:** búsqueda global; aún no hay cara confirmada.
- **Acquiring:** candidato detectado; acumular evidencia antes de fijar el tracking.
- **Tracking:** ROI local y predicción activa.
- **Uncertain:** calidad baja o incertidumbre alta; ampliar ROI y aumentar búsquedas globales.
- **Lost:** no hay evidencia válida; no publicar una pose falsa. Aplicar las reglas de continuidad/gate existentes.
- **Reacquiring:** búsqueda global con validación de varias detecciones consecutivas antes de volver a Tracking.

Los tiempos y número de detecciones deben partir de los gates actuales y ajustarse mediante replay, no duplicar ni contradecir el reacquisition gate ya implementado.

## 6. Diagnóstico y visualización

Añadir a la vista de cámara/diagnóstico, preferiblemente activable:

- Rectángulo de ROI actual y su margen.
- Centro predicho y centro detectado, con colores distintos.
- Caja facial global y landmarks.
- Estado (Searching/Acquiring/Tracking/Uncertain/Lost/Reacquiring).
- Motivo de ampliación o búsqueda global.
- Edad del último frame y de la evidencia de profundidad.
- Confianza de detector, calidad de landmarks y calidad de profundidad por separado.
- Tiempo de YuNet/Haar, LBF, pose y profundidad.
- Contador de búsquedas globales, pérdidas, falsas asociaciones y reacquisiciones.

No renderizar overlays ni componer previews en el camino crítico si no hay cliente de preview, respetando la optimización existente.

## 7. Configuración propuesta

Introducir configuración versionada y con defaults seguros. Nombres orientativos, sujetos a la convención real del código:

- `TrackingRoiEnabled`
- `TrackingMode` = `Precision` / `ExtendedFov`
- `RoiBaseMargin`
- `RoiMaxScale`
- `RoiUncertaintyGain`
- `GlobalSearchIntervalFrames`
- `GlobalSearchOnLowConfidence`
- `PredictorType` = `Baseline` / `Kalman` / `AlphaBeta`
- `PredictorMaxHorizonMs`
- `DepthAssistEnabled`

No exponer todos los parámetros al usuario en la primera iteración. Empezar con perfiles y diagnósticos; mantener los parámetros experimentales internos hasta tener datos. Los ajustes antiguos deben seguir cargando sin cambios y los defaults deben preservar el comportamiento actual mientras la función esté desactivada.

## 8. Plan de implementación incremental

**Fase 0 — Baseline**
- Identificar las clases exactas de captura, detección YuNet, LBF, pose, profundidad y telemetría.
- Congelar un conjunto de sesiones `.skrec` representativas.
- Medir el comportamiento actual: detecciones válidas, pérdidas, reacquisición, jitter, latencia y CPU.
- No cambiar todavía el resultado de pose.

**Fase 1 — ROI YuNet sin cambiar la pose**
- Implementar ROI local con transformación correcta a coordenadas globales.
- Añadir fallback global y asociación de detecciones.
- Feature flag desactivado por defecto.
- Tests unitarios para clipping, offsets, escalado y límites de imagen.

**Fase 2 — Predictor y adaptación**
- Añadir predictor configurable.
- Adaptar margen/escala según incertidumbre y velocidad.
- Añadir estados y recuperación anti-deriva.
- Comparar Baseline, Kalman y alpha-beta en replay.

**Fase 3 — Profundidad auxiliar**
- Asociar muestras de profundidad a la región facial.
- Añadir estadísticas robustas y métricas de validez.
- Usar profundidad para calidad/escala/ROI solo si mejora los resultados medidos.
- Mantener fallback actual de Z.

**Fase 4 — Perfiles y UI**
- Incorporar Precision y Extended FOV.
- Mostrar ROI/estado/diagnóstico en preview.
- Mantener controles avanzados ocultos hasta estabilizar parámetros.

**Fase 5 — Validación y activación**
- Comparar sesiones y hardware real.
- Activar por defecto solo si no hay regresión significativa y los objetivos de movilidad se cumplen.
- Documentar limitaciones, parámetros y resultados en PRUEBAS.md y CAMBIOS.md.

## 9. Plan de pruebas y criterios de aceptación

Usar FakeNect / `.skrec` para repetir exactamente los mismos frames y separar regresiones algorítmicas de variaciones de captura. Añadir sesiones reales con verdad de referencia cuando sea posible.

Matriz mínima:
- Posición habitual quieta y micro-movimientos.
- Desplazamientos laterales y verticales progresivos hasta los límites visibles.
- Movimiento rápido y cambio brusco de dirección.
- Acercamiento/alejamiento y cambios de escala.
- Oclusión parcial y pérdida completa temporal.
- Fondo con objetos a distintas distancias.
- Gafas, barba y gorra.
- RGB normal, baja luz y conmutación RGB→IR.
- Profundidad inválida, huecos y desincronización.
- Sesión larga para detectar deriva, memoria y degradación.

Métricas:
- Recall de detección y porcentaje de frames con pose válida.
- Pérdidas por minuto y tiempo de reacquisición (p50/p95).
- Falsas asociaciones y saltos de centro/pose.
- Error de posición/pose frente a referencia, cuando exista.
- Jitter en reposo y durante micro-movimientos.
- Latencia por etapa (p50/p95), CPU y frecuencia de búsqueda global.
- Porcentaje de frames procesados en ROI frente a frame completo.

Criterios:
- La función desactivada reproduce el baseline.
- ROI nunca impide una búsqueda global de recuperación.
- No se aceptan coordenadas locales de recorte en el cálculo final de pose.
- No se publican saltos de pose por una detección aislada.
- Precision no empeora el jitter/latencia de forma significativa frente al baseline.
- Extended FOV reduce pérdidas y tiempo de reacquisición en desplazamientos amplios sin disparar falsas asociaciones.
- La profundidad solo se usa cuando pasa los controles de validez/sincronía.
- No cambia el protocolo UDP ni la compatibilidad con la aplicación.

Los umbrales numéricos finales deben fijarse tras obtener el baseline y las sesiones de referencia; no se inventan en esta propuesta.

## 10. Riesgos y decisiones abiertas

- **ROI demasiado estrecha:** se resuelve con incertidumbre, crecimiento rápido y búsqueda global.
- **Deriva hacia otra cara/objeto:** asociación por geometría/calidad, gate temporal y reacquisición confirmada.
- **Recorte y coordenadas inconsistentes:** todas las detecciones vuelven a coordenadas globales antes de LBF/PnP.
- **Profundidad contaminada:** estadísticas robustas y uso auxiliar, no detector único.
- **Coste de búsqueda global:** medir frecuencia y coste; priorizarla cuando el tracker esté incierto.
- **IR diferente de RGB:** mantener parámetros y detector propios; no asumir YuNet en IR.
- **FOV físico limitado:** documentar el límite; la ROI dinámica aprovecha el encuadre, no lo amplía.

## 11. Referencias internas

- `README.md`: arquitectura y captura libfreenect actual.
- `CAMBIOS.md`: pendiente “ROI con seguimiento para YuNet” y exploratorios de profundidad.
- `PRUEBAS.md`: protocolo de mediciones, FakeNect y sesiones de referencia.
- `Simtrack.Replay` / FakeNect: base para comparar algoritmos sin Kinect conectado.

---

**Resumen:** implementar primero una ROI dinámica para YuNet sobre RGB, manteniendo el frame completo como sistema de coordenadas y una búsqueda global de recuperación. Añadir predicción y profundidad auxiliar solo con pruebas A/B sobre sesiones grabadas. Los dos perfiles (Precision y Extended FOV) deben compartir el mismo núcleo y no modificar la pose real ni el protocolo de salida.
