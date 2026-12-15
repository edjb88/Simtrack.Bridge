# Analiza-ViaB.ps1 - Valida la via B (hibrido 2D/PnP) sobre UPNA y la sesion
# de saturacion, sin tocar el host.
#
# Paso 1: recalibra el yaw PnP contra UPNA. Nudos = medias firmadas por bin de
#         GT de 5 grados (n>=50): (pnp_medio -> gt_medio). Interpolacion lineal
#         por tramos y extrapolacion con pendiente 1 fuera del rango.
# Paso 2: valida h(pnp) por bines de GT vs 2D y vs PnP crudo.
# Paso 3: simula el hibrido con dos disparos comparables:
#           Mag: w = smoothstep(max(|yaw2d|,|corr|), c0, c1)
#           Dis: w = smoothstep(|yaw2d - corr|, c0, c1)
#         MAE por bines de GT para cada disparo.
# Paso 4: tabla por segmentos de la sesion de saturacion: yaw2d, corr y salida
#         simulada bajo cada disparo, junto al offset nariz-ojos (proxy geometrico
#         del giro, independiente de la formula 2D y del PnP).
#
# Uso: powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/Analyze-ViaB.ps1

param(
    [string]$FullCsv = 'multi_eval_upna_full.csv',
    [string]$SerieCsv = 'docs/mediciones/saturacion_yaw_serie.csv',
    [string]$LandmarkCsv = 'docs/mediciones/saturacion_yaw_landmarks.csv',
    [double]$Cut0 = 20.0,
    [double]$Cut1 = 35.0
)

$ErrorActionPreference = 'Stop'
$inv = [System.Globalization.CultureInfo]::InvariantCulture

function SmoothStep([double]$x, [double]$a, [double]$b) {
    if ($x -le $a) { return 0.0 }
    if ($x -ge $b) { return 1.0 }
    $t = ($x - $a) / ($b - $a)
    return $t * $t * (3.0 - 2.0 * $t)
}

# --- Paso 1: nudos de la recalibracion PnP -------------------------------
$byBin = @{}
foreach ($line in (Get-Content $FullCsv)) {
    if ($line.StartsWith('#')) { continue }
    $f = $line.Split(',')
    if ($f.Length -lt 18) { continue }
    if ($f[2] -ne '1' -or $f[3] -ne '1') { continue }
    $gt = [double]::Parse($f[7], $inv)
    $pnp = [double]::Parse($f[13], $inv)
    $b = [math]::Floor($gt / 5) * 5
    if (-not $byBin.ContainsKey($b)) { $byBin[$b] = @{ n = 0; sgt = 0.0; spnp = 0.0 } }
    $byBin[$b].n++; $byBin[$b].sgt += $gt; $byBin[$b].spnp += $pnp
}
$knots = @()
foreach ($b in ($byBin.Keys | Sort-Object)) {
    $d = $byBin[$b]
    if ($d.n -lt 50) { continue }
    $knots += [pscustomobject]@{ Pnp = $d.spnp / $d.n; Gt = $d.sgt / $d.n; N = $d.n }
}
$knots = $knots | Sort-Object Pnp
Write-Host "nudos ($($knots.Count)):"
foreach ($k in $knots) { '  {0,8:F2} -> {1,7:F2}  (n={2})' -f $k.Pnp, $k.Gt, $k.N }

function CorrectPnp([double]$pnp, $knots) {
    $first = $knots[0]; $last = $knots[$knots.Count - 1]
    if ($pnp -le $first.Pnp) { return $first.Gt + ($pnp - $first.Pnp) }
    if ($pnp -ge $last.Pnp) { return $last.Gt + ($pnp - $last.Pnp) }
    for ($i = 1; $i -lt $knots.Count; $i++) {
        if ($pnp -le $knots[$i].Pnp) {
            $a = $knots[$i - 1]; $b = $knots[$i]
            $t = ($pnp - $a.Pnp) / ($b.Pnp - $a.Pnp)
            return $a.Gt + $t * ($b.Gt - $a.Gt)
        }
    }
    return $last.Gt
}

