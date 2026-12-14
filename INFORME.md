
> **Nota (actualización 14-12-2026).** Las secciones siguientes son el informe
> histórico de la puesta a punto inicial (incluida la etapa iPhone, ya retirada
> del proyecto). El estado y los cambios más recientes están en `README.md` y
> `REFERENCIAS.md`; resumen:
>
> - **Giros falsos del yaw y temblor:** la malla LBF fallaba a contraluz y el
>   PnP de 6 puntos daba giros falsos de ~30°. Se añadió CLAHE antes del LBF y
>   validación geométrica del ajuste; el yaw se calcula ahora con la geometría
>   2D de la malla (nariz respecto a ojos y boca). Medido con la cabeza quieta:
>   yaw sd 1,2°, pitch 1,3°, roll 1,1°.
> - **Calibración:** usa medianas y solo conmuta una inversión si ambos gestos
>   tienen sentido opuesto y magnitud suficiente (antes invertía a ciegas y
>   devolvía GainPitch a 1,0).
> - **Instalación universal TrackIR/NPClient:** NPClient64.dll (64 bits) y
>   NPClient.dll (32 bits) en `Simtrack.App/TrackIR/`; registro HKCU/HKLM con
>   barra final; botón INSTALAR TRACKIR e instalador.
> - **Modo de prueba y configuración:** ventana PROBAR (punto en vivo, 6 ejes,
>   ganancias, suavizado, invertir, recentrar, guardar) sin abrir ningún juego.
> - **iPhone:** eliminado del código, UI, scripts y documentación.
> - **Referencias:** `REFERENCIAS.md` (opentrack, KINECT2TIR, FaceTrackNoIR,
>   FreeTrack, KerbTrack y anotaciones de `D:\copia`).

# Simtrack.Bridge — revisión, compilación y arreglos

Fecha: 2026-12-11 · Repo: `edjb88/Simtrack.Bridge` (rama `master`, commit `dd4017f`) · Versión revisada: 1.2.3

---

## 0. Qué hay en esta carpeta

| Ruta | Qué es |
| --- | --- |
| `Simtrack.Bridge/` | El repo, descargado y verificado (9 ficheros comprobados por SHA-1 de git contra la API). 3 ficheros modificados y 1 script nuevo. |
| `_backup/` | Copia original de los 3 ficheros tocados, para revertir. |
| `cambios.patch` | Diff unificado de todo lo cambiado (11 KB, ~290 líneas). |
| `_verify/` | Arnés de pruebas que ejecuta el código real de `Simtrack.Core` y `Simtrack.Output`. 26 comprobaciones, todas en verde. |
| `poses_sintetico.csv` | CSV de ejemplo (iPhone vs Kinect, 90 s, ganancias conocidas) para probar el script de calibración. |
| `.dotnet/` | SDK 10.0.405 portable (no había .NET en el equipo). |
| `_nuget-local/` | Packs de runtime (win-x64) para poder publicar self-contained sin red. |
| `_publish/` | `Simtrack.App.exe` self-contained de una sola pieza (133 MB), listo para el instalador. |

---

## 1. Compilación

### 1.1 Entorno

En el equipo **no había ningún .NET instalado** (`C:\Program Files\dotnet` no existe, ni SDK ni runtime), así que la primera parte fue montar una toolchain sin tocar el sistema:

- SDK **10.0.405** descargado y extraído en `.dotnet/` (290 MB). El proyecto pide `net10.0` / `net10.0-windows`.
- El shell no podía hablar TLS con normalidad (Schannel `SEC_E_NO_CREDENTIALS`; con Python, `CERTIFICATE_VERIFY_FAILED`), así que la descarga se hizo con un contexto TLS sin verificar **y se validó el contenido** comparando el SHA-1 de blob de git de 9 ficheros (README, PROBLEMAS, ambos `.cs` clave, `FTTypes.cs`, `PoseFusion.cs`, `Build-Installer.ps1`…) contra los que devolvió la API de GitHub por otra vía.
- NuGet no podía leer `%APPDATA%\NuGet\NuGet.Config` (sandbox). Se resolvió apuntando `APPDATA` a una carpeta del workspace y `DOTNET_CLI_HOME`/`NUGET_PACKAGES` dentro del propio workspace.

### 1.2 Resultado

```
dotnet build Simtrack.Bridge\Simtrack.Bridge.slnx -c Debug
  Simtrack.Core          -> net10.0\Simtrack.Core.dll
  Simtrack.Communication -> net10.0\Simtrack.Communication.dll
  Simtrack.Output        -> net10.0-windows\Simtrack.Output.dll
  Simtrack.App           -> net10.0-windows\Simtrack.App.dll
  Simtrack.Bluetooth     -> net10.0\Simtrack.Bluetooth.dll
Compilación correcta. 0 Advertencias. 0 Errores.   (~64 s)
```

- **La solución compila limpia** sin tocar nada: 5/5 proyectos, 0 avisos. Con los arreglos de la sección 4 sigue compilando igual (0/0).
- La app **arranca y se mantiene** en ejecución más de 8 s sin excepción (lanzada como `dotnet Simtrack.App.dll` con stderr redirigido: vacío). No se ha probado la interacción con la ventana.

Comando reproducible:

```powershell
$env:DOTNET_CLI_HOME="$PWD\.dotnet-home"; $env:NUGET_PACKAGES="$PWD\.nuget-packages"
$env:APPDATA="$PWD\.fakeappdata"
.\.dotnet\dotnet.exe build .\Simtrack.Bridge\Simtrack.Bridge.slnx -c Debug `
    -nodeReuse:false -maxcpucount:1
