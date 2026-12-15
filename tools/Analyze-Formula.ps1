# Analyze-Formula: caracterizacion de la formula 2D de yaw de TryEstimateYuNet
# (PRUEBAS.md seccion 20). Dos partes:
#  Parte 1 (UPNA, anclada a GT): curva yaw 2D vs GT por bines firmados de 5
#    grados; sesgo, RMSE, acuerdo de signo y donde deja de ser monotonica.
#    Entrada: CSV --out de MultiEval (separado por COMAS, lineas '#' de
#    cabecera, cultura invariante).
#  Parte 2 (sesion de Eduard, sin GT): recalcula los terminos de la formula
#    (eyeLen/faceW, noseEye, sinEye, noseMouth, sinMouth, sinYaw, yaw2D) desde
#    el landmarklog del host y los VALIDA contra el rawYaw del rawlog (deben
#    coincidir; si no, el mapeo de indices es incorrecto). Bines por |yaw PnP|
#    como proxy de angulo: el PnP vailea en angulos bajos (PRUEBAS seccion 16),
#    los bines de |pnp| < 15 estan contaminados; los de > 35 son fiables.
# Parsing SIEMPRE con cultura invariante (el host y MultiEval escriben puntos
# decimales).
# Uso: .\Analyze-Formula.ps1 -FullCsv multi_eval_upna_full.csv `
#        -RawLog crudo.csv -LandmarkLog landmarks.csv
param(
  [string]$FullCsv,
  [string]$RawLog,
  [string]$LandmarkLog
)

$inv = [System.Globalization.CultureInfo]::InvariantCulture

function Get-D([string]$s) {
  $v = 0.0
  [void][double]::TryParse($s, [System.Globalization.NumberStyles]::Float, $inv, [ref]$v)
  $v
}

function Get-Mean($vals) {
  if ($vals.Count -eq 0) { return 0.0 }
  $s = 0.0
  foreach ($v in $vals) { $s += $v }
  $s / $vals.Count
}

function Fmt([double]$v) { [string]::Format($inv, '{0:F2}', $v) }

