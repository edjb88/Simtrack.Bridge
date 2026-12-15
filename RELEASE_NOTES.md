# Simtrack Bridge 1.3.3

Instalador: **`SimtrackBridge-1.3.3-Setup.exe`** (Windows x64, un solo `.exe`).
El SHA256 está en **`SHA256SUMS.txt`**, adjunto a la release, y en las notas de la
propia release.

## Novedades desde la 1.3.2

- **Captura de sesión de referencia guiada** (PR #36, #38): ventana con guion por
  pasos para grabar sesiones `.skrec` de referencia. La grabación se verifica: el
  `.skrec` debe existir y crecer durante la captura; si no, se aborta con el
  motivo en pantalla y **no** se anuncia «COMPLETADA» (bloqueo 35 de la auditoría).
- **Tilt real del motor Kinect** (PR #38, bloqueo 32): el host lee el ángulo real
  con la secuencia correcta de libfreenect (`freenect_update_tilt_state` →
  `freenect_get_tilt_state` → `freenect_get_tilt_degs`); antes la firma del
  P/Invoke estaba mal y la lectura salía 0. El ángulo se compensa en la pose y se
  graba en la cabecera del `.skrec`.
- **IR sin profundidad** (PR #38, bloqueo 33): con `--no-depth` (o profundidad no
  disponible) la rama IR ya no vuelve a dar al aire; la pose se degrada a la
  estimación en plano gris con un aviso en el log, en vez de cerrar el proceso.
- **Replay con conmutación RGB→IR** (PR #38, bloqueo 34): los frames IR de
  libfreenect son 640×488, no 640×480; el replayer infiere el alto del primer
  evento IR y la sesión ya no se declara dañada al conmutar de modo. Los `.skrec`
  grabados con versiones anteriores siguen reproduciéndose sin cambios.
- **Reset total por grabación y gates intermedios alcanzables** (PR #37): los
  gates de calidad usan la fracción del extremo realmente medido.
- **Fix de unidades en la confianza por eje** (PR #35): se quitó la doble
  conversión a grados en `qPitch`/`qRoll`.
- **FakeNect: grabar y reproducir sesiones sin sensor** (PR #34): formato `.skrec`
  (SKREC01) con test roundtrip en CI.
- **Mediciones y documentación** (PR #31–#33): reproducibilidad UPNA, saturación
  de yaw en extremos y caracterización de la fórmula 2D (`PRUEBAS.md` §18–§20).

## Requisitos

- Windows 10/11 x64.
- Kinect v1 (Xbox 360) con el driver **libusbK** en «Xbox NUI Camera» (y
  «Xbox NUI Motor» si se quiere el motor), instalado con **Zadig**. No hace
  falta el SDK de Microsoft.
- Para los juegos con TrackIR, el instalador registra el puente **NPClient**
  (64 y 32 bits); las DLL quedan en la carpeta `TrackIR` de la instalación.

## Verificación

- Tests en `Simtrack.Tests` (sin framework), ejecutados en CI, incluidos los del
  roundtrip `.skrec` (grabación → reproduccion con conmutación RGB→IR).
- CI de cada push: app + tests + host Kinect compilado + shim NPClient 64/32.
- Mediciones y forenses (bloqueos 32–35 en `PRUEBAS.md` §26) en el repo.
- Instalador generado con `tools/Build-Installer.ps1` (payload validado).