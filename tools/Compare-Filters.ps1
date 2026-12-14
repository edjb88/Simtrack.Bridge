# Compara el filtro One Euro en Euler con el filtro en cuaterniones a partir de
# un rawlog de 18 columnas (el que escribe el host por defecto).
#
#   Simtrack.KinectHost.exe --freenect --rawlog=crudo.csv
#   powershell -ExecutionPolicy Bypass -File .\tools\Compare-Filters.ps1 -Path crudo.csv
#
# Columnas: 1-3 crudo (yaw/pitch/roll), 12-14 salida Euler, 15-17 salida cuaternion.
param([string]$Path = 'crudo.csv')

if (-not (Test-Path $Path)) {
    Write-Host "No encuentro $Path. Genera uno con --rawlog=crudo.csv" -ForegroundColor Yellow
    exit 1
}

$rows = New-Object System.Collections.Generic.List[object]

foreach ($line in [System.IO.File]::ReadAllLines((Resolve-Path $Path))) {
    $p = $line.Split(';')
    if ($p.Length -lt 18) { continue }

    try {
        $rows.Add([pscustomobject]@{
            Ms = [double]::Parse($p[0], [System.Globalization.CultureInfo]::InvariantCulture)
            RawY = [double]::Parse($p[1], [System.Globalization.CultureInfo]::InvariantCulture)
            RawP = [double]::Parse($p[2], [System.Globalization.CultureInfo]::InvariantCulture)
            RawR = [double]::Parse($p[3], [System.Globalization.CultureInfo]::InvariantCulture)
            Ey = [double]::Parse($p[12], [System.Globalization.CultureInfo]::InvariantCulture)
            Ep = [double]::Parse($p[13], [System.Globalization.CultureInfo]::InvariantCulture)
            Er = [double]::Parse($p[14], [System.Globalization.CultureInfo]::InvariantCulture)
            Qy = [double]::Parse($p[15], [System.Globalization.CultureInfo]::InvariantCulture)
            Qp = [double]::Parse($p[16], [System.Globalization.CultureInfo]::InvariantCulture)
            Qr = [double]::Parse($p[17], [System.Globalization.CultureInfo]::InvariantCulture)
        })
    } catch { }
}

Write-Host "Muestras: $($rows.Count)" -ForegroundColor Cyan
if ($rows.Count -lt 10) { Write-Host 'Muy pocas muestras' -ForegroundColor Yellow; exit 1 }

function Noise([scriptblock]$get) {
    $d = New-Object System.Collections.Generic.List[double]
    for ($i = 1; $i -lt $rows.Count; $i++) {
        $dt = ($rows[$i].Ms - $rows[$i - 1].Ms) / 1000.0
        if ($dt -gt 0.01 -and $dt -lt 0.08) { $d.Add((& $get $rows[$i]) - (& $get $rows[$i - 1])) }
    }
    if ($d.Count -lt 2) { return 0.0 }
    $mean = ($d | Measure-Object -Average).Average
    $s = 0.0
    foreach ($x in $d) { $s += ($x - $mean) * ($x - $mean) }
    return [Math]::Sqrt($s / $d.Count) / [Math]::Sqrt(2)
}

function MeanStep([scriptblock]$get) {
    $d = New-Object System.Collections.Generic.List[double]
    for ($i = 1; $i -lt $rows.Count; $i++) {
        $dt = ($rows[$i].Ms - $rows[$i - 1].Ms) / 1000.0
        if ($dt -gt 0.01 -and $dt -lt 0.08) { $d.Add([Math]::Abs((& $get $rows[$i]) - (& $get $rows[$i - 1]))) }
    }
    if ($d.Count -eq 0) { return 0.0 }
    return ($d | Measure-Object -Average).Average
}

function PairStats([scriptblock]$a, [scriptblock]$b) {
    $d = New-Object System.Collections.Generic.List[double]
    foreach ($r in $rows) { $d.Add([Math]::Abs((& $a $r) - (& $b $r))) }
    return @((($d | Measure-Object -Average).Average), (($d | Measure-Object -Maximum).Maximum))
}

Write-Host 'Ruido de alta frecuencia (grados) y salto medio por muestra:' -ForegroundColor Cyan
Write-Host ("  {0,-6} {1,10} {2,10} {3,10}   {4,9} {5,9} {6,9}" -f 'eje', 'crudo', 'Euler', 'cuaternion', 'saltoR', 'saltoE', 'saltoQ')

foreach ($axis in @(
    @{ N = 'yaw';   R = { param($r) $r.RawY }; E = { param($r) $r.Ey }; Q = { param($r) $r.Qy } },
    @{ N = 'pitch'; R = { param($r) $r.RawP }; E = { param($r) $r.Ep }; Q = { param($r) $r.Qp } },
    @{ N = 'roll';  R = { param($r) $r.RawR }; E = { param($r) $r.Er }; Q = { param($r) $r.Qr } }
)) {
    Write-Host ("  {0,-6} {1,10:F2} {2,10:F2} {3,10:F2}   {4,9:F2} {5,9:F2} {6,9:F2}" -f `
        $axis.N, (Noise $axis.R), (Noise $axis.E), (Noise $axis.Q), (MeanStep $axis.R), (MeanStep $axis.E), (MeanStep $axis.Q))
}

Write-Host ''
foreach ($axis in @(
    @{ N = 'yaw';   R = { param($r) $r.RawY }; E = { param($r) $r.Ey }; Q = { param($r) $r.Qy } },
    @{ N = 'pitch'; R = { param($r) $r.RawP }; E = { param($r) $r.Ep }; Q = { param($r) $r.Qp } },
    @{ N = 'roll';  R = { param($r) $r.RawR }; E = { param($r) $r.Er }; Q = { param($r) $r.Qr } }
)) {
    $d = PairStats $axis.E $axis.Q
    Write-Host ("  {0,-6} |Euler - cuaternion| media {1,6:F2}  max {2,7:F2}" -f $axis.N, $d[0], $d[1])
}
