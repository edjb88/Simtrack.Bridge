# Descarga y verifica el banco Biwi Kinect Head Pose Database (Paso 1 del plan).
#
#   powershell -ExecutionPolicy Bypass -File .\tools\Get-Biwi.ps1
#   powershell -File .\tools\Get-Biwi.ps1 -Source C:\ruta\recibido.tgz
#
# El dataset NO se redistribuye en el repo (licencia de uso NO COMERCIAL para
# investigacion/educacion). Este script lo deja en biwi\ (gitignored) y
# verifica su estructura: hpdb\01..24 con *.png, *_pose.txt y rgb.cal.
#
# Fuentes:
#  - Original: https://data.vision.ee.ethz.ch/cvl/gfanelli/kinect_head_pose_db.tgz
#    Desde 2026-12 devuelve 403 ("Server unable to read htaccess file"); los
#    espejos conocidos (HuggingFace, fast.ai, Kaggle, Wayback) no tienen el
#    archivo (ver PRUEBAS.md seccion 0).
#  - Si los autores te lo envian por email, pasa el archivo con -Source.
#
# Verificacion de integridad opcional: -ExpectedMd5 / -ExpectedSha256 /
# -ExpectedSize. Referencia conocida de la copia que distribuyo fast.ai:
# 452.316.199 bytes, md5 00f4ccf66e8cba184bc292fdc08fb237 (fastai
# datasets.py); no seguro que coincida con el archivo original completo.
#
# Codigos de salida: 0 = OK, 1 = fallo (con mensaje claro).

param(
    [string]$Source = 'https://data.vision.ee.ethz.ch/cvl/gfanelli/kinect_head_pose_db.tgz',
    [string]$Destination = (Join-Path (Split-Path $PSScriptRoot -Parent) 'biwi'),
    [switch]$Force,
    [string]$ExpectedMd5 = '',
    [string]$ExpectedSha256 = '',
    [long]$ExpectedSize = 0
)

$ErrorActionPreference = 'Stop'

function Fail([string]$msg) {
    Write-Host $msg -ForegroundColor Red
    exit 1
}

$hpdb = Join-Path $Destination 'hpdb'

function Test-BiwiStructure {
    param([string]$Dir)

    if (-not (Test-Path (Join-Path $Dir '01'))) { return $false }

    for ($i = 1; $i -le 24; $i++) {
        $seq = '{0:d2}' -f $i
        $sdir = Join-Path $Dir $seq
        if (-not (Test-Path $sdir)) { return $false }
        $png = @(Get-ChildItem $sdir -Filter '*.png' -ErrorAction SilentlyContinue)
        $pose = @(Get-ChildItem $sdir -Filter '*_pose.txt' -ErrorAction SilentlyContinue)
        $cal = Test-Path (Join-Path $sdir 'rgb.cal')
        if ($png.Count -eq 0 -or $pose.Count -eq 0 -or -not $cal) { return $false }
    }

    return $true
}

if (-not $Force -and (Test-BiwiStructure $hpdb)) {
    Write-Host "El banco Biwi ya esta verificado en $hpdb (usa -Force para re-descargar)."
    Write-Host "Evaluacion: .\Simtrack.Kinect\bin\BiwiEval.exe `"$hpdb`" --out biwi_eval.csv"
    exit 0
}

# 1. Obtener el archivo (URL o local)
if ($Source -match '^https?://') {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $tempFile = Join-Path $env:TEMP 'kinect_head_pose_db.tgz'

    if ((Test-Path $tempFile) -and -not $Force) {
        Write-Host "Reutilizando descarga existente: $tempFile"
    }
    else {
        Write-Host "Descargando $Source ..."
        try {
            Invoke-WebRequest -Uri $Source -OutFile $tempFile -UseBasicParsing
        }
        catch {
            Fail ("Descarga fallida: " + $_.Exception.Message + "`n" +
                  "Si el servidor devuelve 403 (como el enlace original de ETH), pide el dataset " +
                  "a los autores (ver PRUEBAS.md seccion 0 y el borrador de email del workspace) " +
                  "y ejecuta de nuevo con -Source <archivo-recibido>.")
        }
    }
}
elseif (Test-Path $Source) {
    $tempFile = (Resolve-Path $Source).Path
    Write-Host "Usando archivo local: $tempFile"
}
else {
    Fail "-Source no es una URL http(s) ni existe como archivo: $Source"
}

# 2. Verificaciones opcionales de integridad
$item = Get-Item $tempFile
if ($ExpectedSize -gt 0 -and $item.Length -ne $ExpectedSize) {
    Fail ("Tamano incorrecto: " + $item.Length + " bytes, esperado " + $ExpectedSize)
}

if ($ExpectedMd5) {
    $md5 = (Get-FileHash -Path $tempFile -Algorithm MD5).Hash.ToLower()
    if ($md5 -ne $ExpectedMd5.ToLower()) { Fail "MD5 incorrecto: $md5" }
    Write-Host 'MD5 OK'
}

if ($ExpectedSha256) {
    $sha = (Get-FileHash -Path $tempFile -Algorithm SHA256).Hash.ToLower()
    if ($sha -ne $ExpectedSha256.ToLower()) { Fail "SHA256 incorrecto: $sha" }
    Write-Host 'SHA256 OK'
}

if (-not $ExpectedMd5 -and -not $ExpectedSha256 -and $ExpectedSize -eq 0) {
    Write-Host 'Aviso: sin checksum esperado; solo se verificara la estructura tras extraer.' -ForegroundColor Yellow
}

# 3. Extraer (tar -xzf; Windows 10 1803+ trae bsdtar)
$tar = Get-Command tar -ErrorAction SilentlyContinue
if (-not $tar) {
    Fail 'No se encuentra tar.exe (Windows 10 1803+ lo incluye). Extrae el tgz a mano en ' + $Destination
}

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
Write-Host "Extrayendo en $Destination ..."
& tar -xzf $tempFile -C $Destination
if ($LASTEXITCODE -ne 0) {
    Fail "tar ha fallado (codigo $LASTEXITCODE). El archivo puede estar corrupto o no ser un tgz."
}

# 4. Verificar estructura
if (-not (Test-BiwiStructure $hpdb)) {
    Fail "Tras extraer no hay 24 secuencias completas en $hpdb (cada una con *.png, *_pose.txt y rgb.cal). El tgz no es el banco Biwi."
}

Write-Host "OK: banco Biwi verificado en $hpdb (24 secuencias completas)." -ForegroundColor Green
Write-Host "Evaluacion: .\Simtrack.Kinect\bin\BiwiEval.exe `"$hpdb`" --out biwi_eval.csv"
exit 0