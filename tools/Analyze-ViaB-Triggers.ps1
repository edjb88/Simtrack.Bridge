# Analyze-ViaB-Triggers.ps1 - Barrido de disparos del hibrido 2D/PnP (via B).
#
# Para cada variante de disparo (Mag/Dis x cortes) calcula:
#   - MAE por bines de GT en UPNA (hibrido vs 2D vs PnP corregido)
#   - MAE global
#   - salidas simuladas por segmento de la sesion de saturacion
#   - salto maximo entre frames consecutivos de la sesion (criterio de continuidad)
#
# Criterios de aceptacion (escritos ANTES de medir; formalizados en PRUEBAS.md
# seccion 27; resultados de la primera pasada ahi mismos):
#   C1 centro  (|binGT| <= 15):       MAE hibrido <= MAE 2D + 0.10
#   C2 medio   (20 <= |binGT| <= 25): MAE hibrido <= MAE 2D + 0.50
#   C3 extremo (|binGT| >= 30):       MAE hibrido <= 10.0 Y <= MAE 2D - 8.0
#                                     (MAL CALIBRADO en el bin -30: alli el MAE de
#                                     2D es ~10, asi que «2D - 8» es irreal; ver §27)
#   C4 global:                        MAE hibrido <= MAE 2D + 0.10
#   C5 sesion QUIETO:                 |media salida| <= 5 grados
#   C6 sesion EXTNEG 43-49s:          media salida <= -30 grados (magnitud >= 30)
#   C7 salto:  max|delta salida| entre frames consecutivos <= max|delta yaw2d| + 2
# Caveat (§22/§27): la sesion de saturacion NO es referencia (PnP inestable), asi
# que C5-C7 sobre ella son indicativos; el criterio definitivo es la seccion 23.
#
# Uso: powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/Analyze-ViaB-Triggers.ps1

param(
    [string]$FullCsv = 'multi_eval_upna_full.csv',
    [string]$SerieCsv = 'docs/mediciones/saturacion_yaw_serie.csv'
)

$ErrorActionPreference = 'Stop'
$inv = [System.Globalization.CultureInfo]::InvariantCulture

function SmoothStep([double]$x, [double]$a, [double]$b) {
    if ($x -le $a) { return 0.0 }
    if ($x -ge $b) { return 1.0 }
    $t = ($x - $a) / ($b - $a)
    return $t * $t * (3.0 - 2.0 * $t)
}

$variants = @(
    @{ N = 'Mag 20/35'; T = 'M'; C0 = 20.0; C1 = 35.0 },
    @{ N = 'Mag 25/40'; T = 'M'; C0 = 25.0; C1 = 40.0 },
    @{ N = 'Mag 28/42'; T = 'M'; C0 = 28.0; C1 = 42.0 },
    @{ N = 'Dis 20/35'; T = 'D'; C0 = 20.0; C1 = 35.0 },
    @{ N = 'Dis 15/28'; T = 'D'; C0 = 15.0; C1 = 28.0 },
    @{ N = 'Dis 12/25'; T = 'D'; C0 = 12.0; C1 = 25.0 },
    @{ N = 'Dis 10/22'; T = 'D'; C0 = 10.0; C1 = 22.0 },
    @{ N = 'Dis  8/18'; T = 'D'; C0 = 8.0;  C1 = 18.0 }
)
$NV = $variants.Count

# --- Paso 1: nudos pnp->gt por bin de GT (n>=50), misma regla que Analyze-ViaB
$byBin = @{}
foreach ($line in (Get-Content $FullCsv)) {
    if ($line.StartsWith('#')) { continue }
    $f = $line.Split(',')
    if ($f.Length -lt 18) { continue }
    if ($f[2] -ne '1' -or $f[3] -ne '1') { continue }
    $gt = [double]::Parse($f[7], $inv)
    $pnp = [double]::Parse($f[13], $inv)
    $b = [int]([math]::Floor($gt / 5) * 5)
    if (-not $byBin.ContainsKey($b)) { $byBin[$b] = @{ n = 0; sgt = 0.0; spnp = 0.0 } }
    $byBin[$b].n++; $byBin[$b].sgt += $gt; $byBin[$b].spnp += $pnp
}
$knots = @()
foreach ($b in ($byBin.Keys | Sort-Object)) {
    $d = $byBin[$b]
    if ($d.n -lt 50) { continue }
    $knots += [pscustomobject]@{ Pnp = $d.spnp / $d.n; Gt = $d.sgt / $d.n }
}
$knots = $knots | Sort-Object Pnp
Write-Host "nudos h(pnp): $($knots.Count)"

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

