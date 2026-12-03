# Compara las poses de Kinect e iPhone del poses.csv (LogCsv).
# Uso: powershell -ExecutionPolicy Bypass -File tools\Compare-Poses.ps1
$csv = Join-Path $env:LOCALAPPDATA 'Simtrack\poses.csv'
$inv = [System.Globalization.CultureInfo]::InvariantCulture
$rows = Get-Content $csv | Select-Object -Skip 1

$k = New-Object System.Collections.Generic.List[object]
$p = New-Object System.Collections.Generic.List[object]

foreach ($row in $rows) {
    $f = $row -split ';'
    if ($f.Count -lt 9) { continue }
    $t = [DateTime]::ParseExact($f[1], 'yyyyMMddHHmmssfff', $inv).ToUniversalTime().ToOADate() * 86400000.0
    $o = [pscustomobject]@{
        ms = $t
        yaw = [double]::Parse($f[6], $inv); pitch = [double]::Parse($f[7], $inv); roll = [double]::Parse($f[8], $inv)
        x = [double]::Parse($f[3], $inv); y = [double]::Parse($f[4], $inv); z = [double]::Parse($f[5], $inv)
    }
    if ($f[2] -eq 'kinect') { $k.Add($o) } elseif ($f[2] -eq 'iphone') { $p.Add($o) }
}

$last = [Math]::Max($k[$k.Count-1].ms, $p[$p.Count-1].ms)
$from = $last - 90000

$kf = @($k | Where-Object { $_.ms -ge $from })
$pf = @($p | Where-Object { $_.ms -ge $from })
$start = [Math]::Max($kf[0].ms, $pf[0].ms)
$end = [Math]::Min($kf[$kf.Count-1].ms, $pf[$pf.Count-1].ms)
$step = 50.0
$n = [int](($end - $start) / $step)
Write-Host ("ventana " + [Math]::Round(($end-$start)/1000,1) + " s, kinect=" + $kf.Count + ", iphone=" + $pf.Count)

function Resample($series, $field) {
    $arr = New-Object double[] $n
    $j = 0
    for ($s = 0; $s -lt $n; $s++) {
        $t = $start + $s * $step
        while ($j -lt $series.Count - 1 -and $series[$j + 1].ms -lt $t) { $j++ }
        $a = $series[$j]; $b = $series[[Math]::Min($j + 1, $series.Count - 1)]
        $span = $b.ms - $a.ms
        $fac = if ($span -gt 0) { ($t - $a.ms) / $span } else { 0 }
        $arr[$s] = $a.$field + ($b.$field - $a.$field) * $fac
    }
    $arr
}

function Corr($a, $b) {
    $len = $a.Count
    if ($len -lt 20) { return 0 }
    $sa = 0.0; $sb = 0.0
    for ($m = 0; $m -lt $len; $m++) { $sa += $a[$m]; $sb += $b[$m] }
    $ma = $sa/$len; $mb = $sb/$len
    $num = 0.0; $da = 0.0; $db = 0.0
    for ($m = 0; $m -lt $len; $m++) { $x = $a[$m]-$ma; $y = $b[$m]-$mb; $num += $x*$y; $da += $x*$x; $db += $y*$y }
    if ($da -le 0 -or $db -le 0) { return 0 }
    $num / [Math]::Sqrt($da*$db)
}

function DiffOf($a) {
    $d = New-Object double[] ($a.Count - 1)
    for ($m = 1; $m -lt $a.Count; $m++) { $d[$m-1] = $a[$m] - $a[$m-1] }
    $d
}

function Report($field, $label) {
    $ka = Resample $kf $field
    $pa = Resample $pf $field

    # correlacion en crudo con barrido de lag
    $best = -2; $bestLag = 0
    foreach ($ls in -6..6) {
        $len = $n - [Math]::Abs($ls)
        if ($len -lt 40) { continue }
        if ($ls -ge 0) { $c = Corr $ka[0..($len-1)] $pa[$ls..($ls+$len-1)] } else { $c = Corr $ka[(-$ls)..((- $ls)+$len-1)] $pa[0..($len-1)] }
        if ($c -gt $best) { $best = $c; $bestLag = $ls }
    }

    # ganancia en ese lag
    $len2 = $n - [Math]::Abs($bestLag)
    $xs = New-Object double[] $len2; $ys = New-Object double[] $len2
    for ($m = 0; $m -lt $len2; $m++) {
        if ($bestLag -ge 0) { $xs[$m] = $pa[$m+$bestLag]; $ys[$m] = $ka[$m] } else { $xs[$m] = $pa[$m]; $ys[$m] = $ka[$m-$bestLag] }
    }
    $mx = ($xs | Measure-Object -Average).Average; $my = ($ys | Measure-Object -Average).Average
    $sxy = 0.0; $sxx = 0.0
    for ($m = 0; $m -lt $len2; $m++) { $sxy += ($xs[$m]-$mx)*($ys[$m]-$my); $sxx += ($xs[$m]-$mx)*($xs[$m]-$mx) }
    $gain = if ($sxx -gt 0) { $sxy/$sxx } else { 0 }

    # correlacion de primeras diferencias (quita offset y deriva)
    $kd = DiffOf $ka; $pd = DiffOf $pa
    $bestD = -2; $bestLagD = 0
    foreach ($ls in -6..6) {
        $len = $kd.Count - [Math]::Abs($ls)
        if ($len -lt 40) { continue }
        if ($ls -ge 0) { $c = Corr $kd[0..($len-1)] $pd[$ls..($ls+$len-1)] } else { $c = Corr $kd[(-$ls)..((- $ls)+$len-1)] $pd[0..($len-1)] }
        if ($c -gt $bestD) { $bestD = $c; $bestLagD = $ls }
    }

    [pscustomobject]@{
        Eje = $label
        Corr = [Math]::Round($best, 2)
        Lag_ms = [Math]::Round($bestLag * $step)
        Ganancia = [Math]::Round($gain, 2)
        Corr_Delta = [Math]::Round($bestD, 2)
        Lag_Delta_ms = [Math]::Round($bestLagD * $step)
        Rango_K = [Math]::Round((($ys | Measure-Object -Maximum).Maximum - ($ys | Measure-Object -Minimum).Minimum), 1)
        Rango_I = [Math]::Round((($xs | Measure-Object -Maximum).Maximum - ($xs | Measure-Object -Minimum).Minimum), 1)
    }
}

@(
    Report 'yaw' 'yaw'
    Report 'pitch' 'pitch'
    Report 'roll' 'roll'
    Report 'x' 'X'
    Report 'y' 'Y'
    Report 'z' 'Z'
) | Format-Table -AutoSize
