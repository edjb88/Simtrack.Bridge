# Binarios vendorizados (`Simtrack.Kinect/vendor`)

Estos dos binarios se incluyen en el repositorio para que un clon limpio y la CI
puedan compilar el host del Kinect y generar el instalador sin pasos manuales.
`tools/Get-Deps.ps1` los copia a `Simtrack.Kinect/deps/lib` si faltan,
`tools/Build-Kinect.ps1` los copia después a `Simtrack.Kinect/bin` y el
instalador los incluye.

| Fichero | Origen | Licencia |
| --- | --- | --- |
| `freenect.dll` | Compilado desde OpenKinect/libfreenect (backend libusb; PE x64 sin versión en los metadatos) | Apache-2.0 / GPL-2.0 (textos en `licenses/`) |
| `libusb-1.0.dll` | libusb 1.0.30 x64 (metadatos del PE: `ProductVersion=1.0.30.12037`) | LGPL-2.1 o posterior (`licenses/libusb-COPYING.txt`) |

Los textos de licencia están en `licenses/` y no se modifican los binarios.
Para rehacerlos: compilar libfreenect/libusb desde sus fuentes o copiarlos de
una instalación que ya funcione; sustituir estos ficheros.