# --- Paso 2: MAE por bin de GT para cada disparo ( claves "bin|variante" ) ---
$bins = @{}    # bin -> @{ n; e2; ec }
$verr = @{}    # "bin|v" -> @{ e; w }
foreach ($line in (Get-Content $FullCsv)) {
    if ($line.StartsWith('#')) { continue }
    $f = $line.Split(',')
    if ($f.Length -lt 18) { continue }
    if ($f[2] -ne '1' -or $f[3] -ne '1') { continue }
    $gt = [double]::Parse($f[7], $inv)
    $y2 = [double]::Parse($f[4], $inv)
    $hc = CorrectPnp ([double]::Parse($f[13], $inv)) $knots
    $b = [int]([math]::Floor($gt / 5) * 5)
    if (-not $bins.ContainsKey($b)) { $bins[$b] = @{ n = 0; e2 = 0.0; ec = 0.0 } }
    $bins[$b].n++
    $bins[$b].e2 += [math]::Abs($y2 - $gt)
    $bins[$b].ec += [math]::Abs($hc - $gt)
    for ($i = 0; $i -lt $NV; $i++) {
        $v = $variants[$i]
        if ($v.T -eq 'M') { $sig = [math]::Max([math]::Abs($y2), [math]::Abs($hc)) }
        else { $sig = [math]::Abs($y2 - $hc) }
        $w = SmoothStep $sig $v.C0 $v.C1
        $out = (1.0 - $w) * $y2 + $w * $hc
        $key = "$b|$i"
        if (-not $verr.ContainsKey($key)) { $verr[$key] = @{ e = 0.0; w = 0.0 } }
        $verr[$key].e += [math]::Abs($out - $gt)
        $verr[$key].w += $w
    }
}

Write-Host "`nUPNA por bin de GT - MAE hibrido (grados):"
$hdr = '{0,5} {1,6} {2,6} {3,7}' -f 'bin', 'n', '2D', 'Pcrr'
foreach ($v in $variants) { $hdr += (' {0,9}' -f $v.N) }
Write-Host $hdr
foreach ($b in ($bins.Keys | Sort-Object)) {
    $d = $bins[$b]
    if ($d.n -lt 50) { continue }
    $row = '{0,5} {1,6} {2,6:F2} {3,7:F2}' -f $b, $d.n, ($d.e2 / $d.n), ($d.ec / $d.n)
    for ($i = 0; $i -lt $NV; $i++) {
        $row += (' {0,9:F2}' -f ($verr["$b|$i"].e / $d.n))
    }
    Write-Host $row
}
Write-Host "`nMedia de w por bin:"
foreach ($b in ($bins.Keys | Sort-Object)) {
    $d = $bins[$b]
    if ($d.n -lt 50) { continue }
    $row = '{0,5}' -f $b
    for ($i = 0; $i -lt $NV; $i++) {
        $row += (' {0,9:F2}' -f ($verr["$b|$i"].w / $d.n))
    }
    Write-Host $row
}

