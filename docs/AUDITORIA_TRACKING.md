# AUDITORIA_TRACKING — la ruta de tracking (FASE 2 del plan maestro)

Última actualización: 2026-12-17 (PR #44). Complementa
`docs/AUDITORIA_CAPTURA.md` (captura) y el plan maestro de seguimiento
adaptativo. Formato: qué hace hoy la ruta, responsabilidades mezcladas,
problemas y riesgos confirmados, y cambios con su verificación.

## 1. La ruta actual, por etapas

Entrada: frame RGB 640×480 (IR en luz baja) desde `FreenectHost`. Etapas por
frame en `RgbHeadPose`:

1. **Predicción de ROI** (opcional, opt-in): `RoiTracker.TryPredict` → recorte
   letterbox centrado en lienzo 416×312 a la escala de entrenamiento; si falla,
   frame completo.
2. **Detección**: YuNet sobre el lienzo 416×312 (RGB: resize lineal; IR: gamma
   + CLAHE 4.0). Cada candidata trae caja, confianza (columna 5 de YuNet) y 5
   puntos de referencia.
3. **Asociación**: `FaceAssociation.Select` (PR #44): distancia al último centro
   conocido (hint) normalizada por el tamaño de referencia, consistencia de
   tamaño con la cara anterior y confianza de YuNet; puertas duras de 260 px de
   distancia y de relación de áreas [0.35, 2.8]; respaldo histórico a la caja
   mayor (sin hint o todas fuera de puerta).
4. **Puntos faciales**: recorte de la caja → CLAHE 3.0 → Facemark LBF 68 puntos.
5. **Pose**: solvePnP (modelo en fórmula 2D, iterativo) + PnP alternativo opcional
   → yaw/pitch/roll + X/Y/Z.
6. **Validación** (host): error de reproyección, rango, spike, calidad y edad.
7. **Filtrado y salida**: One Euro / cuaterniones → pose por UDP.

Estado y quién lo posee:

- **RoiTracker** (ruta ROI): fuente única de verdad de la máquina de estados
  S/A/T/U/L, centro, tamaño, velocidad, escala, confianza, edad y re-adquisición.
- **Host**: hint (última cara aceptada), filtros temporales, última X/Y/Z.
- **RgbHeadPose**: hint y tamaño de la última caja aceptada (referencia de la
  asociación); ya no duplica estado de predicción espacial.

## 2. Responsabilidades mezcladas (punto 2.1 del plan)

- Antes de PR #44: detección, asociación y primera validación estaban en
  línea dentro de `RunDetection`: la selección era «la más cercana al hint» o
  «la mayor», con corte de 260 px, **sin usar la confianza de YuNet ni la
  consistencia de tamaño**. Con dos caras en cuadro podía engancha la pequeña
  cercana o la grande ajena.
- Después de PR #44: la asociación es una capa independiente
  (`FaceAssociation.cs`, testeable con candidatas sintéticas). La validación
  sigue repartida: `RgbHeadPose` (tamaño mínimo 40 px) y el host
  (error/rango/spike/calidad). Se acepta como reparto documentado; un
  refactor que una todas las puertas no es urgente.
- Duplicación de estado: el host guarda la última cara y los filtros porque es
  el respaldo cuando la ruta ROI está desactivada; documentado como reparto
  (host = fuente del hint; RoiTracker = fuente de la ruta ROI), no como bug.

## 3. Estado de cada punto del plan maestro

- **2.2 Asociación**: implementada en PR #44. No se usa: consistencia de
  profundidad (la profundidad llega después de la asociación; escenario de un
  solo usuario → valor bajo). Registrado como hueco (T3).
- **2.3 Modelo de estado**: RoiTracker es la fuente única de verdad de la ruta
  ROI (centro, velocidad, tamaño, escala, confianza, edad, estado de
  recuperación). La ruta global no tiene estado espacial más allá del hint.
- **2.4 Predictor espacial**: EMA / α-β / Kalman implementados y comparados
  (PRUEBAS §30); Kalman es el defecto en la ruta ROI. La ruta global tenía el
  hint como la última cara aceptada (envejecce en movimiento rápido, T1); desde
  PR #45 el hint global pasa por `SpatialHint` (EMA de velocidad recortada que
  lidera el último centro aceptado y se reinicia en pérdida).
- **2.5/2.6/2.7 ROI**: letterbox a escala de entrenamiento; margen adaptativo
  que incluye escala; niveles de búsqueda según estado (ROI pequeña en tracking,
  ampliada en miss/uncertain, frame completo en Lost); multi-escala por
  escalado del margen; búsqueda progresiva (PR #40/#41).
- **2.8 Puertas de re-adquisición**: auditadas: puerta de hint (ahora dentro de
  `FaceAssociation`, consciente de escala desde PR #45: [260, 520] px según el
  tamaño de referencia), tamaño mínimo 40 px, error/rango/spike del host;
  re-adquisición de RoiTracker con 3 hits limpios y re-centrado progresivo.
  Riesgos confirmados: asociación falsa con varias caras (mitigado en PR #44).
- **2.9 Separación de predicciones**: centro/tamaño/velocidad son componentes
  separados del estado Kalman; la profundidad no se predice (se mide por frame)
  y la orientación tampoco (se filtra por frame). Documentado, sin cambio.

## 4. Problemas y riesgos confirmados

| # | Problema | Evidencia | Gravedad | Acción |
|---|----------|-----------|----------|--------|
| T1 | La ruta global no tiene predicción de velocidad: el hint envejecce en movimiento rápido | código (sin predictor fuera de ROI) | media | **resuelto en PR #45**: `SpatialHint` (EMA de velocidad recortada por eje) para el hint global |
| T2 | Puerta de 260 px en píxeles absolutos: depende de la escala (cara cerca vs lejos) | código + PRUEBAS | media | **mitigado en PR #45**: puerta consciente de escala [260, 520] px; el suelo de 260 px en caras lejanas sigue apoyándose en tamaño y confianza |
| T3 | La asociación no usa profundidad | código | baja | un solo usuario; registrado |
| T4 | Validación repartida entre detector y host | código | baja | documentado; refactor no urgente |
| T5 | La ruta ROI es opt-in: el tracking por defecto usa la ruta global | código/banderas | — | intencional (evidencia antes que intuición) |

## 5. Cambios de PR #44

- `FaceAssociation.cs`: capa de asociación independiente (distancia normalizada
  por tamaño de referencia + consistencia de tamaño + confianza de YuNet;
  puertas duras; respaldo a la caja mayor).
- `RgbHeadPose.cs`: lectura de la confianza de YuNet (columna 5) en ambas rutas
  de detección (ROI y global); selección vía `FaceAssociation`; registro del
  tamaño de la última caja aceptada como referencia.
- 6 tests unitarios nuevos con candidatas sintéticas: sin hint → mayor;
  candidata única; tamaño+confianza ganan a la cercana pequeña; empate de
  distancia y tamaño → mayor confianza; puerta de tamaño; todas fuera de puerta
  → mayor.
- `Build-Kinect.ps1` y `Simtrack.Tests.csproj` incluyen el nuevo fichero.

### PR #45 (T1 + T2)

- `SpatialHint.cs`: EMA de velocidad del centro (recortada a ±60 px/eje/frame)
  que predice el centro del siguiente frame; se reinicia en pérdida de
  detección. El host lo usa para el hint global (antes: último centro plano).
- `FaceAssociation.cs`: puerta de distancia consciente de escala
  `clamp(2.6 × tamaño de referencia, 260, 520)` px; sin tamaño de referencia se
  mantiene los 260 px absolutos.
- 8 tests nuevos (2 de puerta escalada y suelo; 6 de `SpatialHint`: primer
  centro, convergencia de la EMA, recorte por eje, reinicio en pérdida).

## 6. Tests y resultados

- Suite: 166/166 (152 anteriores + 6 de asociación + 2 de puerta escalada + 6
  de `SpatialHint`). Tras PR #46 (Fase 3): 171/171 (+5 de `DepthStats`); ver §8.
- Regresión por replay (sesión de referencia, ventana de 75 s, host viejo vs
  nuevo): mismo perfil — frames/poses 26/25, `err` 3-5, `prof=ok`, `dist=72`,
  `roi=0`, `est=-`, `age50/95` 6/7. Sesión de una cara: la selección no cambia;
  la diferencia de `det50` (3.0→3.4) es ruido de CPU, no de lógica.
- Regresión por replay tras PR #45 (misma ventana): mismo perfil —
  frames/poses 27-28, `err` 3.9-4.4, `prof=ok`, `dist=72`, `roi=0`, `est=-`,
  `age50/95` 6/7.
- Sensor físico: este cambio no altera el comportamiento con una cara; la
  prueba física multi-cara (dos personas en cuadro) queda pendiente (T-§7).

## 7. Pendientes

- Consistencia de profundidad en la asociación (T3).
- Prueba física multi-cara (requiere sensor y una segunda persona).
- Validación física del `SpatialHint` en movimiento rápido real (el replay de
  referencia es de movimiento lento; el recorte a ±60 px/eje es conservador).
- Uso de la profundidad para escala/ROI «solo si mejora los resultados
  medidos» (Fase 3 del plan del repo): el A/B útil necesita sensor físico; por
  ahora la profundidad solo alimenta Z, calidad y la métrica de validez (§8).

## 8. Fase 3 — profundidad auxiliar (PR #46)

El plan del repo (`ADAPTIVE_TRACKING_KINECT_V1.md`, Fase 3) pide asociar
muestras de profundidad a la región facial con estadísticas robustas y métricas
de validez, y usar la profundidad para calidad/escala/ROI solo si mejora lo
medido, manteniendo el respaldo de Z actual.

### Qué hay ahora

- `DepthStats.cs` nuevo: estadística robusta de la región central facial
  (mediana + MAD) más **razón de validez** (muestras válidas entre los píxeles
  de la región). La mediana ya era la estadística robusta de siempre; lo nuevo
  es la métrica de validez: una región grande con 20 muestras sueltas es ruido,
  no una medida. Con validez < 0.10 la medida se descarta y la Z cae al
  respaldo existente (último valor o tamaño de cara), que queda intacto.
- `CentralDepthMm` delega en `DepthStats.MedianRegion` y expone la validez; la
  telemetría publica `dval=` (razón de validez del último frame aceptado).
- Filtro de rango 400-2000 mm y recuento mínimo de 20 muestras: sin cambios.

### Mediciones (replay de referencia, ventana de 75 s)

- `dval=0.94` en sesión limpia: la puerta de validez (0.10) queda inactiva
  donde la captura es buena, y el perfil de telemetría no cambia
  (frames/poses 25-27, `err` 4-5, `prof=ok`, `dist=72`, `roi=0`, `est=-`).
- Tests unitarios nuevos (5): región densa, región dispersa descartada por
  validez, oclusión parcial, fuera de rango descartado y región recortada por
  el borde. Suite: 171/171.

### Lo que NO se adopta todavía

- Usar la profundidad para escala/ROI: el plan exige mejora medida; el A/B
  útil necesita sensor físico (el replay es de movimiento lento y una cara).
  Registrado en §7.

## 9. Fase 4 — perfiles de comportamiento (PR #49)

El plan (Fase 4) pide perfiles seleccionables que compartan el mismo motor.

### Qué hay ahora

- `TrackingProfile.cs` nuevo: perfiles nombrados `precision` y `extended`
  que solo cambian márgenes/cadencias del `RoiTracker`; la pose, las
  validaciones y el protocolo de salida no se tocan.
  - `precision` reproduce los **defaults medidos** del host (PRUEBAS 29:
    margen base 0.15; PRUEBAS 30: Kalman como predictor; sin global
    programada).
  - `extended` amplía el margen adaptativo (0.25 base, ganancias de
    velocidad/perdida/escala mayores), tolera más frames perdidos/rancios y
    programa **global cada 30 frames** (`GlobalSearchEveryFrames` en
    `RoiTracker`): la global periódica es el mecanismo del plan para
    desplazamientos amplios que el predictor no ve.
- Flag del host `--profile=precision|extended` (vacío = defaults, el
  comportamiento de referencia); `--roi-margin=` explícito gana al perfil.
- Defaults preservados: sin flag, el comportamiento no cambia (verificado por
  replay).

### Mediciones

- Tests nuevos (7): perfil desconocido rechazado; `precision` igual a los
  defaults medidos; `extended` aplica margen/cadencia; ROI de `extended` más
  amplia que `precision` con la misma detección y movimiento; global
  programada no bloquea el primer frame, fuerza global en la cadencia y
  recupera después. Suite: 178/178.
- Replay de referencia (ventana de 75 s) con defaults: mismo perfil
  (frames/poses 26/26, `err` ~5, `prof=ok`, `dist=73`, `roi=0`, `est=-`,
  `dval=0.93`).

### Pendiente de Fase 4

- A/B físico de `extended` contra `precision` (criterio del plan: menos
  pérdidas/reacquisición en desplazamientos amplios sin falsas
  asociaciones) y máquina de estados/preview visibles (siguiente slice).

### Slice 2: motivos y contadores del rastreador (PR #50)

La propuesta §6 pide ver por qué se amplía la ROI o se busca en global, y
contar pérdidas/reacquisiciones. Hecho:

- `RoiTracker`: `LastGlobalReason` (motivo del último fallo: `disabled`,
  `no-face`, `lost`, `missed`, `stale`, `scheduled`, `too-small`, `too-big`;
  `-` cuando la última predicción tuvo éxito), contadores `Misses` y
  `Reacquires`.
- Telemetría: `g=` (frames globales), `m=` (perdidos), `r=` (requisiciones) y
  `gr=` (motivo). El parser (`HostTelemetry`) los expone como
  `GlobalFrames`/`Misses`/`Reacquires`/`GlobalReason`.
- Tests (4): motivo sin cara, motivo de éxito, motivo `lost` tras perdidas
  suficientes y conteo de reacquisition. Suite: 182/182.
- Replay (75 s, ROI apagada): `g=0;m=0;r=0;gr=-` y perfil idéntico.

Pendiente: preview visible (slice 3) y A/B físico de perfiles.

### Slice 3: overlay de diagnóstico en el preview (PR #51)

La propuesta §6 pide ver el diagnóstico en la vista de cámara, solo cuando hay
cliente de preview (el camino crítico no se toca sin cliente). Hecho en
`ComposePreview` (ya condicionado a `PreviewWanted()`):

- Rectángulo de ROI (amarillo) con la última ventana propuesta
  (`RoiTracker.LastRoiX/Y/W/H`, -1 hasta la primera predicción con éxito).
- Cruz magenta en el centro predicho; el centro detectado ya lo marca el
  rectángulo verde de la cara.
- Banda oscura con `est <estado>  roi <W>x<H>  <motivo>  g= m= r=` (el fondo
  oscuro es necesario: sobre ventanas claras el texto blanco desaparecía).
- `SIMTRACK_PREVIEW_SNAPSHOT_EVERY=1` reescribe el snapshot en cada frame en
  vez de solo en el primero (verificación del overlay con replay); el modo por
  defecto no cambia.

Verificado con replay `--roi --preview --preview-snapshot=`: overlay visible
con cara detectada (`est T`, ROI 230x173, `g=1 m=0 r=0`) y perfil intacto.

Pendiente: A/B físico de perfiles (slice 4).

### Slice 4: A/B físico (PR #52, medición)

Dos corridas en vivo con movimientos guiados (PRUEBAS 40). `extended`: global
programada activa, pérdidas cubiertas recuperadas (`m=80 r=3`, `est=T`),
`roi=94-95`, sin falsas asociaciones (`gate=0`). `precision`: sin pérdidas en
esta sesión (`m=0`), poses caen en los giros por el gate de error. El
criterio completo del plan (menos pérdidas de `extended` que de `precision`
bajo estrés) requiere una corrida donde `precision` pierda el rastro; queda
pendiente y registrado.