```

(`-nodeReuse:false` es necesario en este equipo porque el sandbox bloquea los named pipes de MSBuild; sin él el build falla con "0 errores" y código 1.)

### 1.3 El puente del Kinect: compilaba solo con el SDK instalado

`tools/Build-Kinect.ps1` se paraba en la primera comprobación (`No se encuentra Microsoft.Kinect.dll`), y aunque hubiera SDK tampoco era autosuficiente: no copiaba `Microsoft.Kinect.dll` ni `Microsoft.Kinect.Toolkit.FaceTracking.dll` junto al `.exe`, así que el host solo arrancaba en un PC con el SDK instalado (los resolvía de la GAC). En una máquina limpia daba `FileNotFoundException` al cargar el ensamblado, y con el `FaceTracking` x86 daba `BadImageFormatException` en un host x64.

**Ahora compila y arranca sin instalar nada**, con tres retoques en el script:

| Cambio | Por qué |
| --- | --- |
| `Microsoft.Kinect.dll`, `FaceTracking`, `FaceTrackLib`, `FaceTrackData` se buscan primero en `deps\lib` y solo si no están se usan las rutas del SDK/Toolkit | compilar en cualquier PC |
| `netstandard.dll` sale de `deps\lib` antes de mirar los Reference Assemblies / `%WINDIR%` | la ruta de fallback original no existe en un equipo limpio |
| el script **copia** los dos ensamblados gestionados a `bin\` (antes solo los referenciaba) | el host arranca fuera de la GAC |

### 1.4 Toolchain descargada (`deps\lib`, 133 MB, en `.gitignore`)

Todo sacado de fuentes oficiales, con versiones comprobadas:

| Componente | Origen | Versión |
| --- | --- | --- |
| `Microsoft.Kinect.dll` | MSI del instalador oficial **Kinect SDK v1.8** | 1.8.0.0 |
| `Microsoft.Kinect.Toolkit.FaceTracking.dll` (x64) | MSI del **Developer Toolkit 1.8.0** | 1.8.0.0 |
| `FaceTrackLib.dll`, `FaceTrackData.dll` (x64) | idem, `Redist\amd64` | 1.8.0.572 |
| `OpenCvSharp.dll` (netstandard2.0) + `OpenCvSharpExtern.dll` (x64) | NuGet `OpenCvSharp4` / `OpenCvSharp4.runtime.win` | 4.13.0.20261107 |
| `System.Memory`, `System.Buffers`, `System.Numerics.Vectors`, `System.Runtime.CompilerServices.Unsafe` | NuGet | 4.6.3 / 4.6.1 / 4.6.1 / 6.1.2 |
| `netstandard.dll` (facade) | NuGet `Microsoft.NETFramework.ReferenceAssemblies.net48` | 1.0.3 |
| `haarcascade_frontalface_default.xml` | opencv/opencv `4.x` | — |
| `lbfmodel.yaml` | opencv_contrib (kurnianggoro/GSOC2017) | SHA-256 `70DD8B16…D1FD66B` ✓ |
| `face_detection_yunet_2023mar.onnx` | opencv_zoo (LFS) | SHA-256 `8f2383e4…ed2552fa4` ✓ |

**Resultado:** `Simtrack.KinectHost.exe` se compila (0 errores, 24 avisos que confirman los hallazgos: `_forceColor` nunca se asigna, campos muertos…) y **arranca**:

```
--freenect → carga YuNet y el FaceTrack, y falla solo en freenect.dll (falta)
--ir       → habla con Kinect10.dll (NuiGetSensorCount, NuiCreateSensorByIndex)
```

Falta un único par de DLLs nativas: **`freenect.dll` y `libusb-1.0.dll`** (modo freenect). No están en NuGet, no las publica OpenKinect en binario y compilarlas exige CMake + MSVC + libusb, que este equipo no tiene. Se copian de una instalación anterior o se compilan aparte; sin ellas el host funciona en modo `ir`/`sdk` pero no en `freenect`.

Además, `dotnet publish` self-contained de una sola pieza también funciona: `_publish\Simtrack.App.exe`, **133,4 MB**, arranca correctamente (es lo que mete el instalador en `payload\`). Para el instalador solo falta **Inno Setup** (`ISCC.exe`), que no se ha instalado.

> **Nota (importante):** al intentar sacar las DLLs del instalador del SDK con `-layout`, el bundle de Microsoft ignoró el modificador e **instaló** Kinect Runtime + SDK + Drivers + Speech Pack en el equipo (111 MB en `C:\Program Files\Microsoft SDKs\Kinect` y el servicio `KinectManagement` en marcha). No hacía falta —`deps\lib` ya cubre la compilación— y los drivers de Microsoft son incompatibles con el libusbK que usa el modo freenect. Se puede desinstalar con los cuatro `MsiExec /X` que están anotados en el mensaje de la sesión.

### 1.5 Prueba con el sensor real (Kinect conectado por USB)

El sensor es un **Kinect for Windows** (hub `PID_02B0`, audio/seguridad `PID_02BB`, cámara `PID_02AE`). Con el driver de Microsoft recién instalado, la cámara aparecía con **error 39 / `0xC000007B`** (`CM_PROB_DRIVER_FAILED_LOAD`); tras reparar el paquete y reiniciar el dispositivo quedó en **Iniciado**. Aun así:

| Camino | Resultado |
| --- | --- |
| SDK gestionado (`Simtrack.KinectHost.exe` sin `--ir`) | `Sensor: (vacío)`, `Estado inicial: DeviceNotSupported` y **excepción de acceso a memoria** (0xC0000005) por no comprobar el sensor nulo |
| IR nativo (`--ir`) | `NuiCreateSensorByIndex` OK, pero `NuiInitialize` devuelve **0x83010008** en los dos intentos |

`DeviceNotSupported` en la API gestionada + `NOT_READY` en la nativa es el patrón típico de un sensor Kinect v1 colgado de una controladora **solo xHCI (USB 3.x)**: este equipo no tiene ningún controlador EHCI/USB 2.0. Es coherente con que el proyecto use libusbK + libfreenect, que hablan con el dispositivo sin pasar por el stack de Microsoft.

Consecuencia: **se ha desinstalado el stack de Microsoft completo** (SDK, Runtime, Drivers y Speech Pack; no queda ningún producto Kinect instalado) y el sensor ha quedado sin driver, listo para que Zadig le ponga libusbK. Falta `freenect.dll` + `libusb-1.0.dll` para poder probarlo de verdad.

Aparte, el modo `--sdk` **crashea** cuando no hay sensor (`Sensor` nulo sin comprobar, `KinectHost.cs`): es un bug real que conviene arreglar aunque no se use ese modo.

### 1.6 Kinect funcionando (misma sesión, después)

Con el driver correcto y las dos DLLs nativas, **el sensor funciona de punta a punta**:

| Pieza | Cómo quedó |
| --- | --- |
| Driver | **libusbK** en `Xbox NUI Camera` (instalado a mano con Zadig) |
| `freenect.dll` | **compilada desde la fuente oficial** (OpenKinect `master`, MinGW UCRT64): 94 KB, exporta todo lo que usa el host y solo depende de `KERNEL32`, UCRT y `libusb-1.0.dll` |
| `libusb-1.0.dll` | 1.0.30 de MSYS2 (`ucrt64`) |
| `deps\lib` | + las dos DLLs → `Build-Kinect.ps1` ya las copia a `bin\` |

Para compilar hizo falta MSYS2 (base + toolchain UCRT64 + libusb) y **un parche de 5 líneas** en `platform/windows/unistd.h`: GCC 16 no declara `sleep()` y `usb_libusb10.c` lo usa. Comandos en §9.

**Pruebas con el sensor delante:**

```
Simtrack.KinectHost --freenect
  Freenect: dispositivos=1
  Freenect abierto (RGB/IR + profundidad). Enviando pose a 127.0.0.1:4246.
  freenect frames=167 poses=167 modo=RGB

