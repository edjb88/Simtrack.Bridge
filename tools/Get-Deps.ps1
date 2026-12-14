# Descarga las dependencias del puente del Kinect para compilar desde un clon limpio.
#
#   powershell -ExecutionPolicy Bypass -File .\tools\Get-Deps.ps1
#
# Descarga a Simtrack.Kinect\deps\lib:
#   - OpenCvSharp4 + OpenCvSharpExtern (NuGet, misma version que el resto)
#   - System.Memory / Buffers / Numerics.Vectors / Runtime.CompilerServices.Unsafe
#   - face_detection_yunet_2023mar.onnx (YuNet, opencv_zoo)
#   - haarcascade_frontalface_default.xml (OpenCV)
#   - lbfmodel.yaml (LBF, kurnianggoro/GSOC2017)
#
# No descarga (por licencias/instalacion):
#   - Microsoft.Kinect.dll, Microsoft.Kinect.Toolkit.FaceTracking.dll y las DLL
#     FaceTrack*: vienen del Kinect SDK v1.8 + Developer Toolkit (instalador oficial).
#     Si el SDK esta instalado, este script las copia automaticamente.
#   - freenect.dll y libusb-1.0.dll: se compilan desde OpenKinect/libfreenect
#     (o se copian de una instalacion que ya funcione; ver README).
#
# Si un fichero ya existe no se toca. Para rehacerlo: borra deps\lib y repite.

param(
    [string]$OpenCvVersion = '4.13.0.20261107',
    [string]$Destination = (Join-Path (Split-Path $PSScriptRoot -Parent) 'Simtrack.Kinect\deps\lib')
)

$ErrorActionPreference = 'Stop'

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$tmp = Join-Path $env:TEMP 'simtrack-deps'
New-Item -ItemType Directory -Force -Path $tmp | Out-Null

function Get-IfMissing([string]$Url, [string]$Path) {
    if (Test-Path $Path) {
        Write-Host "  ya existe $(Split-Path $Path -Leaf)"
        return
    }

    Write-Host "  bajando $(Split-Path $Path -Leaf) ..."
    Invoke-WebRequest -Uri $Url -OutFile $Path -UseBasicParsing
}

function Get-Nuget([string]$Id, [string]$Version) {
    $nupkg = Join-Path $tmp "$Id.$Version.nupkg"
    $dir = Join-Path $tmp "$Id.$Version"

    if (-not (Test-Path $nupkg)) {
        Write-Host "  bajando paquete $Id $Version ..."
        $url = "https://api.nuget.org/v3-flatcontainer/$Id/$Version/$Id.$Version.nupkg"
        Invoke-WebRequest -Uri $url -OutFile $nupkg -UseBasicParsing
    }

    if (-not (Test-Path $dir)) {
        Expand-Archive -Path $nupkg -DestinationPath $dir -Force
    }

    return $dir
}

Write-Host '1. Modelos (YuNet, Haar, LBF)' -ForegroundColor Cyan

Get-IfMissing 'https://raw.githubusercontent.com/opencv/opencv_zoo/main/models/face_detection_yunet/face_detection_yunet_2023mar.onnx' (Join-Path $Destination 'face_detection_yunet_2023mar.onnx')
Get-IfMissing 'https://raw.githubusercontent.com/opencv/opencv/4.x/data/haarcascades/haarcascade_frontalface_default.xml' (Join-Path $Destination 'haarcascade_frontalface_default.xml')
Get-IfMissing 'https://raw.githubusercontent.com/kurnianggoro/GSOC2017/master/data/lbfmodel.yaml' (Join-Path $Destination 'lbfmodel.yaml')

Write-Host '2. OpenCvSharp' -ForegroundColor Cyan

$managed = Get-Nuget 'opencvsharp4' $OpenCvVersion
$runtime = Get-Nuget 'opencvsharp4.runtime.win' $OpenCvVersion

$managedDll = Get-ChildItem (Join-Path $managed 'lib') -Recurse -Filter 'OpenCvSharp.dll' -ErrorAction SilentlyContinue |
    Sort-Object FullName | Select-Object -First 1
if ($managedDll) { Copy-Item $managedDll.FullName (Join-Path $Destination 'OpenCvSharp.dll') -Force }
else { Write-Host '  AVISO: no se encontro OpenCvSharp.dll en el paquete' -ForegroundColor Yellow }

