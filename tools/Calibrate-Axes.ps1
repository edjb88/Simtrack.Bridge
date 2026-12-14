# Calcula el mapa de ejes (signo y ganancia) comparando el Kinect con el iPhone.
#
#   powershell -ExecutionPolicy Bypass -File .\tools\Calibrate-Axes.ps1
#   powershell -ExecutionPolicy Bypass -File .\tools\Calibrate-Axes.ps1 -Csv .\poses.csv
#
# Lee poses.csv (ajuste "LogCsv": true en simtrack.settings.json), que guarda
# la pose CRUDA de cada fuente antes de aplicar Invert*/Gain*. Ajusta
# iphone = a + b * kinect por eje y propone:
#
#   Invert<Eje> = (b < 0)      Gain<Eje> = |b|
#
# El resultado se pega en %LocalAppData%\Simtrack\simtrack.settings.json.
# La correlacion de las diferencias (CorrD) es la que hay que mirar: quita
# offsets y deriva, que en esta comparacion sobran.

param(
    [string]$Csv = (Join-Path $env:LOCALAPPDATA 'Simtrack\poses.csv'),
    [int]$StepMs = 50,
    [int]$LagMs = 300,
    [int]$MinSeconds = 10
)

$ErrorActionPreference = 'Stop'
$inv = [System.Globalization.CultureInfo]::InvariantCulture

if (-not (Test-Path $Csv)) {
    throw "No encuentro $Csv. Activa LogCsv y graba una secuencia de rotacion + desplazamiento."
}

$axes = 'yaw', 'pitch', 'roll', 'x', 'y', 'z'
$like = @{ yaw = 'Yaw'; pitch = 'Pitch'; roll = 'Roll'; x = 'X'; y = 'Y'; z = 'Z' }

$series = @{ iphone = New-Object System.Collections.Generic.List[object]; kinect = New-Object System.Collections.Generic.List[object] }

$line = 0

foreach ($row in Get-Content $Csv) {
    $line++

    if ($line -eq 1) { continue }

    $f = $row -split ';'

    if ($f.Count -lt 9) { continue }

    $source = $f[2].Trim()

    if (-not $series.ContainsKey($source)) { continue }

    $ms = [DateTime]::ParseExact($f[1].Trim(), 'yyyyMMddHHmmssfff', $inv).ToOADate() * 86400000.0

    $series[$source].Add([pscustomobject]@{
        ms = $ms
        yaw = [double]::Parse($f[6], $inv)
        pitch = [double]::Parse($f[7], $inv)
        roll = [double]::Parse($f[8], $inv)
        x = [double]::Parse($f[3], $inv)
        y = [double]::Parse($f[4], $inv)
        z = [double]::Parse($f[5], $inv)
    })
}

$k = $series.kinect
$p = $series.iphone

if ($k.Count -lt 20 -or $p.Count -lt 20) {
    throw "Hacen falta las dos fuentes en el CSV (kinect=$($k.Count), iphone=$($p.Count))."
}

$start = [Math]::Max($k[0].ms, $p[0].ms)
$end = [Math]::Min($k[$k.Count - 1].ms, $p[$p.Count - 1].ms)
$seconds = ($end - $start) / 1000.0

if ($seconds -lt $MinSeconds) {
    throw ("Solo hay {0:N1} s solapados; graba al menos {1} s con las dos fuentes." -f $seconds, $MinSeconds)
}

Write-Host ("Ventana comun: {0:N1} s  (kinect {1} muestras, iphone {2} muestras)" -f $seconds, $k.Count, $p.Count)

# Remuestreo lineal a una rejilla comun.
$n = [int](($end - $start) / $StepMs)

function Resample($list, $field) {
    $arr = New-Object double[] $n
    $j = 0

    for ($s = 0; $s -lt $n; $s++) {
        $t = $start + $s * $StepMs

        while ($j -lt $list.Count - 2 -and $list[$j + 1].ms -lt $t) { $j++ }

        $a = $list[$j]
        $b = $list[[Math]::Min($j + 1, $list.Count - 1)]
        $span = $b.ms - $a.ms
        $fac = if ($span -gt 0) { ($t - $a.ms) / $span } else { 0.0 }
        $arr[$s] = $a.$field + ($b.$field - $a.$field) * $fac
    }

    return , $arr
}

function Corr($a, $b) {
    $len = $a.Count
    if ($len -lt 20) { return 0.0 }

    $sa = 0.0; $sb = 0.0
    for ($m = 0; $m -lt $len; $m++) { $sa += $a[$m]; $sb += $b[$m] }
    $ma = $sa / $len; $mb = $sb / $len

    $num = 0.0; $da = 0.0; $db = 0.0
    for ($m = 0; $m -lt $len; $m++) {
        $x = $a[$m] - $ma; $y = $b[$m] - $mb
        $num += $x * $y; $da += $x * $x; $db += $y * $y
    }

    if ($da -le 0 -or $db -le 0) { return 0.0 }

    return $num / [Math]::Sqrt($da * $db)
}