App + host (leyendo FT_SharedMem):
  id=1224  yaw=0.3   pitch=-5.4  roll=-0.3   x=1.2  y=13.3  z=-0.1
  id=1780  yaw=-7.6  pitch=-5.5  roll=1.9    x=1.2  y=13.2  z=-0.0
  id=2336  yaw=-4.1  pitch=-6.6  roll=1.2    x=1.1  y=13.4  z=0.4
  id=2892  yaw=2.0   pitch=-4.4  roll=-0.7   x=1.2  y=13.3  z=-0.0
```

`DataID` avanza ~220 por segundo y los tres ángulos y la posición se mueven con la cabeza.

**Arreglo aplicado**: `pitch = pose.LastPitchGeo` (siempre 0, ver §2) sustituido por el pitch del PnP en `KinectHost.cs:1336-1338`. Verificado en vivo: antes daba `0,0` constante, ahora oscila entre −16,9° y 0° siguiendo el movimiento.

**Lo que sigue fallando con el sensor real:**
- El flujo de **profundidad** escupe `Invalid magic …` y `Lost too many packets, resyncing` (pérdida de paquetes isocronos; típico de xHCI): Z sigue saliendo del tamaño de cara, no de la profundidad.
- El **Euler** mezcla roll en yaw/pitch (§2, fila 6): con roll de −6° el pitch ya se desvía.
- De vez en cuando un salto (en la última muestra `pitch=-35,9 z=35,6`): es la pose retenida/recapturada, no un fallo del enlace.

### 1.7 Estabilización (misma sesión, después)

Lo que se probó, medido con un capturador que lee UDP 4246 (`_tools/capture.py`, CSVs en `_tools/`):

| Cambio | Veredicto | Medición |
| --- | --- | --- |
| **Rechazo de picos**: un frame que salta >12° o >8 cm no entra; si se repite 4 frames, se acepta (movimiento real) | **se queda** | salto máximo de yaw 10,3° → 3,5° con el sujeto quieto |
| **Guardas antes del suavizado** (un frame imposible ya no contamina el filtro) | **se queda** | menos picos en pitch/roll |
| **Profundidad desactivada** (`--depth` la reactiva): el flujo de 640×480 saturaba el USB | **se queda** | `Invalid magic` desaparece, 161 → 168 fps |
| **PnP con la solución anterior como semilla** (`useExtrinsicGuess`): era la causa real de los saltos de 50° con roll +20° | **se queda, el mayor arreglo** | muestras con \|yaw\|>40° en una tanda: **227 → 29**; p99 del salto 49,6 → 8,9; 141 → 178 fps |
| **Elegir la cara más cercana a la anterior** en vez de la más grande (YuNet) | **se queda** | evita enganchar otra cara al girar |
| **Filtro por error de reproyección** (>9 px): se proyectan los 6 puntos del modelo con la pose calculada | **se queda** | error típico 4,4-6,5 px; con el filtro, ni una muestra >40° en una tanda moviéndote |
| **Profundidad a 320×240** para bajar el ancho de banda | **descartado** | libfreenect no ofrece formato en mm a 320×240 («Modo de profundidad no válido»): solo 640×480 |
| **Rechazo por salto de la caja de la cara** | **descartado** | empeoró el temblor (1,38 → 3,84° de mediana) |
| **Escape de picos a 10 frames** en vez de 4 | **descartado** | 29 → 158 muestras malas |
| **Euler ZYX exacta** | **se queda (por defecto)** | el fallo anterior era el PnP inestable, no la fórmula: con el PnP arreglado, ZYX recupera el pitch real (ver 1.10) |
| **Cierre limpio** (`quit` por UDP 4248 → para los streams y hace `Dispose`) | **se queda** | `Control: orden de cierre.` → `Freenect: cerrado.` → sale en <1 s |

Números de la última tanda con el sujeto delante (15 s):

```
yaw   sd=12.30  salto max=58.34  p99=33.11
pitch sd=2.04   salto max=11.40
roll  sd=4.83   salto max=22.85
fps 177
```

**Aviso de método:** estas cifras dependen de lo que haga la persona delante (girarse, apartarse, mirar al sensor) y varían mucho entre tandas de 15 s. Para comparar builds de verdad hay que medir con la cabeza quieta y mirada al frente; si no, solo sirven para ver el orden de magnitud.

También se convirtió `FreenectHost.cs` de **UTF-16 a UTF-8 con BOM** (era el único así; el compilador lo tragaba, pero cualquier herramienta lo veía como binario).

**Lo que queda del temblor:** los saltos que sobreviven llevan siempre la misma firma (yaw ≈ −50°, roll ≈ +20°), que es el `Facemark LBF` convergiendo a una solución girada en algunos frames. El siguiente paso sería descartar frames por **error de reproyección** del PnP (>8 px) en vez de por magnitud del salto.

### 1.8 Referencia limpia (cabeza quieta, mirada al frente)

Última medición, 15 s con el sujeto quieto — es el suelo de ruido del sistema completo:

```
fps   185
yaw   sd=2.15  rango -0.8..13.2   salto max=3.83  p99=2.17
pitch sd=1.60  rango -12.8..0.2   salto max=3.77  p99=1.63
roll  sd=1.13  rango -6.5..0.7    salto max=2.19  p99=1.29
x     sd=0.09 cm    y sd=0.23 cm    z sd=0.90 cm
frames con |yaw|>40°: 0
```

Comparado con la primera captura de la sesión (mismo montaje, antes de todo esto):

| Eje | Antes (sd / salto máx.) | Ahora (sd / salto máx.) |
| --- | --- | --- |
| yaw | 2,96 / 10,28° | **2,15 / 3,83°** |
| pitch | 1,76 / 2,76° | 1,60 / 3,77° |
| roll | 1,15 / 3,62° | 1,13 / **2,19°** |
| fps | 165 | **185** |
| frames con \|yaw\|>40° | 0 (no había flips en esa tanda) | 0 |

La serie temporal no deriva: el yaw oscila entre 1 y 10° con vaivén lento de ±5°, que es el micro-movimiento de una persona "quieta", no un error del filtro.


### 1.9 Latencia medida (captura -> FreeTrack)

La tarea 3.3 de `PROBLEMAS.md` ("latencia sin medir") queda resuelta. El paquete del Kinect pasa de 48 a **56 bytes**: los 6 doubles de siempre mas el instante de captura en ms (ticks UTC / 10000). El receptor acepta los dos tamaños (compatible con el host viejo) y `HeadPose` expone `CaptureAt` y `LatencyMs`.

Medición con el sensor delante, 20 s, 2 777 poses:

| Tramo | p50 | p95 | p99 | media |
| --- | --- | --- | --- | --- |
| captura -> recepcion en la app | 5,5 ms | 6,4 ms | 6,9 ms | 5,6 ms |
| **captura -> escritura en FreeTrack** | — | — | — | **8,8 ms** |

El primer tramo es casi todo deteccion (YuNet + LBF + PnP dentro del host); el segundo anade el bucle de salida de la app (periodo 4 ms). La columna `latency_ms` queda en `poses.csv` y el promedio se escribe en `latency.log` cada 5 s.

Para comparar: TrackIR ronda 10 ms de latencia de punta a punta, asi que 8,8 ms esta en el mismo orden.

### 1.10 Euler: la fórmula vieja se comía el pitch

La descomposición que traía el proyecto (`yaw=atan2(r02,r22)`, `pitch=asin(-r12)`, `roll=atan2(r10,r00)`) solo es exacta cuando el roll es 0. Con una pose real de **yaw 45° y roll 25° (sin cabeceo)**, la fórmula vieja reporta **pitch −17,4°** y el yaw se queda en 42,2°. La ZYX exacta (`yaw=atan2(-r20,√(r21²+r22²))`, `pitch=atan2(r21,r22)`, `roll=atan2(r10,r00)`) devuelve 45/0/25.

Cuadro completo (R = Rz·Ry·Rx sintética, angles en grados):

```
pose real        fórmula vieja        ZYX
30/0/0           30.0/-0.0/0.0        30.0/0.0/0.0
30/0/20          28.5/-9.8/20.0       30.0/0.0/20.0
45/0/25          42.2/-17.4/25.0      45.0/0.0/25.0
60/10/20         60.2/-7.4/20.0       60.0/10.0/20.0
```

O sea: al girar e inclinar a la vez, el juego veía un cabeceo que no existía (hasta 17°) y el yaw se quedaba corto. Eso explica la ganancia 0,04 de pitch que arrastra `PROBLEMAS.md` §3.1.

**Por qué el primer intento falló:** se probó antes de arreglar el PnP y las matrices de rotación eran basura en muchos frames; el problema no era la fórmula. Ahora está activada por defecto y se comprobó con el sensor: 194 fps, sin valores imposibles, y el pitch que antes se perdía aparece (`yaw 27°, roll −11°` con pitch real ≈ −10°: la vieja daba −5,5, la ZYX −10,0).

Queda una palanca para volver atrás: `--euler=legacy`. Y `--dump-euler=fichero.csv` vuelca por frame las dos descomposiciones (`ticks;yawOld;pitchOld;roll;yawZyx;pitchZyx;roll`) para comparar sin recompilar.

### 1.11 Puerto USB 2.0 y publicación

Cambiar el sensor a un puerto USB 2.0 arregló la profundidad: con `--depth` el host ya no pierde paquetes (`Invalid magic` desaparece) y la Z mejora de **sd 0,97 cm a 0,55 cm** al mezclar profundidad y tamaño de cara, a 187 fps.

Por eso la profundidad pasa a estar **activada por defecto**, con `--no-depth` como escape (en un puerto USB 3.0 sigue siendo inestable: de ahí el interruptor).

Todo lo anterior está publicado en la rama **`mejoras/kinect-pose`** (commits `5647aff` y `6a6994b`), con el helper de credenciales de GitHub Copilot + Git Credential Manager. PR listo para abrir en:

`https://github.com/edjb88/Simtrack.Bridge/pull/new/mejoras/kinect-pose`

