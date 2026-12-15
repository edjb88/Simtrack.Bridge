# ANALIZA-SATURACION: firma de saturacion del yaw 2D en extremos (PRUEBAS.md seccion 19).
# Validado con datos reales el 15-12-2026 (sesion gafas + barba; datos en
# docs/mediciones/saturacion_yaw_*). Parseo SIEMPRE con cultura invariante:
# el host escribe los CSV con puntos decimales (InvariantCulture).
# Uso:  .\Analyze-Saturacion.ps1 -RawLog crudo.csv -LandmarkLog landmarks.csv [-OutCsv serie.csv]
#
#Entrada:
#  - RawLog      (host --rawlog=): 18 columnas ';' cultura invariante:
#      0 ms | 1 rawYaw | 2 rawPitch | 3 rawRoll | 4 calidad | 5 anchoCara |
#      6 pnpYaw | 7 altYaw | 8 altPitch | 9 altRoll | 10 reprojErr | 11 altErr |
#      12..17 euler/quat yaw,pitch,roll
#  - LandmarkLog (host --landmarklog=): "ticks;1;X;Y;W;H;x0;y0;..." (142 campos)
#      o "ticks;0" si no hay cara. Se usa para el % de deteccion.
#
#Salida: firma de saturacion (yaw 2D vs PnP en el extremo) + valores para la
#tabla de condiciones de PRUEBAS.md + CSV de serie temporal opcional.
param(
    [Parameter(Mandatory = $true)][string]$RawLog,
    [Parameter(Mandatory = $true)][string]$LandmarkLog,
    [string]$OutCsv
)
$ErrorActionPreference = 'Stop'
$ns  = [System.Globalization.NumberStyles]::Float
$inv = [System.Globalization.CultureInfo]::InvariantCulture

# ---- rawlog ----
$ms = New-Object System.Collections.Generic.List[double]
$yaw2d = New-Object System.Collections.Generic.List[double]
$pitch = New-Object System.Collections.Generic.List[double]
$roll = New-Object System.Collections.Generic.List[double]
$qual = New-Object System.Collections.Generic.List[double]
$pnp = New-Object System.Collections.Generic.List[double]
$reproj = New-Object System.Collections.Generic.List[double]

foreach ($ln in Get-Content -LiteralPath $RawLog) {
    if ([string]::IsNullOrWhiteSpace($ln)) { continue }
    $p = $ln.Split(';')
    if ($p.Count -lt 12) { continue }
    $a = 0.0; $b = 0.0; $c = 0.0; $d = 0.0; $q = 0.0; $w = 0.0; $pn = 0.0; $re = 0.0
    if (-not [double]::TryParse($p[0], $ns, $inv, [ref]$a)) { continue }
    if (-not [double]::TryParse($p[1], $ns, $inv, [ref]$b)) { continue }
    if (-not [double]::TryParse($p[2], $ns, $inv, [ref]$c)) { continue }
    if (-not [double]::TryParse($p[3], $ns, $inv, [ref]$d)) { continue }
    if (-not [double]::TryParse($p[4], $ns, $inv, [ref]$q)) { continue }
    if (-not [double]::TryParse($p[6], $ns, $inv, [ref]$pn)) { continue }
    if (-not [double]::TryParse($p[10], $ns, $inv, [ref]$re)) { continue }
    $ms.Add($a); $yaw2d.Add($b); $pitch.Add($c); $roll.Add($d)
    $qual.Add($q); $pnp.Add($pn); $reproj.Add($re)
}
$nRaw = $ms.Count
if ($nRaw -eq 0) { Write-Host 'rawlog vacio'; exit 1 }

# ---- landmarklog: % deteccion ----
$nLm = 0; $nDetLm = 0
foreach ($ln in Get-Content -LiteralPath $LandmarkLog) {
    if ([string]::IsNullOrWhiteSpace($ln)) { continue }
    $nLm++
    $p = $ln.Split(';')
    if ($p.Count -ge 2 -and $p[1] -eq '1') { $nDetLm++ }
}
$detPct = if ($nLm -gt 0) { 100.0 * $nDetLm / $nLm } else { 0.0 }

