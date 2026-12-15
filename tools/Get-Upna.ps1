<#
.SYNOPSIS
    Verifica que una copia local del banco UPNA Head Pose Database esta completa
    y es valida, para que la linea base de mediciones (PRUEBAS.md seccion 18)
    sea reproducible.

.DESCRIPTION
    El banco UPNA (Ariz et al., "The UPNA Head Pose Database", CVIU 148 (2016)
    201-210) se distribuye bajo CC BY-NC-SA 4.0 y NO se incluye en este
    repositorio (mismo criterio que Biwi). Fuente oficial:
    https://www.unavarra.es/gi4e/databases/hpdb

    La descarga es manual: la pagina oficial no expone un enlace directo
    scriptable ni checksums publicados, asi que este script no descarga, sino
    que comprueba una copia local existente.

    Estructura esperada (<raiz>):
      User_01 .. User_10/
        user_NN_video_MM.mp4                    -> 12 videos por usuario (120)
        user_NN_video_MM_groundtruth3D.txt      -> 300 filas x 6 columnas
        user_NN_video_MM_groundtruth2D.txt
        user_NN_video_MM_model3D.txt            -> 54 filas
      Camera_parameters.mat

    Ademas calcula el sha256 de Camera_parameters.mat y lo compara con el ancla
    documentada (la copia usada en la corrida completa del baseline). El ancla
    es una huella de esa copia; una revision oficial distinta puede legamente
    diferir, por eso la diferencia se avisa pero no falla. La puerta dura es la
    integridad estructural (conteo de videos y filas de los groundtruth).

.PARAMETER Root
    Carpeta raiz del banco UPNA (la que contiene User_01..User_10).

.PARAMETER CameraSha256
    sha256 esperado de Camera_parameters.mat. Por defecto, el ancla del baseline
    (corrida completa del 2026-12-14).

.EXAMPLE
    powershell -File tools/Get-Upna.ps1 -Root C:\datos\Head_Pose_Database_UPNA

.NOTES
    Codigo de salida: 0 = copia completa y valida; 1 = incompleta o invalida.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Root,

    [string]$CameraSha256 = 'd1162aee99d98ec958bcf4f5b610c18fb9135acc12f91def76aa6ea86d56edbc'
)

$ErrorActionPreference = 'Stop'

$usuarios  = 1..10 | ForEach-Object { 'User_{0:d2}' -f $_ }
$problemas = New-Object System.Collections.Generic.List[string]
$avisos    = New-Object System.Collections.Generic.List[string]

if (-not (Test-Path -LiteralPath $Root -PathType Container)) {
    Write-Host "[FALLO] La raiz no existe o no es carpeta: $Root"
    exit 1
}
$raiz = (Resolve-Path -LiteralPath $Root).Path

$totalVideos = 0
$totalGt3d   = 0
$totalM3d    = 0

foreach ($u in $usuarios) {
    $upath = Join-Path $raiz $u
    if (-not (Test-Path -LiteralPath $upath -PathType Container)) {
        $problemas.Add("Falta la carpeta $u")
        continue
    }

    $mp4s = @(Get-ChildItem -LiteralPath $upath -Filter '*.mp4' -File)
    if ($mp4s.Count -ne 12) {
        $problemas.Add("$u tiene $($mp4s.Count) videos .mp4 (se esperan 12)")
    }

    foreach ($mp4 in $mp4s) {
        $totalVideos++
        $base = $mp4.BaseName

        $gt3 = Join-Path $upath ("{0}_groundtruth3D.txt" -f $base)
        if (-not (Test-Path -LiteralPath $gt3 -PathType Leaf)) {
            $problemas.Add("Falta ${base}_groundtruth3D.txt")
        }
        else {
            $filas = @(Get-Content -LiteralPath $gt3 | Where-Object { $_.Trim() -ne '' }).Count
            if ($filas -ne 300) {
                $problemas.Add("${base}_groundtruth3D.txt tiene $filas filas (se esperan 300)")
            }
            $totalGt3d++
        }

        $m3 = Join-Path $upath ("{0}_model3D.txt" -f $base)
        if (-not (Test-Path -LiteralPath $m3 -PathType Leaf)) {
            $problemas.Add("Falta ${base}_model3D.txt")
        }
        else {
            $filasM = @(Get-Content -LiteralPath $m3 | Where-Object { $_.Trim() -ne '' }).Count
            if ($filasM -ne 54) {
                $problemas.Add("${base}_model3D.txt tiene $filasM filas (se esperan 54)")
            }
            $totalM3d++
        }

        $g2 = Join-Path $upath ("{0}_groundtruth2D.txt" -f $base)
        if (-not (Test-Path -LiteralPath $g2 -PathType Leaf)) {
            $problemas.Add("Falta ${base}_groundtruth2D.txt")
        }
    }
}

$cam = Join-Path $raiz 'Camera_parameters.mat'
$camHash = $null
if (-not (Test-Path -LiteralPath $cam -PathType Leaf)) {
    $problemas.Add('Falta Camera_parameters.mat')
}
else {
    $camHash = (Get-FileHash -LiteralPath $cam -Algorithm SHA256).Hash.ToLower()
    if ($camHash -ne $CameraSha256.ToLower()) {
        $avisos.Add('Camera_parameters.mat no coincide con el ancla del baseline.')
        $avisos.Add("  encontrado : $camHash")
        $avisos.Add("  ancla       : $($CameraSha256.ToLower())")
        $avisos.Add('  El ancla es la huella de la copia del baseline; una revision oficial distinta puede diferir.')
    }
}

Write-Host "Raiz             : $raiz"
Write-Host "Videos (.mp4)    : $totalVideos / 120"
Write-Host "GT 3D (300 filas): $totalGt3d / 120"
Write-Host "Modelo 3D (54)   : $totalM3d / 120"
if ($camHash) { Write-Host "Camera sha256    : $camHash" }

if ($problemas.Count -gt 0) {
    Write-Host ""
    Write-Host "[FALLO] $($problemas.Count) problema(s):"
    foreach ($p in $problemas) { Write-Host "  - $p" }
    exit 1
}

foreach ($a in $avisos) { Write-Host "[AVISO] $a" }

Write-Host ""
Write-Host '[OK] Copia UPNA completa y valida: 120 videos, 120 GT 3D de 300 filas, 120 modelos 3D de 54 filas y Camera_parameters.mat presente.'
exit 0