function Slope($xs, $ys) {
    $len = $xs.Count
    $mx = 0.0; $my = 0.0
    for ($m = 0; $m -lt $len; $m++) { $mx += $xs[$m]; $my += $ys[$m] }
    $mx /= $len; $my /= $len

    $sxy = 0.0; $sxx = 0.0
    for ($m = 0; $m -lt $len; $m++) {
        $sxy += ($xs[$m] - $mx) * ($ys[$m] - $my)
        $sxx += ($xs[$m] - $mx) * ($xs[$m] - $mx)
    }

    if ($sxx -le 0) { return 0.0 }

    return $sxy / $sxx
}

function DeltaOf($a) {
    $d = New-Object double[] ($a.Count - 1)
    for ($m = 1; $m -lt $a.Count; $m++) { $d[$m - 1] = $a[$m] - $a[$m - 1] }
    return , $d
}

function DeltaOf($a, $window) {
    # Derivada sobre una ventana ancha: a 7 Hz los fotogramas llegan en escalones
    # y una diferencia de un paso solo mide el ruido de cuantizacion.
    $w = [Math]::Min($window, [int]($a.Count / 4))

    if ($w -lt 1) { $w = 1 }

    $d = New-Object double[] ($a.Count - 2 * $w)

    for ($m = 0; $m -lt $d.Count; $m++) { $d[$m] = $a[$m + 2 * $w] - $a[$m] }

    return , $d
}

$rows = @()
$config = @{}
$skipped = @()

foreach ($axis in $axes) {
    $ka = Resample $k $axis
    $pa = Resample $p $axis

    $b = Slope $ka $pa
    $r = Corr $ka $pa

    # Correlacion de la derivada con ventana de 250 ms (5 pasos de la rejilla).
    $kd = DeltaOf $ka 5
    $pd = DeltaOf $pa 5
    $rd = Corr $kd $pd

    $rangoK = ($ka | Measure-Object -Maximum).Maximum - ($ka | Measure-Object -Minimum).Minimum
    $rangoI = ($pa | Measure-Object -Maximum).Maximum - ($pa | Measure-Object -Minimum).Minimum

    $invert = $b -lt 0
    $gain = [Math]::Round([Math]::Abs($b), 2)

    # Sin recorrido propio no se puede deducir nada: el eje esta muerto o es ruido.
    $sinSenal = $rangoK -lt [Math]::Max(0.5, 0.1 * $rangoI)
    $debil = [Math]::Abs($rd) -lt 0.6 -or [Math]::Abs($r) -lt 0.6
    $fueraDeRango = $gain -lt 0.1 -or $gain -gt 8.0

    $estado = 'OK'

    if ($sinSenal) { $estado = 'SIN SENAL' }
    elseif ($debil) { $estado = 'CORR BAJA' }
    elseif ($fueraDeRango) { $estado = 'GANANCIA RARA' }

    if ($estado -eq 'OK') {
        $config['Invert' + $like[$axis]] = $invert
        $config['Gain' + $like[$axis]] = $gain
    }
    else {
        $skipped += $like[$axis]
    }

    $rows += [pscustomobject]@{
        Eje = $like[$axis]
        Corr = [Math]::Round($r, 2)
        CorrD = [Math]::Round($rd, 2)
        Pendiente = [Math]::Round($b, 2)
        Invert = $invert
        Gain = $gain
        RangoK = [Math]::Round($rangoK, 1)
        RangoI = [Math]::Round($rangoI, 1)
        Estado = $estado
    }
}

Write-Host ''
$rows | Format-Table -AutoSize | Out-String -Width 220 | Write-Host

if ($skipped.Count -gt 0) {
    Write-Host ('Ejes sin datos fiables (no se toca su ajuste): ' + ($skipped -join ', ')) -ForegroundColor Yellow
    Write-Host '  SIN SENAL = la fuente no se movio en ese eje; CORR BAJA = no sigue al iPhone; GANANCIA RARA = probablemente el eje esta muerto.' -ForegroundColor Yellow
    Write-Host '  Repite la grabacion moviendo ese eje con recorrido amplio y lento.' -ForegroundColor Yellow
}

Write-Host ''
Write-Host 'Pega esto en simtrack.settings.json (los ejes omitidos se quedan como estaban):' -ForegroundColor Cyan

if ($config.Count -eq 0) {
    Write-Host '  (ningun eje valido; graba otra secuencia)' -ForegroundColor Yellow
}
else {
    $config | ConvertTo-Json -Depth 3
}



