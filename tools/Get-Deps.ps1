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
# freenect.dll y libusb-1.0.dll no se descargan de internet: vienen
# vendorizados en Simtrack.Kinect\vendor y se copian aqui si faltan (ver
# Simtrack.Kinect\vendor\README.md y sus licencias). Asi un clon limpio y la CI
# pueden compilar el host y el instalador sin pasos manuales.
#
# No hace falta el Kinect SDK de Microsoft.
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

# 0. Binarios nativos vendorizados (freenect/libusb)
$vendor = Join-Path (Split-Path $PSScriptRoot -Parent) 'Simtrack.Kinect\vendor'

foreach ($name in @('freenect.dll', 'libusb-1.0.dll')) {
    $src = Join-Path $vendor $name
    $dst = Join-Path $Destination $name

    if ((Test-Path $src) -and -not (Test-Path $dst)) {
        Copy-Item $src $dst -Force
        Write-Host "  vendorizado $name"
    }
}

# Modelos con verificacion de integridad. YuNet se publica con Git LFS en
# opencv_zoo: raw.githubusercontent.com sirve un puntero de 131 bytes en vez
# del modelo real, hay que usar media.githubusercontent.com. La instalacion
# v1.3.1 se publico con ese punteo roto porque Get-Deps solo comprobaba que
# el fichero existiera. Ahora se verifica tamano (y hash en YuNet) tanto en
# ficheros ya existentes como en descargas nuevas, y se falla en voz alta.
$models = [ordered]@{
    'face_detection_yunet_2023mar.onnx' = @{
        Url     = 'https://media.githubusercontent.com/media/opencv/opencv_zoo/main/models/face_detection_yunet/face_detection_yunet_2023mar.onnx'
        MinSize = 200000
        Sha256  = '8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4'
    }
    'haarcascade_frontalface_default.xml' = @{
        Url     = 'https://raw.githubusercontent.com/opencv/opencv/4.x/data/haarcascades/haarcascade_frontalface_default.xml'
        MinSize = 500000
    }
    'lbfmodel.yaml' = @{
        Url     = 'https://raw.githubusercontent.com/kurnianggoro/GSOC2017/master/data/lbfmodel.yaml'
        MinSize = 50000000
    }
}

function Test-ModelOk($File, $Spec) {
    if (-not $File) { return $false }
    if ($File.Length -lt $Spec.MinSize) { return $false }
    if ($Spec.Sha256) {
        return ((Get-FileHash $File.FullName -Algorithm SHA256).Hash.ToLower() -eq $Spec.Sha256)
    }
    return $true
}

function Get-Model([string]$Name) {
    $spec = $models[$Name]
    $path = Join-Path $Destination $Name
    $existing = if (Test-Path $path) { Get-Item $path } else { $null }

    if ($existing -and (Test-ModelOk $existing $spec)) {
        Write-Host "  ya existe y es valido $Name"
        return
    }
    if ($existing) {
        Write-Host "  $Name existente no pasa la verificacion (puntero LFS o descarga truncada); se rehace" -ForegroundColor Yellow
    }

    Write-Host "  bajando $Name ..."
    $tmpFile = Join-Path $tmp $Name
    Invoke-WebRequest -Uri $spec.Url -OutFile $tmpFile -UseBasicParsing

    if (-not (Test-ModelOk (Get-Item $tmpFile) $spec)) {
        Remove-Item $tmpFile -Force
        throw "$Name descargado no pasa la verificacion de integridad. URL: $($spec.Url)"
    }

    Move-Item $tmpFile $path -Force
}

function Get-Nuget([string]$Id, [string]$Version) {
    $nupkg = Join-Path $tmp "$Id.$Version.nupkg"
    $dir = Join-Path $tmp "$Id.$Version"

    if (-not (Test-Path $nupkg)) {
        Write-Host "  bajando paquete $Id $Version ..."
        $url = "https://api.nuget.org/v3-flatcontainer/$Id/$Version/$Id.$Version.nupkg"
        Invoke-WebRequest -Uri $url -OutFile $nupkg -UseBasicParsing
    }

    # Directorio ausente o vacio (que deja un intento de extraccion fallido)
    # obligan a extraer de nuevo; un .nupkg es un zip y ZipFile no rechaza la
    # extension como hace Expand-Archive en Windows PowerShell 5.1.
    $needsExtract = -not (Test-Path $dir)
    if (-not $needsExtract) {
        $needsExtract = -not (Get-ChildItem $dir -ErrorAction SilentlyContinue)
    }

    if ($needsExtract) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::ExtractToDirectory($nupkg, $dir)
    }

    return $dir
}

Write-Host '1. Modelos (YuNet, Haar, LBF)' -ForegroundColor Cyan

foreach ($name in $models.Keys) { Get-Model $name }

Write-Host '2. OpenCvSharp' -ForegroundColor Cyan

$managed = Get-Nuget 'opencvsharp4' $OpenCvVersion
$runtime = Get-Nuget 'opencvsharp4.runtime.win' $OpenCvVersion

# El host se compila con csc (net48): hay que usar el build netstandard2.0 de
# OpenCvSharp, no el de net8.0 (que referencia System.Runtime 8 y no compila).
$managedDll = Get-ChildItem (Join-Path $managed 'lib') -Recurse -Filter 'OpenCvSharp.dll' -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match '\\lib\\netstandard2\.0\\' } |
    Select-Object -First 1

if (-not $managedDll) {
    $managedDll = Get-ChildItem (Join-Path $managed 'lib') -Recurse -Filter 'OpenCvSharp.dll' -ErrorAction SilentlyContinue |
        Sort-Object FullName | Select-Object -First 1
}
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

Write-Host '4. netstandard para csc' -ForegroundColor Cyan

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

foreach ($f in @('OpenCvSharp.dll', 'OpenCvSharpExtern.dll', 'freenect.dll', 'libusb-1.0.dll')) {
    $ok = Test-Path (Join-Path $Destination $f)
    Write-Host ("  {0} {1}" -f $(if ($ok) { '[OK]' } else { '[--]' }), $f)
}

$modelosInvalidos = @()
foreach ($name in $models.Keys) {
    $file = Get-Item (Join-Path $Destination $name) -ErrorAction SilentlyContinue
    $ok = Test-ModelOk $file $models[$name]
    Write-Host ("  {0} {1}" -f $(if ($ok) { '[OK]' } else { '[FALLO]' }), $name)
    if (-not $ok) { $modelosInvalidos += $name }
}

if ($modelosInvalidos.Count -gt 0) {
    throw ('Modelos no validos en deps\lib: [' + ($modelosInvalidos -join ', ') + ']. Borra deps\lib y vuelve a ejecutar Get-Deps.ps1.')
}

Write-Host ''
Write-Host 'freenect.dll y libusb-1.0.dll se copian de Simtrack.Kinect\vendor (licencias y origen en vendor\README.md).' -ForegroundColor Yellow
Write-Host 'Despues: powershell -ExecutionPolicy Bypass -File .\tools\Build-Kinect.ps1' -ForegroundColor Green