$externDll = Get-ChildItem $runtime -Recurse -Filter 'OpenCvSharpExtern.dll' -ErrorAction SilentlyContinue |
    Select-Object -First 1
if ($externDll) { Copy-Item $externDll.FullName (Join-Path $Destination 'OpenCvSharpExtern.dll') -Force }
else { Write-Host '  AVISO: no se encontro OpenCvSharpExtern.dll en el paquete' -ForegroundColor Yellow }

Write-Host '3. System.* (los necesita el compilador csc 4.0)' -ForegroundColor Cyan

$sys = @(
    @{ Id = 'system.memory'; Version = '4.5.5' },
    @{ Id = 'system.buffers'; Version = '4.5.1' },
    @{ Id = 'system.numerics.vectors'; Version = '4.5.0' },
    @{ Id = 'system.runtime.compilerservices.unsafe'; Version = '6.0.0' }
)

foreach ($s in $sys) {
    try {
        $dir = Get-Nuget $s.Id $s.Version
        $dll = Get-ChildItem $dir -Recurse -Filter "$($s.Id.Split('.')[-1]).dll" -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $dll) {
            $dll = Get-ChildItem $dir -Recurse -Filter '*.dll' -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match 'lib\\netstandard2.0' } | Select-Object -First 1
        }
        if ($dll) { Copy-Item $dll.FullName $Destination -Force }
    }
    catch {
        Write-Host "  AVISO: fallo $($s.Id): $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

Write-Host '4. Kinect SDK (si esta instalado)' -ForegroundColor Cyan

$sdk = 'C:\Program Files\Microsoft SDKs\Kinect\v1.8'
$toolkit = 'C:\Program Files\Microsoft SDKs\Kinect\Developer Toolkit v1.8.0'

$copyMap = @(
    @{ Src = (Join-Path $sdk 'Assemblies\Microsoft.Kinect.dll'); Name = 'Microsoft.Kinect.dll' },
    @{ Src = (Join-Path $toolkit 'bin\Microsoft.Kinect.Toolkit.FaceTracking.dll'); Name = 'Microsoft.Kinect.Toolkit.FaceTracking.dll' },
    @{ Src = (Join-Path $toolkit 'Redist\amd64\FaceTrackLib.dll'); Name = 'FaceTrackLib.dll' },
    @{ Src = (Join-Path $toolkit 'Redist\amd64\FaceTrackData.dll'); Name = 'FaceTrackData.dll' }
)

foreach ($c in $copyMap) {
    if (Test-Path $c.Src) {
        Copy-Item $c.Src (Join-Path $Destination $c.Name) -Force
        Write-Host "  copiado $($c.Name)"
    }
    else {
        Write-Host "  falta $($c.Name): instala el Kinect SDK v1.8 + Developer Toolkit" -ForegroundColor Yellow
    }
}

# netstandard.dll: el host lo necesita junto al exe al compilar con csc (Framework 4.8)
$netstandard = Join-Path $Destination 'netstandard.dll'
if (-not (Test-Path $netstandard)) {
    $candidates = @(
        'C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\Facades\netstandard.dll',
        'C:\Windows\Microsoft.NET\Framework\v4.0.30319\netstandard.dll'
    ) | Where-Object { Test-Path $_ }

    if ($candidates) {
        Copy-Item ($candidates | Select-Object -First 1) $netstandard -Force
    }
    else {
        Write-Host '  AVISO: falta netstandard.dll (copia una de las rutas de referencia de .NET Framework 4.8)' -ForegroundColor Yellow
    }
}

Write-Host '5. Comprobacion' -ForegroundColor Cyan

foreach ($f in @('OpenCvSharp.dll', 'OpenCvSharpExtern.dll', 'face_detection_yunet_2023mar.onnx', 'haarcascade_frontalface_default.xml', 'lbfmodel.yaml')) {
    $ok = Test-Path (Join-Path $Destination $f)
    Write-Host ("  {0} {1}" -f $(if ($ok) { '[OK]' } else { '[--]' }), $f)
}

Write-Host ''
Write-Host 'Faltan por conseguir a proposito: freenect.dll y libusb-1.0.dll (compilar/obtener aparte)' -ForegroundColor Yellow
Write-Host 'Despues: powershell -ExecutionPolicy Bypass -File .\tools\Build-Kinect.ps1' -ForegroundColor Green
