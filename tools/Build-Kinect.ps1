# Compila el puente de Kinect v1 (Simtrack.KinectHost.exe)
#
#   powershell -ExecutionPolicy Bypass -File .\tools\Build-Kinect.ps1
#
# Requiere:
#  - Kinect for Windows SDK v1.8 (drivers + Microsoft.Kinect.dll)
#  - Kinect for Windows Developer Toolkit v1.8.0 (Face Tracking)
#  - OpenCvSharp4 (ya descargado en Simtrack.Kinect\deps, o lo descarga este script)

param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$outDir = Join-Path $root 'Simtrack.Kinect\bin'
$source = Join-Path $root 'Simtrack.Kinect\KinectHost.cs'
$rgbSource = Join-Path $root 'Simtrack.Kinect\RgbHeadPose.cs'
$irSource = Join-Path $root 'Simtrack.Kinect\NativeIr.cs'
$freenectSource = Join-Path $root 'Simtrack.Kinect\FreenectHost.cs'
$deps = Join-Path $root 'Simtrack.Kinect\deps'

$sdkAssemblies = 'C:\Program Files\Microsoft SDKs\Kinect\v1.8\Assemblies'
$toolkitBin = 'C:\Program Files\Microsoft SDKs\Kinect\Developer Toolkit v1.8.0\bin'
$toolkitRedist = 'C:\Program Files\Microsoft SDKs\Kinect\Developer Toolkit v1.8.0\Redist\amd64'

# Las DLLs del SDK y del Toolkit se buscan primero en deps\lib: asi se puede
# compilar sin instalar ni el SDK ni el Toolkit (es lo que lleva el instalador).
$kinectDll = Join-Path $deps 'lib\Microsoft.Kinect.dll'

if (-not (Test-Path $kinectDll)) {
    $kinectDll = Join-Path $sdkAssemblies 'Microsoft.Kinect.dll'
}

$faceDll = Join-Path $deps 'lib\Microsoft.Kinect.Toolkit.FaceTracking.dll'

if (-not (Test-Path $faceDll)) {
    $faceDll = Join-Path $toolkitBin 'Microsoft.Kinect.Toolkit.FaceTracking.dll'
}

$openCvVersion = '4.13.0.20261107'
$openCvDll = Join-Path $deps 'lib\OpenCvSharp.dll'
$openCvNative = Join-Path $deps 'lib\OpenCvSharpExtern.dll'
$model = Join-Path $deps 'lib\face_detection_yunet_2023mar.onnx'
$haar = Join-Path $deps 'lib\haarcascade_frontalface_default.xml'
$facemark = Join-Path $deps 'lib\lbfmodel.yaml'

if (-not (Test-Path $kinectDll)) {
    throw 'No se encuentra Microsoft.Kinect.dll. Instala Kinect for Windows SDK v1.8.'
}

if (-not (Test-Path $faceDll)) {
    throw "No se encuentra Microsoft.Kinect.Toolkit.FaceTracking.dll. Instala el Developer Toolkit v1.8.0 ($toolkitBin)."
}

if (-not (Test-Path $openCvDll)) {
    throw "No se encuentra OpenCvSharp. Descarga el paquete opencvsharp4 $openCvVersion en $deps."
}

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

$netStandard = Join-Path $deps 'lib\netstandard.dll'

if (-not (Test-Path $netStandard)) {
    $netStandard = 'C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\Facades\netstandard.dll'
}

if (-not (Test-Path $netStandard)) {
    $netStandard = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\netstandard.dll'
}

if (-not (Test-Path $csc)) {
    throw 'No se encuentra csc.exe (.NET Framework 4.x).'
}

New-Item -ItemType Directory -Force -Path $outDir | Out-Null

Write-Host 'Compilando KinectHost (Face Tracking + head pose RGB)' -ForegroundColor Cyan

& $csc /nologo /target:exe /platform:x64 `
    "/out:$outDir\Simtrack.KinectHost.exe" `
    "/r:$kinectDll" `
    "/r:$faceDll" `
    "/r:$openCvDll" `
    "/r:$netStandard" `
    /r:System.Drawing.dll `
    $source `
    $rgbSource `
    $irSource `
    $freenectSource

if ($LASTEXITCODE -ne 0) {
    throw 'La compilacion ha fallado.'
}

Copy-Item $openCvDll $outDir -Force

# Los dos ensamblados gestionados tienen que estar JUNTO al .exe: el SDK los
# deja en la GAC y por eso "funcionaba" en un PC con el SDK instalado, pero en
# uno limpio el host no arranca. Con deps\lib se copian siempre.
Copy-Item $kinectDll $outDir -Force
Copy-Item $faceDll $outDir -Force

# Dependencias de OpenCvSharp para .NET Framework
$extraDlls = @(
    (Join-Path $deps 'lib\System.Memory.dll'),
    (Join-Path $deps 'lib\System.Buffers.dll'),
    (Join-Path $deps 'lib\System.Numerics.Vectors.dll'),
    (Join-Path $deps 'lib\System.Runtime.CompilerServices.Unsafe.dll')
)

foreach ($extra in $extraDlls) {
    if (Test-Path $extra) {
        Copy-Item $extra $outDir -Force
    }
    else {
        Write-Host "Aviso: falta $extra" -ForegroundColor Yellow
    }
}

if (Test-Path $openCvNative) {
    Copy-Item $openCvNative $outDir -Force
    Write-Host 'Copiada OpenCvSharpExtern.dll'
}
else {
    Write-Host "Aviso: no se encuentra $openCvNative" -ForegroundColor Yellow
}

foreach ($nativeDll in 'freenect.dll', 'libusb-1.0.dll') {
    $origin = Join-Path $deps ('lib\' + $nativeDll)

    if (Test-Path $origin) {
        Copy-Item $origin $outDir -Force
        Write-Host ('Copiada ' + $nativeDll)
    }
    else {
        Write-Host ('Aviso: falta ' + $nativeDll) -ForegroundColor Yellow
    }
}

foreach ($extraModel in $model, $haar, $facemark) {
    if (Test-Path $extraModel) {
        Copy-Item $extraModel $outDir -Force
        Write-Host ("Copiado " + (Split-Path $extraModel -Leaf))
    }
    else {
        Write-Host "Aviso: falta $extraModel" -ForegroundColor Yellow
    }
}

# DLLs nativas del Face Tracking.
foreach ($native in 'FaceTrackLib.dll', 'FaceTrackData.dll') {
    $origin = Join-Path $deps ('lib\' + $native)

    if (-not (Test-Path $origin)) {
        $origin = Join-Path $toolkitRedist $native
    }

    if (Test-Path $origin) {
        Copy-Item $origin $outDir -Force
    }
}

Write-Host "Listo: $outDir\Simtrack.KinectHost.exe" -ForegroundColor Green