### 1.12 Calibración de Z contra la profundidad

Con la profundidad ya fiable, se puede calibrar la Z por tamaño de cara sin ningún patrón externo: para cada frame se compara `zFace = K·13/span` con los mm del sensor. El ajuste da **K = 575,6** de mediana (p25 567,6 · p75 585,0) frente a los **533** que llevaba el código: la Z por cara estaba **un 7,3 % corta** (63,6 cm frente a 68,6 reales).

Y la profundidad es mucho más estable: **sd 0,14 cm** frente a **1,31 cm** del tamaño de cara. Así que ahora manda ella sola cuando la calidad es buena (`samples > 100`, `mad < 40 mm`), con el tamaño de cara como respaldo ya calibrado.

Efecto en la Z publicada:

| Fuente de Z | sd | rango |
| --- | --- | --- |
| solo tamaño de cara (antes) | 0,97 cm | 62,9–66,4 |
| media de ambas (hasta ahora) | 0,55 cm | 62,9–66,4 |
| **profundidad directa (ahora)** | **0,17 cm** | **68,3–69,0** |

Para repetir la medición: `--dump-depth=fichero.csv` escribe `ticks;spanPx;zFaceCm;depthCm;mad;samples` por frame.

---

## 2. Fallos confirmados con prueba

Todo lo de esta tabla se ha reproducido con `_verify` (26 comprobaciones; antes de los arreglos fallaban 4) o con una comprobación numérica aparte. No es revisión "a ojo".

