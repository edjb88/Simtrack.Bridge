# Crea el instalador de Windows (un solo .exe) con TODOS los componentes:
#
#   powershell -ExecutionPolicy Bypass -File .\tools\Build-Installer.ps1
#
# Incluye la app (self-contained), el puente del Kinect con OpenCvSharp,
# los modelos Haar/LBF y, si esta disponible, el Kinect Runtime oficial v1.8
# para no tener que instalar el SDK a parte.
#
# Resultado: dist\SimtrackBridge-<version>-Setup.exe

param(
    [string]$Version = '1.0.0-beta',
    [string]$Runtime = 'win-x64',
    [string]$Iscc = '',
    [switch]$SkipKinectRuntime
)

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root 'dist'
$payload = Join-Path $dist 'payload'
$prereqSource = 'C:\Program Files\Microsoft SDKs\Kinect\v1.8\Redist\KinectRuntime-v1.8-Setup.exe'

if (-not $Iscc) {
    $candidates = @(
        'C:\Users\Eduu\Downloads\InnoSetup7\ISCC.exe',
        'C:\Program Files (x86)\Inno Setup 7\ISCC.exe',
        'C:\Program Files\Inno Setup 7\ISCC.exe',
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )

    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) {
            $Iscc = $candidate
            break
        }
    }
}

if (-not (Test-Path $Iscc)) {
    throw 'No encuentro ISCC.exe (Inno Setup). Indica la ruta con -Iscc.'
}

Write-Host "Limpiando $payload" -ForegroundColor Cyan
Remove-Item $payload -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $payload | Out-Null

