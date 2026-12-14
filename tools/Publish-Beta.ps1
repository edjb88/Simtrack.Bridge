# Crea el paquete "beta" listo para copiar a otro PC.
#
#   powershell -ExecutionPolicy Bypass -File .\tools\Publish-Beta.ps1
#
# Genera en dist\ :
#   Simtrack.Bridge-0.9.1-beta-win-x64\        (carpeta lista para ejecutar)
#   Simtrack.Bridge-0.9.1-beta-win-x64.zip     (lo que se copia al otro PC)

param(
    [string]$Version = '0.9.1-beta',
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root 'dist'
$name = "Simtrack.Bridge-$Version-$Runtime"
$target = Join-Path $dist $name
$zip = Join-Path $dist "$name.zip"

Write-Host "Limpiando $target" -ForegroundColor Cyan
Remove-Item $target -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $zip -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $target | Out-Null

Write-Host 'Compilando (self-contained, no hace falta instalar .NET en el otro PC)' -ForegroundColor Cyan
dotnet publish (Join-Path $root 'Simtrack.App\Simtrack.App.csproj') `
    -c Release `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -p:Version=$Version `
    -o $target

Write-Host 'Copiando ajustes, scripts y documentacion' -ForegroundColor Cyan

Copy-Item (Join-Path $root 'tools\Allow-Firewall.ps1') (Join-Path $target 'Allow-Firewall.ps1') -Force
Copy-Item (Join-Path $root 'tools\Diagnose-Network.ps1') (Join-Path $target 'Diagnostico-Red.ps1') -Force

# Ajustes por defecto junto al .exe
$settings = @'
{
  "InvertX": true,
  "InvertY": false,
  "InvertZ": false,
  "InvertYaw": false,
  "InvertPitch": false,
  "InvertRoll": false,
  "RotationSmoothing": 0.15,
  "PositionSmoothing": 0.25
}
'@
Set-Content -Path (Join-Path $target 'simtrack.settings.json') -Value $settings -Encoding UTF8

# Lanzador del firewall con permisos de administrador (doble clic)
$cmd = @'
@echo off
powershell -NoProfile -Command "Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File \"%~dp0Allow-Firewall.ps1\"'"
pause
'@
Set-Content -Path (Join-Path $target 'Permitir-Firewall.cmd') -Value $cmd -Encoding ASCII

$diag = @'
@echo off
powershell -NoProfile -Command "Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File \"%~dp0Diagnostico-Red.ps1\"'"
echo Cuando termine, el resultado estara en diagnostico.txt (en esta carpeta).
pause
'@
Set-Content -Path (Join-Path $target 'Diagnostico.cmd') -Value $diag -Encoding ASCII

$leeme = @"
SIMTRACK BRIDGE $Version  ($Runtime)
========================================

Que es
  Puente de head tracking 6DOF: recibe la pose del Kinect v1 por UDP y la
  escribe en la memoria compartida de FreeTrack 2.0 y en la interfaz NPClient
  (TrackIR), que es lo que leen Assetto Corsa EVO y otros simuladores.

Puesta en marcha en este PC
  1. Copia esta carpeta al PC que quieras (no hace falta instalar .NET).
  2. Doble clic en Permitir-Firewall.cmd -> aceptar el aviso de administrador.
  3. Ejecuta Simtrack.App.exe. Si Windows SmartScreen avisa de que es una
     aplicacion desconocida: "Mas informacion" -> "Ejecutar de todas formas".
  4. El Kinect necesita el driver libusbK (Zadig) puesto en "Xbox NUI Camera"
     y, si es posible, un puerto USB 2.0.
  5. Arranca el simulador DESPUES de esta app.

Ajuste y prueba sin juego
  - Boton PROBAR: ventana de prueba en vivo (punto que sigue la cabeza,
    valores de los 6 ejes, ganancias, suavizado, invertir, recentrar).
  - AJUSTES: calibracion guiada y motor de la camara.
  - Boton INSTALAR TRACKIR: registra el puente NPClient en Windows (HKCU y,
    con permisos, HKLM) para todos los juegos que usen el protocolo TrackIR.

Si algo no funciona
  1. Ejecuta Diagnostico-Red.ps1 como administrador.
  2. Revisa el registro de la ventana: paquetes del Kinect recibidos y estado
     de FT_SharedMem.
  3. Ajuste de ejes: en la ventana PROBAR o en simtrack.settings.json.

Que incluye esta beta
  - Receptor UDP 4246 (pose del Kinect).
  - Salida FreeTrack 2.0: FT_SharedMem de 108 bytes, DataID 1, ~250 Hz.
  - Tracker externo OpenTrack por UDP 4247.
  - Puente NPClient/TrackIR (64 y 32 bits) registrado en Windows.
"@
Set-Content -Path (Join-Path $target 'LEEME.txt') -Value $leeme -Encoding UTF8

Write-Host 'Comprimiendo paquete' -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $target '*') -DestinationPath $zip -CompressionLevel Optimal

$sizeMb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host ''
Write-Host "Listo: $zip  ($sizeMb MB)" -ForegroundColor Green
Get-ChildItem $target | Select-Object Name, @{n = 'MB'; e = { [math]::Round($_.Length / 1MB, 2) } } | Format-Table -AutoSize

