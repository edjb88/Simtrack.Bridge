# Crea el instalador de Windows (un solo .exe) con TODOS los componentes:
#
#   powershell -ExecutionPolicy Bypass -File .\tools\Build-Installer.ps1
#
# Incluye la app (self-contained), el puente del Kinect con OpenCvSharp y
# los modelos YuNet/Haar/LBF. No incluye el Kinect SDK ni el Runtime.
#
# Resultado: dist\SimtrackBridge-<version>-Setup.exe

param(
    [string]$Version = '',
    [string]$Runtime = 'win-x64',
    [string]$Iscc = ''
)

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root 'dist'
$payload = Join-Path $dist 'payload'

if (-not $Iscc) {
    $candidates = @(
        (Join-Path $env:USERPROFILE 'Downloads\InnoSetup7\ISCC.exe'),
        'C:\Program Files (x86)\Inno Setup 7\ISCC.exe',
        'C:\Program Files\Inno Setup 7\ISCC.exe',
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe',
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )

    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) {
            $Iscc = $candidate
            break
        }
    }
}

if (-not $Version) {
    $csproj = Get-Content (Join-Path $root 'Simtrack.App\Simtrack.App.csproj') -Raw

    if ($csproj -match '<Version>([^<]+)</Version>') { $Version = $Matches[1] }
    else { $Version = '1.0.0-beta' }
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

# Lista blanca: solo lo que el host necesita para arrancar.
$hostFiles = @(
    'Simtrack.KinectHost.exe',
    'OpenCvSharp.dll',
    'OpenCvSharpExtern.dll',
    'freenect.dll',
    'libusb-1.0.dll',
    'face_detection_yunet_2023mar.onnx',
    'lbfmodel.yaml',
    'haarcascade_frontalface_default.xml',
    'System.Buffers.dll',
    'System.Memory.dll',
    'System.Numerics.Vectors.dll',
    'System.Runtime.CompilerServices.Unsafe.dll'
)

# Tamaño minimo de los modelos: detecta punteros LFS y descargas truncadas.
# La v1.3.1 se publico con el puntero de 131 bytes de YuNet porque solo se
# comprobaba que el fichero existiera.
$modelMinSize = @{
    'face_detection_yunet_2023mar.onnx'   = 200000
    'haarcascade_frontalface_default.xml' = 500000
    'lbfmodel.yaml'                       = 50000000
}

foreach ($name in $hostFiles) {
    $origin = Join-Path $kinectBin $name

    if (-not (Test-Path $origin)) {
        throw "Falta $name en $kinectBin (ejecuta tools\Get-Deps.ps1 y tools\Build-Kinect.ps1)."
    }

    if ($modelMinSize.ContainsKey($name)) {
        $len = (Get-Item $origin).Length
        if ($len -lt $modelMinSize[$name]) {
            throw "$name en $kinectBin hace $len bytes (< $($modelMinSize[$name])): parece un puntero LFS o una descarga truncada. Borra Simtrack.Kinect\deps\lib y ejecuta de nuevo tools\Get-Deps.ps1."
        }
    }

    Copy-Item $origin $payload -Force
}

$leeme = @"
SIMTRACK BRIDGE $Version
========================================

Que es
  Puente de head tracking 6DOF para simuladores: recibe la pose del Kinect v1
  (libfreenect: color/infrarrojos y profundidad) y la escribe en la memoria
  compartida de FreeTrack 2.0 y en la interfaz NPClient (TrackIR), que es lo
  que leen Assetto Corsa EVO y otros juegos con soporte TrackIR.

Instalacion
  El instalador copia todo lo necesario y:
   - crea los accesos directos,
   - registra el puente TrackIR/NPClient en Windows (HKCU y HKLM) para que
     cualquier juego que use el protocolo TrackIR lo detecte sin tocar el juego.
     Las DLL del puente estan en la carpeta TrackIR de la instalacion.

Puesta en marcha
  1. Conecta el Kinect (corriente primero, despues USB).
  2. Instala el driver libusbK en "Xbox NUI Camera" con Zadig (ver README).
  3. Abre Simtrack Bridge: la primera vez se abre el ASISTENTE (sensor,
     colocacion, prueba de ejes, TrackIR y resumen). Se relanza desde
     AJUSTES -> ABRIR ASISTENTE.
  4. Arranca el simulador DESPUES de la app.
  5. El puente usa libfreenect (RGB + profundidad, y pasa solo a infrarrojos
     cuando falta luz).
  6. Prueba sin juego: boton PROBAR; ajuste fino: PRESETS y, si hace falta,
     "Mostrar ajustes avanzados".

Ajustes
  Los ajustes (ejes invertidos, ganancias, suavizado, curvas, perfiles) se guardan en
  %LocalAppData%\Simtrack\simtrack.settings.json.
  LogCsv: true escribe %LocalAppData%\Simtrack\poses.csv con las poses crudas
  para analizarlas.
  Registros de diagnostico: %LocalAppData%\Simtrack\kinect.log

Red
  - Puertos (todos en loopback 127.0.0.1, no hace falta abrir nada):
    4246 Kinect -> app, 4247 tracker externo tipo OpenTrack -> app,
    4248 motor, 4251 telemetria del host, 4252 salida UDP opcional
    (48 B, X/Y/Z en cm y yaw/pitch/roll en grados).
  - Diagnostico: boton DIAGNOSTICO de la app (semaforos y rutas).
"@
Set-Content -Path (Join-Path $payload 'LEEME.txt') -Value $leeme -Encoding UTF8

# Comprobacion del payload: falla si sobra o falta cualquier fichero.
$expected = @(
    'Simtrack.App.exe',
    'Simtrack.KinectHost.exe',
    'OpenCvSharp.dll',
    'OpenCvSharpExtern.dll',
    'freenect.dll',
    'libusb-1.0.dll',
    'face_detection_yunet_2023mar.onnx',
    'lbfmodel.yaml',
    'haarcascade_frontalface_default.xml',
    'System.Buffers.dll',
    'System.Memory.dll',
    'System.Numerics.Vectors.dll',
    'System.Runtime.CompilerServices.Unsafe.dll',
    'LEEME.txt',
    'TrackIR\NPClient.dll',
    'TrackIR\NPClient64.dll',
    'TrackIR\npclient_shim.ini'
)

$actual = @(Get-ChildItem $payload -Recurse -File | ForEach-Object { $_.FullName.Substring($payload.Length + 1) })
$extra = @($actual | Where-Object { $expected -notcontains $_ })
$missing = @($expected | Where-Object { $actual -notcontains $_ })

Write-Host ("Payload: {0} ficheros" -f $actual.Count) -ForegroundColor Cyan
foreach ($item in $actual) { Write-Host ("  " + $item) }

if ($extra.Count -gt 0 -or $missing.Count -gt 0) {
    throw ("Payload incorrecto. Sobran: [" + ($extra -join ', ') + "] Faltan: [" + ($missing -join ', ') + "]")
}

Write-Host 'Generando el script de Inno Setup' -ForegroundColor Cyan
$issPath = Join-Path $dist 'installer.iss'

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
CloseApplications=force
RestartApplications=no
ArchitecturesInstallIn64BitMode=x64compatible
ArchitecturesAllowed=x64compatible
UninstallDisplayIcon={app}\Simtrack.App.exe
UninstallDisplayName=Simtrack Bridge

[Tasks]
Name: "desktopicon"; Description: "Crear un acceso directo en el escritorio"; GroupDescription: "Accesos directos:"; Flags: checkedonce

[Files]
Source: "$payload\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Registry]
Root: HKLM; Subkey: "SOFTWARE\NaturalPoint\NATURALPOINT\NPClient Location"; ValueType: string; ValueName: "Path"; ValueData: "{app}\TrackIR\"; Flags: uninsdeletekeyifempty
Root: HKLM; Subkey: "SOFTWARE\WOW6432Node\NaturalPoint\NATURALPOINT\NPClient Location"; ValueType: string; ValueName: "Path"; ValueData: "{app}\TrackIR\"; Flags: uninsdeletekeyifempty
Root: HKCU; Subkey: "SOFTWARE\NaturalPoint\NATURALPOINT\NPClient Location"; ValueType: string; ValueName: "Path"; ValueData: "{app}\TrackIR\"; Flags: uninsdeletekeyifempty

[Icons]
Name: "{group}\Simtrack Bridge"; Filename: "{app}\Simtrack.App.exe"
Name: "{group}\Leeme"; Filename: "{app}\LEEME.txt"
Name: "{autodesktop}\Simtrack Bridge"; Filename: "{app}\Simtrack.App.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Simtrack.App.exe"; Description: "Iniciar Simtrack Bridge"; Flags: nowait postinstall skipifsilent

[Code]
procedure KillRunningApps;
var
  ResultCode: Integer;
begin
  Exec('taskkill.exe', '/F /IM Simtrack.App.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec('taskkill.exe', '/F /IM Simtrack.KinectHost.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(800);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
    KillRunningApps;
end;
"@

Set-Content -Path $issPath -Value $iss -Encoding UTF8

Write-Host 'Compilando el instalador (esto tarda un rato)' -ForegroundColor Cyan
& $Iscc '/Q' $issPath | Out-Host

$setup = Join-Path $dist "SimtrackBridge-$Version-Setup.exe"

if (-not (Test-Path $setup)) {
    throw 'La compilacion del instalador no genero el .exe'
}

$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path (Join-Path $dist 'SHA256SUMS.txt') -Value "$hash  SimtrackBridge-$Version-Setup.exe" -Encoding ASCII
Write-Host "SHA256: $hash" -ForegroundColor Cyan

$sizeMb = [math]::Round((Get-Item $setup).Length / 1MB, 1)
Write-Host ''
Write-Host "Listo: $setup  ($sizeMb MB)" -ForegroundColor Green