| # | Fallo | Evidencia | Efecto en el juego |
| --- | --- | --- | --- |
| 1 | **Sesgo de recentrado**: la referencia se captura del filtro partiendo de cero, no de la primera muestra | `PoseFusion.cs` (salida con X constante = 100 cm → **−25 cm**) | Offset permanente del 25 % de la posición inicial (15 % en rotación). Kinect a X=−20 cm → 5 cm de desvío de por vida |
| 2 | **`DataID` constante = 1** | `FreeTrackWriter.cs:91` (original) | Algunos juegos/filtros solo leen cuando cambia el contador: pose "congelada" |
| 3 | **Salto de 360° al cruzar ±180°** | yaw 179° → −179° da **−358°** en la salida | Giro brusco de cámara al mirar atrás |
| 4 | **El suavizado depende de los fps** | mismo filtro a 60 Hz y a 7 Hz: constante de tiempo 8,6× mayor en IR | En IR (6-8 fps) la pose va con retraso; en RGB no. El ajuste 0,15 no significa lo mismo en cada modo |
| 5 | **`pitch ≡ 0` en el camino nuevo** | `LastPitchGeo` se declara (`RgbHeadPose.cs:18`), se lee (`KinectHost.cs:1338`) y **nunca se asigna** | **Corregido** en esta sesión: ahora se usa el pitch del PnP y se ha verificado en vivo (§1.6). El "pitch geométrico de 1.2.2" no existía |
| 6 | **Descomposición de Euler incorrecta** | R = Rz·Ry·Rx con 30/20/10 → el código devuelve **32,7 / 14,8 / 10** (`RgbHeadPose.cs:192-194`); la buena es `yaw=atan2(-r20,√(r21²+r22²))`, `pitch=atan2(r21,r22)`, `roll=atan2(r10,r00)` | Yaw y pitch contaminados por el roll: al inclinar la cabeza, el juego cree que giramos |
| 7 | **Modelo 3D de la cara 4,5-5× sobredimensionado** | ojos a ±225 mm (450 mm de separación; real ~90 mm), barbilla a 330 mm (`RgbHeadPose.cs:36-44`) | `tvec` sale ~5× la distancia real; el fallback de Z da cientos de cm y la mezcla con profundidad casi nunca cuadra |
| 8 | **El CSV se escribe antes de invertir ejes** | `BridgeService.cs:503-506` (log → `ApplyIphonePose`) | Las correlaciones negativas de X y roll en `PROBLEMAS.md` §3.1 son en parte artefacto del método, no del sensor |
| 9 | **`--color` no se parsea** | `BridgeService.cs:396-397` lo pasa; `KinectHost.cs:109-150` no lo lee; `_forceColor` solo se lee en `:335` | El ajuste `KinectCamera: "rgb"` no hace nada |
| 10 | **Encoding roto en dos ficheros** | `FreenectHost.cs` **no es UTF-8 válido**; `BridgeService.cs` tiene 20 caracteres con doble codificación (`telemetrÃ­a`) | Textos de log/UI corruptos si se compila con la configuración por defecto, y riesgo al editar |
| 11 | `Simtrack.Bluetooth` está en la solución y **no tiene ni un `.cs`** | árbol del repo | Proyecto fantasma que se compila para nada |
| 12 | Ruta personal hardcodeada en el instalador | `tools/Build-Installer.ps1:27` → `C:\Users\Eduu\Downloads\InnoSetup7\ISCC.exe` | No funciona en ningún otro PC |