# ---- estadisticas (tabla de condiciones) ----
function Sd([System.Collections.Generic.List[double]]$v) {
    $m = ($v | Measure-Object -Average).Average
    $s = 0.0
    foreach ($x in $v) { $s += ($x - $m) * ($x - $m) }
    return [Math]::Sqrt($s / $v.Count)
}
$qMean = ($qual | Measure-Object -Average).Average
$sdYaw = Sd $yaw2d; $sdPitch = Sd $pitch; $sdRoll = Sd $roll

# ---- firma de saturacion ----
$max2d = 0.0; $iMax2d = 0
$maxPnp = 0.0; $iMaxPnp = 0
for ($i = 0; $i -ne $nRaw; $i++) {
    if ([Math]::Abs($yaw2d[$i]) -gt $max2d) { $max2d = [Math]::Abs($yaw2d[$i]); $iMax2d = $i }
    if ([Math]::Abs($pnp[$i])    -gt $maxPnp) { $maxPnp = [Math]::Abs($pnp[$i]);   $iMaxPnp = $i }
}
# Ventana de sostenimiento: frames consecutivos alrededor del extremo PnP con
# |pnp| > 0.8 * maxPnp (el PnP sigue el extremo segun el diagnostico UPNA).
$thr = 0.8 * $maxPnp
$lo = $iMaxPnp; $hi = $iMaxPnp
while ($lo -gt 0 -and [Math]::Abs($pnp[$lo - 1]) -gt $thr) { $lo-- }
while ($hi -lt $nRaw - 1 -and [Math]::Abs($pnp[$hi + 1]) -gt $thr) { $hi++ }
$sum2dWin = 0.0; $sumPnpWin = 0.0; $cntWin = 0
for ($i = $lo; $i -le $hi; $i++) { $sum2dWin += [Math]::Abs($yaw2d[$i]); $sumPnpWin += [Math]::Abs($pnp[$i]); $cntWin++ }
$m2dWin = if ($cntWin -gt 0) { $sum2dWin / $cntWin } else { 0.0 }
$mPnpWin = if ($cntWin -gt 0) { $sumPnpWin / $cntWin } else { 0.0 }

Write-Host ("frames rawlog={0}  landmarklog={1}  deteccion={2:F2}%" -f $nRaw, $nLm, $detPct)
Write-Host ("calidad media={0:F3}  sd yaw={1:F2}  sd pitch={2:F2}  sd roll={3:F2}" -f $qMean, $sdYaw, $sdPitch, $sdRoll)
Write-Host ''
Write-Host ('--- firma de saturacion ---')
Write-Host ('max |yaw 2D| = {0:F2} (frame {1})' -f $max2d, $iMax2d)
Write-Host ('max |yaw PnP| = {0:F2} (frame {1})' -f $maxPnp, $iMaxPnp)
Write-Host ('ventana sostenimiento [{0}..{1}] ({2} frames): mean|2D|={3:F2}  mean|PnP|={4:F2}  hueco={5:F2}' -f $lo, $hi, $cntWin, $m2dWin, $mPnpWin, ($mPnpWin - $m2dWin))
if ($maxPnp -gt ($max2d + 5.0)) {
    Write-Host 'VEREDICTO: el PnP alcanza un extremo mayor que la salida 2D -> COMPRESION del yaw 2D (coincide con UPNA).'
} else {
    Write-Host 'VEREDICTO: sin compresion clara 2D-vs-PnP en esta sesion (revizar segmentacion del extremo).'
}

# ---- CSV de serie temporal (cultura invariante, como los CSV del repo) ----
if ($OutCsv) {
    $fmtOut = '{0:F1};{1:F3};{2:F3};{3:F3};{4:F3};{5:F3};{6:F3}'
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine('ms;yaw2d;yawpnp;pitch;roll;calidad;reprojerr')
    for ($i = 0; $i -ne $nRaw; $i++) {
        [void]$sb.AppendLine([string]::Format($inv, $fmtOut, $ms[$i], $yaw2d[$i], $pnp[$i], $pitch[$i], $roll[$i], $qual[$i], $reproj[$i]))
    }
    [System.IO.File]::WriteAllText($OutCsv, $sb.ToString(), (New-Object System.Text.UTF8Encoding($false)))
    Write-Host ('serie temporal: ' + $OutCsv)
}