# --- Paso 2+3: validacion y hibrido por bines de GT ----------------------
$bins = @{}
foreach ($line in (Get-Content $FullCsv)) {
    if ($line.StartsWith('#')) { continue }
    $f = $line.Split(',')
    if ($f.Length -lt 18) { continue }
    if ($f[2] -ne '1' -or $f[3] -ne '1') { continue }
    $gt = [double]::Parse($f[7], $inv)
    $y2 = [double]::Parse($f[4], $inv)
    $hc = CorrectPnp ([double]::Parse($f[13], $inv)) $knots
    $b = [math]::Floor($gt / 5) * 5
    if (-not $bins.ContainsKey($b)) {
        $bins[$b] = @{ n = 0; e2 = 0.0; ep = 0.0; eh = 0.0; em = 0.0; ed = 0.0; wm = 0.0; wd = 0.0 }
    }
    $d = $bins[$b]
    $d.n++
    $d.e2 += [math]::Abs($y2 - $gt)
    $d.ep += [math]::Abs(($hc) - $gt)   # placeholder, se recalcula abajo con pnp crudo
    $m = [math]::Max([math]::Abs($y2), [math]::Abs($hc))
    $disc = [math]::Abs($y2 - $hc)
    $wm = SmoothStep $m $Cut0 $Cut1
    $wd = SmoothStep $disc $Cut0 $Cut1
    $outM = (1.0 - $wm) * $y2 + $wm * $hc
    $outD = (1.0 - $wd) * $y2 + $wd * $hc
    $d.em += [math]::Abs($outM - $gt)
    $d.ed += [math]::Abs($outD - $gt)
    $d.wm += $wm
    $d.wd += $wd
}
# PnP crudo por bin (para la columna comparativa)
foreach ($line in (Get-Content $FullCsv)) {
    if ($line.StartsWith('#')) { continue }
    $f = $line.Split(',')
    if ($f.Length -lt 18) { continue }
    if ($f[2] -ne '1' -or $f[3] -ne '1') { continue }
    $gt = [double]::Parse($f[7], $inv)
    $b = [math]::Floor($gt / 5) * 5
    if ($bins.ContainsKey($b)) { $bins[$b].ep += [math]::Abs([double]::Parse($f[13], $inv) - $gt) }
}
Write-Host "`nUPNA por bin de GT (MAE grados):"
Write-Host "binGT      n    2D   PnPcrudo  PnPcorr   Hib-Mag  Hib-Dis   wMag   wDis"
foreach ($b in ($bins.Keys | Sort-Object)) {
    $d = $bins[$b]
    if ($d.n -lt 50) { continue }
    '{0,4}  {1,6}  {2,5:F2}  {3,8:F2}  {4,7:F2}  {5,8:F2}  {6,8:F2}  {7,6:F2}  {8,6:F2}' -f `
        $b, $d.n, ($d.e2 / $d.n), ($d.ep / $d.n), ($d.eh / $d.n), ($d.em / $d.n), ($d.ed / $d.n), ($d.wm / $d.n), ($d.wd / $d.n)
}

# --- Paso 4: segmentos de la sesion de saturacion ------------------------
$segDefs = @(
    @('QUIETO 0-9   ', 0, 9000),
    @('EXTNEG 9-17  ', 9000, 17000),
    @('EXTPOS 17-25 ', 17000, 25000),
    @('MEDIO 25-43  ', 25000, 43000),
    @('EXTNEG 43-49 ', 43500, 49500),
    @('FIN 49-60    ', 49500, 61000)
)

# Offset nariz-ojos desde el landmarklog (proxy geometrico del giro)
$lOff = @{}
if (Test-Path $LandmarkCsv) {
    $lrows = @()
    foreach ($line in (Get-Content $LandmarkCsv)) {
        $f = $line.Split(';')
        if ($f.Count -lt 142 -or $f[1] -ne '1') { continue }
        $lx = 0.0; $rx = 0.0
        for ($i = 36; $i -le 41; $i++) { $lx += [double]::Parse($f[6 + 2 * $i], $inv) }
        for ($i = 42; $i -le 47; $i++) { $rx += [double]::Parse($f[6 + 2 * $i], $inv) }
        $lx /= 6; $rx /= 6
        $nx = [double]::Parse($f[66], $inv)
        $ed = [math]::Abs($rx - $lx)
        $lrows += [pscustomobject]@{ Ms = [double]::Parse($f[0], $inv); Off = ($nx - ($lx + $rx) / 2) / ($ed + 0.001) }
    }
    $lms0 = $lrows[0].Ms
    foreach ($seg in $segDefs) {
        $s = 0.0; $n = 0
        foreach ($r in $lrows) {
            $t = $r.Ms - $lms0
            if ($t -ge $seg[1] -and $t -lt $seg[2]) { $s += $r.Off; $n++ }
        }
        if ($n -gt 0) { $lOff[$seg[0]] = $s / $n }
    }
}

# Serie del host: simula ambas salidas por segmento
if (Test-Path $SerieCsv) {
    $srows = @()
    foreach ($line in (Get-Content $SerieCsv | Select-Object -Skip 1)) {
        $f = $line.Split(';')
        if ($f.Length -lt 3) { continue }
        $srows += [pscustomobject]@{
            Ms  = [double]::Parse($f[0], $inv)
            Y2  = [double]::Parse($f[1], $inv)
            Pnp = [double]::Parse($f[2], $inv)
        }
    }
    $sms0 = $srows[0].Ms
    Write-Host "`nSesion por segmento (salidas simuladas, grados):"
    Write-Host "segmento          n    yaw2d    corr    outMag   outDis   offNariz"
    foreach ($seg in $segDefs) {
        $n = 0; $sy = 0.0; $sc = 0.0; $sm = 0.0; $sd = 0.0
        foreach ($r in $srows) {
            $t = $r.Ms - $sms0
            if ($t -lt $seg[1] -or $t -ge $seg[2]) { continue }
            $hc = CorrectPnp $r.Pnp $knots
            $m = [math]::Max([math]::Abs($r.Y2), [math]::Abs($hc))
            $wm = SmoothStep $m $Cut0 $Cut1
            $wd = SmoothStep ([math]::Abs($r.Y2 - $hc)) $Cut0 $Cut1
            $n++
            $sy += $r.Y2; $sc += $hc
            $sm += (1.0 - $wm) * $r.Y2 + $wm * $hc
            $sd += (1.0 - $wd) * $r.Y2 + $wd * $hc
        }
        if ($n -eq 0) { continue }
        $off = ''
        if ($lOff.ContainsKey($seg[0])) { $off = '{0:F3}' -f $lOff[$seg[0]] }
        '{0}  {1,4}  {2,7:F1}  {3,7:F1}  {4,8:F1}  {5,8:F1}  {6}' -f `
            $seg[0], $n, ($sy / $n), ($sc / $n), ($sm / $n), ($sd / $n), $off
    }
}