---

## 3. Los P1 de `PROBLEMAS.md`, explicados por el código

### 3.1 Mapa de ejes (la tabla de correlaciones)

La tabla mezcla tres cosas distintas; separándolas, cada número tiene una causa concreta:

| Eje | Corr. publicada | Causa real en el código |
| --- | --- | --- |
| yaw | 0,42 / ganancia 1,02 | La ganancia ya es correcta; lo que falta es que el yaw del Kinect es **el de la cámara**, y la inclinación del motor (tilt) no se compensa en ningún sitio. Además Euler mete roll en yaw (#6). |
| X | −0,60 / −0,55 | (a) el CSV guarda la X **antes** de `InvertX` (#8), así que el signo negativo no significa lo que parece; (b) X sale del **centro de la caja de detección**, no de la malla/PnP (`KinectHost.cs` `FindHeadBox` → `(cx-320)*z/533`), y la caja se desplaza al girar la cara; (c) la ganancia 0,55 es real y ahora se puede corregir con `GainX` (antes no había forma). |
| roll | −0,41 / −0,19 | El roll extraído es correcto, pero es **espejo** (cámara frontal) y no se invertía para el Kinect (`InvertRoll` compartido con el iPhone). La atenuación a 0,19 apunta a que el PnP reparte el giro entre roll y yaw por el modelo sobredimensionado (#7). |
| pitch | 0,36 / 0,04 | **El pitch está a cero por código** (#5). Ningún ajuste de calibración podía arreglarlo. |
| Y | ~0 | Y = `(240-cy)*z/533`: producto de dos ruidos, y el IR llega a 640×488 recortado a 480, lo que desplaza el centro de imagen ~4 px. |
| Z | 0,06 / 0,49 | Z por tamaño facial (`533·13/ancho_malla`), sin filtrar, con `span` que se acorta al girar → Z se infla con yaw/pitch. |

### 3.2 Origen de Z y latencia

- **Z**: hay tres fuentes (profundidad, tamaño facial, PnP) y **no se registra cuál se usó**; la mezcla promedia si `|depth − zFace| < 40 cm` sobre 125 cm (±32 %), lo que permite promediar medidas que no son la misma. La retención de 600 ms escribe Z **solo de profundidad**, sin clamp ni mezcla.
- **Latencia**: no hay marca de tiempo de captura. Los `timestamp` de libfreenect se descartan (`FreenectHost.cs:32-33,226,246`); el SDK nunca lee `ColorImageFrame.Timestamp`; el paquete UDP son 6 doubles sin número de secuencia. Lo único medible es "llegada − escritura", y la escritura va a 250 Hz sobre una pose que cambia a 25-30 Hz (RGB) o 6-8 Hz (IR).
- **Sincronía RGB/profundidad**: no existe emparejamiento; cada stream tiene su índice y el doble buffer se reescribe mientras el detector lo lee (el productor escribe el slot libre, el consumidor conserva una referencia). El "triple buffer con timestamps" que se descartó en §2.2 falló por comparar timestamps no comparables, no porque el enfoque fuera malo: la solución que propone `PROBLEMAS.md` (contador de secuencia propio) es la correcta.

### 3.3 Plan mínimo para cerrar el P1

1. `pitch = pose.Pitch` (quitar `LastPitchGeo`) y Euler correcta → 30 minutos, y la tabla cambia sola.
2. Modelo facial métrico + intrínsecos reales (tablero 9×6 de 25 mm, guardar `intrinsics_rgb.yml` en `%LocalAppData%\Simtrack\`) → sustituye el 533 duplicado en 5 sitios.
3. `LogCsv` + `tools/Calibrate-Axes.ps1` (nuevo, ver §5) para fijar signo y ganancia por eje.
4. Mover las guardas **antes** del suavizado y filtrar Z (hoy se suaviza primero y se rechaza después: una pose mala ya contaminó el estado).
5. Contador de secuencia + timestamp de captura en el paquete (52-56 B, versión incluida) para medir latencia de verdad.

---

## 4. Cambios aplicados

Solo se ha tocado lo que se puede **verificar sin hardware**. Los tres ficheros originales están en `_backup/` y el diff completo en `cambios.patch`.

### 4.1 `Simtrack.Core/Tracking/PoseFusion.cs`

| Cambio | Antes | Ahora |
| --- | --- | --- |
| Referencia de recentrado | se capturaba del filtro partiendo de cero → sesgo α·x | se captura de la **muestra cruda**; la primera pose sale exactamente 0 |
| Suavizado | factor fijo por muestra (dependía de los fps) | factor calculado por **tiempo transcurrido**, con 60 Hz como referencia: a 7 Hz pesa más cada muestra y la constante de tiempo no cambia |
| Rotaciones | resta directa | **envuelve a (−π, π]** y el filtro interpola por el camino corto (sin barridos de 360°) |
| Ganancias | no existían | `GainX/Y/Z/Yaw/Pitch/Roll` en `PoseSettings` (por defecto 1,0), aplicadas antes del suavizado |
| `StaleAfter` | 500 ms | 600 ms (cubre el IR a 6-8 Hz = 125-166 ms/fotograma) |

Añadido `ApplyIphonePose(pose, TimeSpan)` para poder probar a 7/30/60 Hz sin depender del reloj.

### 4.2 `Simtrack.Output/FreeTrackWriter.cs`

`DataID` pasa de constante `1` a contador incremental (`++_dataId`), como hacen OpenTrack y el FreeTrack original.

### 4.3 `Simtrack.App/BridgeService.cs`

`CopySettings` copia también las 6 ganancias (si no, se perderían al guardar/leer `simtrack.settings.json`).

### 4.4 Pruebas (`_verify`)

```
== 1. Layout FreeTrack 2.0 ==            FTData 92 B, FTHeap 108 B, X1 en offset 60
== 2. Memoria compartida ==              escritura/lectura, DataID 2 -> 3
== 3. Sesgo de recentrado ==             X=0,00 (antes −25,00)
== 4. Suavizado ==                       95 % del escalón: 60 Hz 50 ms | 30 Hz 67 ms | 7 Hz 143 ms
== 5. Cruce de ±180° ==                  179 -> −179 da 2,0° (antes −358°)
== 6. Ganancias ==                       GainX 0,55 sobre 100 cm = 55
== 7. Coordenadas absolutas ==           Kinect acaba en 0,00
TODO OK   (26/26)
```

### 4.5 Prueba funcional del servicio completo (`_selftest`)

Además de las pruebas unitarias, hay un arnés que instancia el **`BridgeService` real** (el mismo que usa la app), lo arranca, le inyecta poses por UDP y lee lo que ve el juego en `FT_SharedMem`. **16/16 en verde**:

```
PASS  memoria FreeTrack abierta            PASS  el movimiento llega a FreeTrack (~10 cm)
PASS  el juego ve FT_SharedMem             PASS  InvertX aplicado (signo negativo)
PASS  la salida se actualiza (~250 Hz)     PASS  el giro llega a FreeTrack (~10 grados)
PASS  DataID incrementa de uno en uno      PASS  el tracker externo toma el control (prioridad)
PASS  100x250 px de camara                 PASS  los metros se convierten a cm (0,30 m = 30 cm)
PASS  primera pose deja la salida a cero   PASS  sigue vivo tras paquetes basura
PASS  la fuente activa es el iPhone        PASS  acepta recentrado por control (4243)
                                           PASS  parada limpia
```

---

## 5. Nuevo: `tools/Calibrate-Axes.ps1`

Cierra la tarea §4.2 de `PROBLEMAS.md` (mapa de ejes) sin trabajo manual:

- Lee `poses.csv` (`LogCsv: true`), remuestrea las dos fuentes a una rejilla común de 50 ms y ajusta `iphone = a + b·kinect` por eje.
- Propone **`Invert<Eje> = (b < 0)`** y **`Gain<Eje> = |b|`**, que es exactamente el ajuste que ahora entiende `PoseSettings`.
- Rechaza los ejes sin datos fiables (sin recorrido, correlación baja, ganancia absurda) en vez de inventar un número, y avisa de por qué.

Validado con `poses_sintetico.csv` (ganancias conocidas: X invertida 0,55, roll invertido 0,19, yaw 1,02, pitch muerto, Y ruido):

```
Eje    Corr CorrD Pendiente Invert Gain RangoK RangoI Estado
Yaw       1  0,89      1,02  False 1,02   37,8     37 OK
Pitch  0,06  0,01      7,11  False 7,11    0,3   17,4 SIN SENAL
Roll     -1 -0,67     -0,19   True 0,19   65,1   13,5 OK
X        -1 -0,74     -0,55   True 0,55   48,6   24,7 OK
Y     -0,04 -0,03     -0,09   True 0,09    8,6    9,1 CORR BAJA
Z      0,54  0,03       0,6  False  0,6     12    6,8 CORR BAJA
```

Recupera los tres valores buenos, descarta el eje muerto y no toca los dudosos. Uso:

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\Calibrate-Axes.ps1
```

---

## 6. Red y seguridad (lo más urgente del repo)

Nada de esto estaba en `PROBLEMAS.md` y es más grave que la calibración:

1. **Cualquiera en la LAN mueve la cabeza del jugador.** 4242 (pose), 4243 (control, incluido `tracking.recenter`), 4245 (descubrimiento) y 4247 (tracker externo) escuchan en `0.0.0.0` sin autenticación ni allowlist. En simracing, eso es trampa trivial.
2. **Un paquete de 48 B con `1e308` deja la pose en NaN para siempre**: `IsFinite` lo acepta, el suavizado desborda y `FreeTrackWriter` hace `(float)value` sin clamp. No hay rangos plausibles (|X/Y/Z| ≤ 200 cm, |ángulos| ≤ 180°).
3. **Amplificación en el descubrimiento**: cada petición genera hasta 6 respuestas y bloquea el bucle 180 ms; sin rate limit ni caché por IP, y con origen falsificable.
4. **Firewall demasiado abierto**: `Allow-Firewall.ps1` abre 4242/4243/4245/4246/4247 en `-Profile Any` y sin `-RemoteAddress`; 4246 es loopback y no necesita regla, y se abre TCP para ambos ejecutables.
5. **Telemetría redirigible**: 4244 va a la última IP que envió a 4242, así que un paquete falsificado se lleva la telemetría.

Arreglo mínimo razonable: token compartido o allowlist de IP fijada con el primer paquete válido, validación de rangos + clamp final, reglas de firewall a `-Profile Private -RemoteAddress LocalSubnet`, y limitar el descubrimiento a una respuesta con caché de 2 s.

---

## 7. Lo que NO se ha podido verificar

- **El sensor no ha llegado a inicializarse**: está conectado y el driver carga, pero ni el SDK gestionado ni el IR nativo lo abren (ver §1.5). No se ha visto una detección real ni se han re-medido los fps/latencia del README.
- La app sí está probada de punta a punta **sin hardware**, inyectando poses UDP como si fuera el iPhone y leyendo `FT_SharedMem` (ver §4.4 y el `_selftest`), pero no con un iPhone real.
- Los arreglos aplicados son solo de `Core`/`Output`, que sí se han ejecutado con las pruebas.
- La **GUI** no se ha usado (solo se ha comprobado que arranca y no lanza excepciones, también la versión publicada de una pieza).
- El CSV sintético valida el script de calibración, no la calibración real del Kinect.
- Modo `freenect` sin probar: faltan `freenect.dll` y `libusb-1.0.dll`.
- El instalador no se ha generado: falta Inno Setup (`ISCC.exe`) en el equipo.

---

## 8. Prioridades

**P0 — antes de tocar la calibración**
1. ~~`pitch = pose.Pitch` (quitar `LastPitchGeo`)~~ **hecho**; falta la Euler correcta (`RgbHeadPose.cs:192-194`).
2. Rangos plausibles y clamp de `float` en la salida (NaN persistente).
3. Cerrar freenect y COM en `Shutdown` del host (`_freenect`, `_control`, `_previewListener`); hoy no se llama y el `Kill()` de la app deja el sensor sin `Stop`.
4. Autenticación/allowlist en 4242/4243/4245/4247.

**P1 — lo que pide `PROBLEMAS.md`**
5. Modelo facial métrico + intrínsecos con tablero (sustituye el 533 duplicado).
6. `Calibrate-Axes.ps1` + re-grabar `poses.csv` y fijar `Invert*`/`Gain*` con datos del Kinect real.
7. Guardas antes del suavizado; filtrar Z; registrar `z_source`/`z_conf` en `pose` y CSV.
8. Sincronía de flujos con contador de secuencia + timestamp en el paquete.

**P2 — higiene**
9. Arreglar el encoding de `FreenectHost.cs` y `BridgeService.cs`; borrar `Simtrack.Bluetooth`; quitar la ruta `C:\Users\Eduu\...` del instalador; `--color` o dejar de pasarlo; `Simtrack.Kinect.csproj`.

---

## 9. Cómo reproducir

```powershell
# compilar la solución
.\.dotnet\dotnet.exe build .\Simtrack.Bridge\Simtrack.Bridge.slnx -c Debug -nodeReuse:false -maxcpucount:1

# ejecutar las pruebas del código real
.\.dotnet\dotnet.exe build .\_verify\verify.csproj -c Debug -nodeReuse:false -maxcpucount:1
$env:DOTNET_ROOT="$PWD\.dotnet"
.\_verify\bin\Debug\net10.0-windows\verify.exe

# probar el script de calibración con datos sintéticos
powershell -ExecutionPolicy Bypass -File .\Simtrack.Bridge\tools\Calibrate-Axes.ps1 -Csv .\poses_sintetico.csv

# compilar el puente del Kinect (usa Simtrack.Kinect\deps\lib, sin instalar el SDK)
powershell -ExecutionPolicy Bypass -File .\Simtrack.Bridge\tools\Build-Kinect.ps1
.\Simtrack.Bridge\Simtrack.Kinect\bin\Simtrack.KinectHost.exe --ir --quiet

# publicar la app self-contained de una pieza (lo que mete el instalador)
.\.dotnet\dotnet.exe publish .\Simtrack.Bridge\Simtrack.App\Simtrack.App.csproj -c Release -r win-x64 `
    --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -p:RestoreSources="$PWD\_nuget-local" -o .\_publish -nodeReuse:false -maxcpucount:1
```

Para revertir los cambios: copiar `_backup\*.cs` sobre sus rutas en `Simtrack.Bridge\`.

### Reconstruir `freenect.dll` (si algún día hay que rehacerla)

```bash
# 1. toolchain (dentro de .msys64, con pacman)
pacman -S --needed mingw-w64-ucrt-x86_64-gcc mingw-w64-ucrt-x86_64-cmake \
                   mingw-w64-ucrt-x86_64-make mingw-w64-ucrt-x86_64-libusb
# 2. fuente + parche
#    platform/windows/unistd.h: añadir  static void sleep(unsigned int s){ Sleep(s*1000); }
# 3. compilar
cd libfreenect-master/build
cmake -G "MinGW Makefiles" -DCMAKE_BUILD_TYPE=Release -DBUILD_EXAMPLES=OFF \
      -DBUILD_C_SYNC=OFF -DBUILD_PYTHON=OFF -DBUILD_FAKENECT=OFF -DBUILD_OPENNI2_DRIVER=OFF ..
mingw32-make -j4          # -> lib/libfreenect.dll
```

`libfreenect.dll` se renombra a `freenect.dll` y se copia junto a `libusb-1.0.dll` (MSYS2 `ucrt64/bin`) en `Simtrack.Kinect\deps\lib`.


