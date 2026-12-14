# Compila el evaluador multi-dataset (MultiEval.exe) — banco UPNA + Pandora + DAD-3DHeads.
#
#   powershell -ExecutionPolicy Bypass -File .\tools\Build-MultiEval.ps1
#
# Requiere:
#  - .NET Framework 4.x (csc.exe, viene con Windows)
#  - OpenCvSharp4 + modelos en Simtrack.Kinect\deps\lib (tools\Get-Deps.ps1)
#
# Compila tools\MultiEval\MultiEval.cs + tools\MultiEval\UpnaAdapter.cs +
# Simtrack.Kinect\RgbHeadPose.cs (el pipeline REAL del host, sin modificar) en
# Simtrack.Kinect\bin\MultiEval.exe, junto a las DLLs de OpenCvSharp y los
# modelos, igual que Build-BiwiEval.ps1. No necesita el Kinect ni freenect.dll.
# Anadir un dataset nuevo = anadir un adaptador + una linea en MultiEval.cs.

param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$outDir = Join-Path $root 'Simtrack.Kinect\bin'
$multiSource = Join-Path $root 'tools\MultiEval\MultiEval.cs'
$upnaSource = Join-Path $root 'tools\MultiEval\UpnaAdapter.cs'
$rgbSource = Join-Path $root 'Simtrack.Kinect\RgbHeadPose.cs'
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

Write-Host 'Compilando MultiEval (MultiEval.cs + UpnaAdapter.cs + RgbHeadPose.cs)' -ForegroundColor Cyan

& $csc /nologo /target:exe /platform:x64 `
    "/out:$outDir\MultiEval.exe" `
    "/r:$openCvDll" `
    "/r:$netStandard" `
    /r:System.Drawing.dll `
    $multiSource `
    $upnaSource `
    $rgbSource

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

foreach ($extraModel in $model, $haar, $facemark) {
    if (Test-Path $extraModel) {
        Copy-Item $extraModel $outDir -Force
        Write-Host ("Copiado " + (Split-Path $extraModel -Leaf))
    }
    else {
        Write-Host "Aviso: falta $extraModel" -ForegroundColor Yellow
    }
}

Write-Host "Listo: $outDir\MultiEval.exe" -ForegroundColor Green