# --- Resumen pasa/falla por variante (C1..C4) ---
Write-Host "`nResumen UPNA (C1 centro, C2 medio, C3 extremo, C4 global):"
foreach ($i in 0..($NV - 1)) {
    $c1 = $true; $c2 = $true; $c3 = $true; $gE = 0.0; $g2 = 0.0; $gN = 0
    foreach ($b in $bins.Keys) {
        $d = $bins[$b]
        if ($d.n -lt 50) { continue }
        $m2 = $d.e2 / $d.n
        $mh = $verr["$b|$i"].e / $d.n
        $gE += $verr["$b|$i"].e; $g2 += $d.e2; $gN += $d.n
        $ab = [math]::Abs($b)
        if ($ab -le 15 -and $mh -gt $m2 + 0.10) { $c1 = $false }
        if ($ab -ge 20 -and $ab -le 25 -and $mh -gt $m2 + 0.50) { $c2 = $false }
        if ($ab -ge 30 -and ($mh -gt 10.0 -or $mh -gt $m2 - 8.0)) { $c3 = $false }
    }
    $c4 = ($gE / $gN) -le ($g2 / $gN) + 0.10
    '{0}  C1={1} C2={2} C3={3} C4={4}  MAEglobal {5:F2} vs 2D {6:F2}' -f `
        $variants[$i].N, $c1, $c2, $c3, $c4, ($gE / $gN), ($g2 / $gN)
}

# --- Paso 3: sesion de saturacion por segmento, por variante ---
$segDefs = @(
    @('QUIETO 0-9  ', 0, 9000),
    @('EXTNEG 9-17 ', 9000, 17000),
    @('EXTPOS 17-25', 17000, 25000),
    @('MEDIO 25-43 ', 25000, 43000),
    @('EXTNEG 43-49', 43500, 49500),
    @('FIN 49-60   ', 49500, 61000)
)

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
    $srows = $srows | Sort-Object Ms
    $sms0 = $srows[0].Ms

    $sacc = @{}   # "seg|v" -> @{ n; s }
    $sbase = @{}  # seg -> @{ n; sy; sc }
    foreach ($r in $srows) {
        $t = $r.Ms - $sms0
        foreach ($seg in $segDefs) {
            if ($t -lt $seg[1] -or $t -ge $seg[2]) { continue }
            $hc = CorrectPnp $r.Pnp $knots
            $bk = $seg[0]
            if (-not $sbase.ContainsKey($bk)) { $sbase[$bk] = @{ n = 0; sy = 0.0; sc = 0.0 } }
            $sbase[$bk].n++; $sbase[$bk].sy += $r.Y2; $sbase[$bk].sc += $hc
            for ($i = 0; $i -lt $NV; $i++) {
                $v = $variants[$i]
                if ($v.T -eq 'M') { $sig = [math]::Max([math]::Abs($r.Y2), [math]::Abs($hc)) }
                else { $sig = [math]::Abs($r.Y2 - $hc) }
                $w = SmoothStep $sig $v.C0 $v.C1
                $out = (1.0 - $w) * $r.Y2 + $w * $hc
                $key = "$bk|$i"
                if (-not $sacc.ContainsKey($key)) { $sacc[$key] = @{ n = 0; s = 0.0 } }
                $sacc[$key].n++; $sacc[$key].s += $out
            }
            break
        }
    }

    Write-Host "`nSesion por segmento - salida simulada (grados):"
    $hdr = '{0,-14} {1,5} {2,7} {3,7}' -f 'segmento', 'n', 'yaw2d', 'corr'
    foreach ($v in $variants) { $hdr += (' {0,9}' -f $v.N) }
    Write-Host $hdr
    foreach ($seg in $segDefs) {
        if (-not $sbase.ContainsKey($seg[0])) { continue }
        $d = $sbase[$seg[0]]
        $row = '{0,-14} {1,5} {2,7:F1} {3,7:F1}' -f $seg[0], $d.n, ($d.sy / $d.n), ($d.sc / $d.n)
        for ($i = 0; $i -lt $NV; $i++) {
            $key = "$($seg[0])|$i"
            if ($sacc.ContainsKey($key)) { $row += (' {0,9:F1}' -f ($sacc[$key].s / $sacc[$key].n)) }
            else { $row += (' {0,9}' -f '-') }
        }
        Write-Host $row
    }

    # C5/C6 sobre QUIETO y EXTNEG 43-49
    Write-Host "`nC5/C6 por variante (QUIETO |media|<=5, EXTNEG43 >=30):"
    foreach ($i in 0..($NV - 1)) {
        $qk = 'QUIETO 0-9  |' + $i
        $ek = 'EXTNEG 43-49|' + $i
        $qm = 0.0; $em = 0.0
        if ($sacc.ContainsKey($qk)) { $qm = [math]::Abs($sacc[$qk].s / $sacc[$qk].n) }
        if ($sacc.ContainsKey($ek)) { $em = $sacc[$ek].s / $sacc[$ek].n }
        '{0}  QUIETO |med|={1:F1} ({2})  EXTNEG43 med={3:F1} ({4})' -f `
            $variants[$i].N, $qm, ($qm -le 5.0), $em, ($em -le -30.0)
    }

    # C7: salto maximo entre frames consecutivos
    Write-Host "`nC7 salto maximo entre frames consecutivos (grados/frame):"
    $maxD2 = 0.0
    $maxDv = @()
    for ($i = 0; $i -lt $NV; $i++) { $maxDv += 0.0 }
    $prevY2 = $srows[0].Y2
    $prevOut = @()
    for ($i = 0; $i -lt $NV; $i++) { $prevOut += $srows[0].Y2 }
    for ($r = 1; $r -lt $srows.Count; $r++) {
        $cur = $srows[$r]
        $hc = CorrectPnp $cur.Pnp $knots
        $d2 = [math]::Abs($cur.Y2 - $prevY2)
        if ($d2 -gt $maxD2) { $maxD2 = $d2 }
        for ($i = 0; $i -lt $NV; $i++) {
            $v = $variants[$i]
            if ($v.T -eq 'M') { $sig = [math]::Max([math]::Abs($cur.Y2), [math]::Abs($hc)) }
            else { $sig = [math]::Abs($cur.Y2 - $hc) }
            $w = SmoothStep $sig $v.C0 $v.C1
            $out = (1.0 - $w) * $cur.Y2 + $w * $hc
            $dd = [math]::Abs($out - $prevOut[$i])
            if ($dd -gt $maxDv[$i]) { $maxDv[$i] = $dd }
            $prevOut[$i] = $out
        }
        $prevY2 = $cur.Y2
    }
    'yaw2d puro: {0:F2}' -f $maxD2
    foreach ($i in 0..($NV - 1)) {
        '{0}  maxDelta={1:F2} ({2})' -f $variants[$i].N, $maxDv[$i], ($maxDv[$i] -le $maxD2 + 2.0)
    }
}