# ---------------------------------------------------------------- Parte 1: UPNA
if ($FullCsv) {
  Write-Host ''
  Write-Host '=== Parte 1: UPNA - yaw 2D vs GT (bines de 5 grados, anclado a GT) ==='
  $gtAll = New-Object System.Collections.ArrayList
  $estAll = New-Object System.Collections.ArrayList
  $errAll = New-Object System.Collections.ArrayList
  $pnpAll = New-Object System.Collections.ArrayList
  foreach ($line in (Get-Content $FullCsv)) {
    if ($line.Length -eq 0) { continue }
    if ($line[0] -eq '#') { continue }
    $f = $line -split ','
    if ($f.Count -lt 16) { continue }
    if ($f[0] -eq 'seq') { continue }
    if ($f[2] -ne '1' -or $f[3] -ne '1') { continue }
    [void]$estAll.Add((Get-D $f[4]))
    [void]$gtAll.Add((Get-D $f[7]))
    [void]$errAll.Add((Get-D $f[10]))
    [void]$pnpAll.Add((Get-D $f[13]))
  }
  Write-Host ('frames usados (ok=1 y gt_ok=1): ' + $gtAll.Count)

  # Bines firmados de 5 grados
  $bins = @{}
  for ($i = 0; $i -lt $gtAll.Count; $i++) {
    $b = [int]([math]::Floor($gtAll[$i] / 5.0) * 5)
    if (-not $bins.ContainsKey($b)) { $bins[$b] = (New-Object System.Collections.ArrayList) }
    [void]$bins[$b].Add($i)
  }
  Write-Host ''
  Write-Host ('{0,5} {1,6} {2,8} {3,8} {4,8} {5,8} {6,8} {7,8} {8,7}' -f 'bin', 'n', 'GT', '2D', 'abs2D', 'sesgo', 'RMSE', 'absPnP', 'signo%')
  foreach ($b in ($bins.Keys | Sort-Object)) {
    $idx = $bins[$b]
    $n = $idx.Count
    $mGT = Get-Mean ($idx | ForEach-Object { $gtAll[$_] })
    $mEst = Get-Mean ($idx | ForEach-Object { $estAll[$_] })
    $mAbs = Get-Mean ($idx | ForEach-Object { [math]::Abs($estAll[$_]) })
    $bias = Get-Mean ($idx | ForEach-Object { $errAll[$_] })
    $msq = 0.0
    foreach ($i in $idx) { $msq += $errAll[$i] * $errAll[$i] }
    $rmse = [math]::Sqrt($msq / $n)
    $mPnp = Get-Mean ($idx | ForEach-Object { [math]::Abs($pnpAll[$_]) })
    $signOk = 0; $signN = 0
    foreach ($i in $idx) {
      if ([math]::Abs($gtAll[$i]) -ge 5 -and [math]::Abs($estAll[$i]) -ge 2) {
        $signN++
        if ($gtAll[$i] * $estAll[$i] -gt 0) { $signOk++ }
      }
    }
    $signPct = if ($signN -gt 0) { 100.0 * $signOk / $signN } else { -1.0 }
    Write-Host ('{0,5} {1,6} {2,8} {3,8} {4,8} {5,8} {6,8} {7,8} {8,7}' -f $b, $n, (Fmt $mGT), (Fmt $mEst), (Fmt $mAbs), (Fmt $bias), (Fmt $rmse), (Fmt $mPnp), (Fmt $signPct))
  }

  # Bines por |GT|: monotonicidad de la media |2D|
  Write-Host ''
  Write-Host '--- por |GT| (5 grados): monotonicidad de la media |yaw 2D| ---'
  Write-Host ('{0,10} {1,6} {2,8} {3,8} {4,8}' -f 'binGT', 'n', 'absGT', 'abs2D', 'absPnP')
  $absBins = @{}
  for ($i = 0; $i -lt $gtAll.Count; $i++) {
    $b = [int]([math]::Floor([math]::Abs($gtAll[$i]) / 5.0) * 5)
    if (-not $absBins.ContainsKey($b)) { $absBins[$b] = (New-Object System.Collections.ArrayList) }
    [void]$absBins[$b].Add($i)
  }
  $prev = -1.0
  $breakAt = $null
  foreach ($b in ($absBins.Keys | Sort-Object)) {
    $idx = $absBins[$b]
    if ($idx.Count -lt 20) { continue }
    $mAbsGT = Get-Mean ($idx | ForEach-Object { [math]::Abs($gtAll[$_]) })
    $mAbs2D = Get-Mean ($idx | ForEach-Object { [math]::Abs($estAll[$_]) })
    $mAbsP = Get-Mean ($idx | ForEach-Object { [math]::Abs($pnpAll[$_]) })
    Write-Host ('{0,10} {1,6} {2,8} {3,8} {4,8}' -f ($b.ToString() + '-' + ($b + 5).ToString()), $idx.Count, (Fmt $mAbsGT), (Fmt $mAbs2D), (Fmt $mAbsP))
    if ($prev -ge 0 -and $mAbs2D -lt ($prev - 0.5) -and $null -eq $breakAt) { $breakAt = $b }
    $prev = $mAbs2D
  }
  if ($null -ne $breakAt) {
    Write-Host ('==> la media |2D| Deja de crecer (baja mas de 0,5) a partir del bin |GT| ' + $breakAt + '-' + ($breakAt + 5))
  } else {
    Write-Host '==> la media |2D| no presenta caidas claras con n>=20 (revisar bins pequenos)'
  }
  $maxGT = ($gtAll | ForEach-Object { [math]::Abs($_) } | Measure-Object -Maximum).Maximum
  Write-Host ('==> |GT| maximo del banco: ' + (Fmt $maxGT) + ' grados (los bines >-' + ([int]([math]::Floor($maxGT / 5)) * 5) + ' quedan sin datos)')
}