Write-Host 'Publicando la app (self-contained, sin instalar .NET)' -ForegroundColor Cyan
dotnet publish (Join-Path $root 'Simtrack.App\Simtrack.App.csproj') `
    -c Release `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -p:Version=$Version `
    -o $payload | Out-Host

Write-Host 'Copiando el puente del Kinect (helper, OpenCV, modelos)' -ForegroundColor Cyan
$kinectBin = Join-Path $root 'Simtrack.Kinect\bin'

foreach ($file in Get-ChildItem $kinectBin -File) {
    if ($file.Extension -eq '.pdb') { continue }
    if ($file.Name -in @('TestRgb.exe', 'MiniTest.exe', 'ProbeIr.exe', 'ProbeTex.exe', 't.exe', 't2.exe', 't3.exe', 't4.exe', 'test.exe', 'Dumper.exe')) { continue }
    Copy-Item $file.FullName $payload -Force
}

$kinectManaged = 'C:\Program Files\Microsoft SDKs\Kinect\v1.8\Assemblies\Microsoft.Kinect.dll'

if (Test-Path $kinectManaged) {
    Copy-Item $kinectManaged $payload -Force
}

Write-Host 'Copiando scripts y documentacion' -ForegroundColor Cyan
Copy-Item (Join-Path $root 'tools\Allow-Firewall.ps1') (Join-Path $payload 'Allow-Firewall.ps1') -Force
Copy-Item (Join-Path $root 'tools\Diagnose-Network.ps1') (Join-Path $payload 'Diagnostico-Red.ps1') -Force

$firewallCmd = @'
@echo off
powershell -NoProfile -Command "Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File \"%~dp0Allow-Firewall.ps1\"'"
pause
'@
Set-Content -Path (Join-Path $payload 'Permitir-Firewall.cmd') -Value $firewallCmd -Encoding ASCII

$diagCmd = @'
@echo off
powershell -NoProfile -Command "Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File \"%~dp0Diagnostico-Red.ps1\"'"
echo Cuando termine, el resultado estara en diagnostico.txt (en esta carpeta).
pause
'@
Set-Content -Path (Join-Path $payload 'Diagnostico.cmd') -Value $diagCmd -Encoding ASCII

$hasKinectRuntime = $false

if (-not $SkipKinectRuntime -and (Test-Path $prereqSource)) {
    Write-Host 'Incluyendo Kinect Runtime v1.8 (drivers + runtime oficial)' -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path (Join-Path $payload 'prereq') | Out-Null
    Copy-Item $prereqSource (Join-Path $payload 'prereq\KinectRuntime-v1.8-Setup.exe') -Force
    $hasKinectRuntime = $true
}

$leeme = @"
SIMTRACK BRIDGE $Version
========================================

Que es
  Puente de head tracking 6DOF para simuladores: recibe la pose del iPhone
  (o del Kinect v1 por infrarrojos) y la escribe en la memoria compartida de
  FreeTrack 2.0, que es lo que leen Assetto Corsa EVO y otros juegos con
  soporte TrackIR.

Instalacion
  El instalador copia todo lo necesario y:
   - crea los accesos directos,
   - abre los puertos UDP en el firewall de Windows,
   - instala el Kinect Runtime v1.8 si no esta presente (para no tener que
     instalar el SDK a parte).

Puesta en marcha
  1. Conecta el Kinect (corriente primero, despues USB) si quieres usarlo.
  2. Abre Simtrack Bridge.
  3. Arranca el simulador DESPUES de la app.
  4. Con el iPhone: misma red o USB, app en la pestana Tracking; se anuncia
     sola por UDP 4245.
  5. Con el Kinect: el puente arranca en modo infrarrojos (funciona a oscuras)
     y detecta la cabeza sin esqueleto.

Ajustes
  Los ajustes (ejes invertidos, suavizado, KinectMode 'ir' o 'sdk') se guardan
  en %LocalAppData%\Simtrack\simtrack.settings.json.
  Registros de diagnostico: %LocalAppData%\Simtrack\kinect.log

Red
  - Puertos: 4242 y 4243 (iPhone), 4245 (descubrimiento), 4246 (Kinect),
    4247 (tracker externo tipo OpenTrack).
  - Si algo no conecta: Diagnostico.cmd (menu Inicio > Simtrack Bridge).

Fuentes
  - iPhone (ARKit): rotacion y posicion.
  - Kinect v1 infrarrojos: rotacion + posicion aproximada.
  - Tracker externo OpenTrack (UDP 4247).
"@
Set-Content -Path (Join-Path $payload 'LEEME.txt') -Value $leeme -Encoding UTF8

Write-Host 'Generando el script de Inno Setup' -ForegroundColor Cyan
$issPath = Join-Path $dist 'installer.iss'

$runKinect = ''

if ($hasKinectRuntime) {
    $runKinect = @'
Filename: "{app}\prereq\KinectRuntime-v1.8-Setup.exe"; Parameters: "/quiet /norestart"; StatusMsg: "Instalando Kinect Runtime v1.8 (puede tardar un par de minutos)..."; Flags: runhidden waituntilterminated; Tasks: kinectruntime

'@
}

$kinectTask = ''

if ($hasKinectRuntime) {
    $kinectTask = 'Name: "kinectruntime"; Description: "Instalar Kinect Runtime v1.8 (drivers y runtime oficial, necesario para el Kinect)"; GroupDescription: "Componentes adicionales:"'
}

$iss = @"
[Setup]
AppId={{8D3C1B6E-2F4A-4C7B-9E61-5A1F0C2D7B44}
AppName=Simtrack Bridge
AppVersion=$Version
AppVerName=Simtrack Bridge $Version
AppPublisher=Simtrack
DefaultDirName={autopf}\Simtrack Bridge
DefaultGroupName=Simtrack Bridge
DisableProgramGroupPage=yes
OutputDir=$dist
OutputBaseFilename=SimtrackBridge-$Version-Setup
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64compatible
ArchitecturesAllowed=x64compatible
UninstallDisplayIcon={app}\Simtrack.App.exe
UninstallDisplayName=Simtrack Bridge

[Tasks]
Name: "desktopicon"; Description: "Crear un acceso directo en el escritorio"; GroupDescription: "Accesos directos:"; Flags: checkedonce
$kinectTask

[Files]
Source: "$payload\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Simtrack Bridge"; Filename: "{app}\Simtrack.App.exe"
Name: "{group}\Permitir firewall"; Filename: "{app}\Permitir-Firewall.cmd"
Name: "{group}\Diagnostico de red"; Filename: "{app}\Diagnostico.cmd"
Name: "{group}\Leeme"; Filename: "{app}\LEEME.txt"
Name: "{autodesktop}\Simtrack Bridge"; Filename: "{app}\Simtrack.App.exe"; Tasks: desktopicon

[Run]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Simtrack Bridge App"""; Flags: runhidden; StatusMsg: "Configurando el firewall..."
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""Simtrack Bridge App"" dir=in action=allow program=""{app}\Simtrack.App.exe"" enable=yes profile=any"; Flags: runhidden; StatusMsg: "Configurando el firewall..."
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""Simtrack Bridge Kinect"" dir=in action=allow program=""{app}\Simtrack.KinectHost.exe"" enable=yes profile=any"; Flags: runhidden; StatusMsg: "Configurando el firewall..."
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Simtrack Bridge UDP"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""Simtrack Bridge UDP"" dir=in action=allow protocol=UDP localport=4242,4243,4245,4246,4247 enable=yes profile=any"; Flags: runhidden; StatusMsg: "Abriendo los puertos UDP..."
$runKinect
Filename: "{app}\Simtrack.App.exe"; Description: "Iniciar Simtrack Bridge"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Simtrack Bridge App"""; Flags: runhidden; RunOnceId: "DelFwApp"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Simtrack Bridge Kinect"""; Flags: runhidden; RunOnceId: "DelFwKinect"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Simtrack Bridge UDP"""; Flags: runhidden; RunOnceId: "DelFwUdp"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\prereq"
"@

Set-Content -Path $issPath -Value $iss -Encoding UTF8

Write-Host 'Compilando el instalador (esto tarda un rato)' -ForegroundColor Cyan
& $Iscc '/Q' $issPath | Out-Host

$setup = Join-Path $dist "SimtrackBridge-$Version-Setup.exe"

if (-not (Test-Path $setup)) {
    throw 'La compilacion del instalador no genero el .exe'
}

$sizeMb = [math]::Round((Get-Item $setup).Length / 1MB, 1)
Write-Host ''
Write-Host "Listo: $setup  ($sizeMb MB)" -ForegroundColor Green
