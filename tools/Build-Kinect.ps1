# Compila el puente de Kinect v1 (Simtrack.KinectHost.exe)
#
#   powershell -ExecutionPolicy Bypass -File .\tools\Build-Kinect.ps1
#
# Requiere:
#  - .NET Framework 4.x (csc.exe, viene con Windows)
#  - OpenCvSharp4 + modelos en Simtrack.Kinect\deps\lib (tools\Get-Deps.ps1)
#  - freenect.dll y libusb-1.0.dll en deps\lib (OpenKinect/libfreenect)
#
# No necesita el Kinect SDK de Microsoft.

param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$outDir = Join-Path $root 'Simtrack.Kinect\bin'
$source = Join-Path $root 'Simtrack.Kinect\KinectHost.cs'
$rgbSource = Join-Path $root 'Simtrack.Kinect\RgbHeadPose.cs'
$freenectSource = Join-Path $root 'Simtrack.Kinect\FreenectHost.cs'
$sessionSource = Join-Path $root 'Simtrack.Kinect\SessionRecording.cs'
$rotationSource = Join-Path $root 'Simtrack.Kinect\RotationFilter.cs'
$markerSource = Join-Path $root 'Simtrack.Kinect\IrMarkerDetector.cs'
$axisSource = Join-Path $root 'Simtrack.Kinect\AxisConfidence.cs'
$roiSource = Join-Path $root 'Simtrack.Kinect\RoiTracker.cs'
$assocSource = Join-Path $root 'Simtrack.Kinect\FaceAssociation.cs'
$hintSource = Join-Path $root 'Simtrack.Kinect\SpatialHint.cs'
$depthStatsSource = Join-Path $root 'Simtrack.Kinect\DepthStats.cs'
$profileSource = Join-Path $root 'Simtrack.Kinect\TrackingProfile.cs'
$lossSource = Join-Path $root 'Simtrack.Kinect\FrameLossDetector.cs'
$deps = Join-Path $root 'Simtrack.Kinect\deps'

$openCvDll = Join-Path $deps 'lib\OpenCvSharp.dll'
$openCvNative = Join-Path $deps 'lib\OpenCvSharpExtern.dll'
$model = Join-Path $deps 'lib\face_detection_yunet_2023mar.onnx'
$haar = Join-Path $deps 'lib\haarcascade_frontalface_default.xml'
$facemark = Join-Path $deps 'lib\lbfmodel.yaml'

if (-not (Test-Path $openCvDll)) {
    throw 'No se encuentra OpenCvSharp.dll. Ejecuta tools\Get-Deps.ps1.'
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

Write-Host 'Compilando KinectHost (libfreenect + YuNet/LBF)' -ForegroundColor Cyan

& $csc /nologo /target:exe /platform:x64 `
    "/out:$outDir\Simtrack.KinectHost.exe" `
    "/r:$openCvDll" `
    "/r:$netStandard" `
    /r:System.Drawing.dll `
    $source `
    $rgbSource `
    $freenectSource `
    $sessionSource `
    $rotationSource `
    $markerSource `
    $axisSource `
    $roiSource `
    $assocSource `
    $hintSource `
    $depthStatsSource `
    $profileSource `
    $lossSource

if ($LASTEXITCODE -ne 0) {
    throw 'La compilacion ha fallado.'
}

Copy-Item $openCvDll $outDir -Force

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

Write-Host "Listo: $outDir\Simtrack.KinectHost.exe" -ForegroundColor Green