# ------------------------------------------------------- Parte 2: terminos (Eduard)
if ($RawLog -and $LandmarkLog) {
  Write-Host ''
  Write-Host '=== Parte 2: terminos de la formula recalculados (sesion Eduard) ==='

  # Landmarks: ticks;ok;X;Y;W;H; x0;y0;...;x67;y67  (142 campos)
  $lmTicks = New-Object System.Collections.ArrayList
  $lmOk = New-Object System.Collections.ArrayList
  $lmEyeNorm = New-Object System.Collections.ArrayList
  $lmNoseEye = New-Object System.Collections.ArrayList
  $lmSinEye = New-Object System.Collections.ArrayList
  $lmNoseMouth = New-Object System.Collections.ArrayList
  $lmSinMouth = New-Object System.Collections.ArrayList
  $lmSinYaw = New-Object System.Collections.ArrayList
  $lmYaw2 = New-Object System.Collections.ArrayList
  $lmRows = 0
  $lmRowsNoFace = 0
  foreach ($line in (Get-Content $LandmarkLog)) {
    $f = $line -split ';'
    if ($f.Count -lt 142) { $lmRowsNoFace++; continue }
    $lmRows++
    [void]$lmTicks.Add((Get-D $f[0]))
    if ($f[1] -ne '1') {
      [void]$lmOk.Add(0); [void]$lmEyeNorm.Add(0.0); [void]$lmNoseEye.Add(0.0); [void]$lmSinEye.Add(0.0)
      [void]$lmNoseMouth.Add(0.0); [void]$lmSinMouth.Add(0.0); [void]$lmSinYaw.Add(0.0); [void]$lmYaw2.Add(0.0)
      continue
    }
    [void]$lmOk.Add(1)
    $faceW = Get-D $f[4]
    # puntos 30..67 -> campos 66..141
    $x = New-Object 'double[]' 68
    $y = New-Object 'double[]' 68
    for ($k = 30; $k -le 67; $k++) { $x[$k] = Get-D $f[(6 + 2 * $k)]; $y[$k] = Get-D $f[(7 + 2 * $k)] }
    $eyeDx = $x[45] - $x[36]; $eyeDy = $y[45] - $y[36]
    $mouthDx = $x[54] - $x[48]; $mouthDy = $y[54] - $y[48]
    $eyeLen = [math]::Sqrt($eyeDx * $eyeDx + $eyeDy * $eyeDy)
    $mouthLen = [math]::Sqrt($mouthDx * $mouthDx + $mouthDy * $mouthDy)
    $eyeCx = 0.0; $mouthCx = 0.0; $noseCx = 0.0
    for ($k = 36; $k -le 47; $k++) { $eyeCx += $x[$k] }
    for ($k = 48; $k -le 67; $k++) { $mouthCx += $x[$k] }
    for ($k = 30; $k -le 35; $k++) { $noseCx += $x[$k] }
    $eyeCx /= 12.0; $mouthCx /= 20.0; $noseCx /= 6.0
    $sinEye = 0.0; $sinMouth = 0.0; $noseEye = 0.0; $noseMouth = 0.0
    if ($eyeLen -gt 5) { $noseEye = ($noseCx - $eyeCx) / $eyeLen; $sinEye = -$noseEye / (135.0 / 450.0) }
    if ($mouthLen -gt 5) { $noseMouth = ($noseCx - $mouthCx) / $mouthLen; $sinMouth = -$noseMouth / (125.0 / 300.0) }
    $sinYaw = ($sinEye + $sinMouth) / 2.0
    if ($sinYaw -gt 1.0) { $sinYaw = 1.0 } elseif ($sinYaw -lt -1.0) { $sinYaw = -1.0 }
    $yaw2 = [math]::Asin($sinYaw) * 180.0 / [math]::PI
    $eyeNormVal = 0.0
    if ($faceW -gt 0) { $eyeNormVal = $eyeLen / $faceW }
    [void]$lmEyeNorm.Add($eyeNormVal)
    [void]$lmNoseEye.Add($noseEye); [void]$lmSinEye.Add($sinEye)
    [void]$lmNoseMouth.Add($noseMouth); [void]$lmSinMouth.Add($sinMouth)
    [void]$lmSinYaw.Add($sinYaw); [void]$lmYaw2.Add($yaw2)
  }
  Write-Host ('filas landmarklog: ' + ($lmRows + $lmRowsNoFace) + ' (con cara: ' + $lmRows + ', sin cara: ' + $lmRowsNoFace + ')')

  # Rawlog: ms;rawYaw;rawPitch;rawRoll;calidad;ancho;pnpYaw;... (18 columnas ';')
  $rawRows = 0; $joined = 0
  $maxDiff = 0.0; $within = 0
  $jPnp = New-Object System.Collections.ArrayList
  $jQual = New-Object System.Collections.ArrayList
  $jEyeNorm = New-Object System.Collections.ArrayList
  $jNoseEye = New-Object System.Collections.ArrayList
  $jSinEye = New-Object System.Collections.ArrayList
  $jNoseMouth = New-Object System.Collections.ArrayList
  $jSinMouth = New-Object System.Collections.ArrayList
  $jSinYaw = New-Object System.Collections.ArrayList
  $jYaw2 = New-Object System.Collections.ArrayList
  $jRawYaw = New-Object System.Collections.ArrayList
  foreach ($line in (Get-Content $RawLog)) {
    $f = $line -split ';'
    if ($f.Count -lt 12) { continue }
    $rawRows++
    $ms = Get-D $f[0]; $rawYaw = Get-D $f[1]; $qual = Get-D $f[4]; $pnp = Get-D $f[6]
    # busqueda binaria del landmark mas proximo (ticks en la misma escala que ms)
    # OJO: el punto medio usa FLOOR; [int](x.5) redondea a par y con lo=hi-1
    # y hi par puede producir un bucle infinito.
    $lo = 0; $hi = $lmTicks.Count - 1
    while ($lo -lt $hi) {
      $mid = [int][math]::Floor(($lo + $hi) / 2)
      if ($lmTicks[$mid] -lt $ms) { $lo = $mid + 1 } else { $hi = $mid }
    }
    $best = -1; $bestD = [double]::MaxValue
    foreach ($c in @(($lo - 1), $lo, ($lo + 1))) {
      if ($c -ge 0 -and $c -lt $lmTicks.Count) {
        $d = [math]::Abs($lmTicks[$c] - $ms)
        if ($d -lt $bestD) { $bestD = $d; $best = $c }
      }
    }
    if ($best -lt 0 -or $bestD -gt 100 -or $lmOk[$best] -ne 1) { continue }
    $joined++
    $diff = [math]::Abs($lmYaw2[$best] - $rawYaw)
    if ($diff -gt $maxDiff) { $maxDiff = $diff }
    if ($diff -le 0.05) { $within++ }
    [void]$jPnp.Add([math]::Abs($pnp)); [void]$jQual.Add($qual)
    [void]$jEyeNorm.Add($lmEyeNorm[$best]); [void]$jNoseEye.Add($lmNoseEye[$best])
    [void]$jSinEye.Add($lmSinEye[$best]); [void]$jNoseMouth.Add($lmNoseMouth[$best])
    [void]$jSinMouth.Add($lmSinMouth[$best]); [void]$jSinYaw.Add($lmSinYaw[$best])
    [void]$jYaw2.Add($lmYaw2[$best]); [void]$jRawYaw.Add($rawYaw)
  }
  Write-Host ('filas rawlog: ' + $rawRows + '  unidas a landmark: ' + $joined)
  Write-Host ('VALIDACION recalculo vs rawYaw: diff max = ' + (Fmt $maxDiff) + ' grados; dentro de 0,05: ' + (Fmt (100.0 * $within / [math]::Max(1, $joined))) + ' %')
  if ($maxDiff -gt 0.5) { Write-Host 'AVISO: el recalculo NO reproduce el rawYaw; revisar el mapeo de indices antes de leer las tablas.' }

  # Bines por |pnp| (proxy de angulo)
  Write-Host ''
  Write-Host ('{0,8} {1,5} {2,7} {3,7} {4,9} {5,9} {6,8} {7,9} {8,9} {9,8} {10,7} {11,7} {12,7}' -f 'absPnP', 'n', 'cal', 'cosPnP', 'eyeLen/W', 'noseEye', 'sinEye', 'noseMouth', 'sinMouth', 'sinYaw', 'yaw2D', 'abs2D', 'rawYaw')
  $tbins = @{}
  for ($i = 0; $i -lt $jPnp.Count; $i++) {
    $b = [int]([math]::Floor($jPnp[$i] / 5.0) * 5)
    if (-not $tbins.ContainsKey($b)) { $tbins[$b] = (New-Object System.Collections.ArrayList) }
    [void]$tbins[$b].Add($i)
  }
  foreach ($b in ($tbins.Keys | Sort-Object)) {
    $idx = $tbins[$b]
    $n = $idx.Count
    $cosP = Get-Mean ($idx | ForEach-Object { [math]::Cos($jPnp[$_] * [math]::PI / 180.0) })
    Write-Host ('{0,8} {1,5} {2,7} {3,7} {4,9} {5,9} {6,8} {7,9} {8,9} {9,8} {10,7} {11,7} {12,7}' -f (Fmt $b), $n,
      (Fmt (Get-Mean ($idx | ForEach-Object { $jQual[$_] }))),
      (Fmt $cosP),
      (Fmt (Get-Mean ($idx | ForEach-Object { $jEyeNorm[$_] }))),
      (Fmt (Get-Mean ($idx | ForEach-Object { $jNoseEye[$_] }))),
      (Fmt (Get-Mean ($idx | ForEach-Object { $jSinEye[$_] }))),
      (Fmt (Get-Mean ($idx | ForEach-Object { $jNoseMouth[$_] }))),
      (Fmt (Get-Mean ($idx | ForEach-Object { $jSinMouth[$_] }))),
      (Fmt (Get-Mean ($idx | ForEach-Object { $jSinYaw[$_] }))),
      (Fmt (Get-Mean ($idx | ForEach-Object { $jYaw2[$_] }))),
      (Fmt (Get-Mean ($idx | ForEach-Object { [math]::Abs($jYaw2[$_]) }))),
      (Fmt (Get-Mean ($idx | ForEach-Object { $jRawYaw[$_] }))))
  }
  Write-Host ''
  Write-Host 'Nota: bines con |pnp| bajos estan contaminados (el PnP vailea en frontal, seccion 16).'
}