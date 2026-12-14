# Analiza el registro de marcas IR del host (4.6):
#   Simtrack.KinectHost.exe --freenect --quiet --ir-video --ir-markers --markerlog=marcadores.csv
#   powershell -ExecutionPolicy Bypass -File .\tools\Analyze-Markers.ps1 -Path marcadores.csv
#
# Cada linea: ms;n;x0;y0;area0;x1;y1;area1;... (marcas ordenadas por area).
param([string]$Path = 'marcadores.csv', [int]$Need = 4)

if (-not (Test-Path $Path)) {
    Write-Host "No encuentro $Path" -ForegroundColor Yellow
    exit 1
}

$rows = New-Object System.Collections.Generic.List[object]

foreach ($line in [System.IO.File]::ReadAllLines((Resolve-Path $Path))) {
    $p = $line.Split(';')
    if ($p.Length -lt 2) { continue }

    try {
        $ms = [double]::Parse($p[0], [System.Globalization.CultureInfo]::InvariantCulture)
        $n = [int]::Parse($p[1], [System.Globalization.CultureInfo]::InvariantCulture)
        $rows.Add([pscustomobject]@{ Ms = $ms; N = $n; Parts = $p })
    } catch { }
}

Write-Host "Frames: $($rows.Count)" -ForegroundColor Cyan
if ($rows.Count -eq 0) { exit 1 }

$counts = @($rows | ForEach-Object { $_.N })
$sorted = $counts | Sort-Object
$mean = ($counts | Measure-Object -Average).Average
$p50 = $sorted[[int][Math]::Floor(($sorted.Count - 1) * 0.5)]
$p95 = $sorted[[int][Math]::Floor(($sorted.Count - 1) * 0.95)]
$max = ($counts | Measure-Object -Maximum).Maximum
$withOne = @($rows | Where-Object { $_.N -ge 1 }).Count
$withNeed = @($rows | Where-Object { $_.N -ge $Need }).Count

Write-Host ("Marcas por frame: media {0:F1}  p50 {1}  p95 {2}  max {3}" -f $mean, $p50, $p95, $max)
Write-Host ("Frames con >=1: {0} ({1:P0})   con >={2}: {3} ({4:P0})" -f $withOne, ($withOne / $rows.Count), $Need, $withNeed, ($withNeed / $rows.Count))

# Centroide de la marca mayor (la primera de la linea) en frames con >=1.
$areas = New-Object System.Collections.Generic.List[double]
$prev = $null
$dx = New-Object System.Collections.Generic.List[double]
$dy = New-Object System.Collections.Generic.List[double]

foreach ($r in $rows) {
    if ($r.N -lt 1) { $prev = $null; continue }
    if ($r.Parts.Length -lt 5) { continue }

    $x = [double]::Parse($r.Parts[2], [System.Globalization.CultureInfo]::InvariantCulture)
    $y = [double]::Parse($r.Parts[3], [System.Globalization.CultureInfo]::InvariantCulture)
    $a = [double]::Parse($r.Parts[4], [System.Globalization.CultureInfo]::InvariantCulture)
    $areas.Add($a)

    if ($prev -ne $null) {
        $dt = ($r.Ms - $prev.Ms) / 1000.0
        if ($dt -gt 0.01 -and $dt -lt 0.1) {
            $dx.Add($x - $prev.X)
            $dy.Add($y - $prev.Y)
        }
    }

    $prev = [pscustomobject]@{ Ms = $r.Ms; X = $x; Y = $y }
}

if ($areas.Count -gt 0) {
    $areaMean = ($areas | Measure-Object -Average).Average
    Write-Host ("Area media de la marca mayor: {0:F1} px" -f $areaMean)
}

if ($dx.Count -gt 3) {
    function Noise([System.Collections.Generic.List[double]]$d) {
        $m = ($d | Measure-Object -Average).Average; $s = 0.0
        foreach ($v in $d) { $s += ($v - $m) * ($v - $m) }
        return [Math]::Sqrt($s / $d.Count) / [Math]::Sqrt(2)
    }
    Write-Host ("Ruido HF del centroide mayor: x {0:F2} px  y {1:F2} px" -f (Noise $dx), (Noise $dy))
}
