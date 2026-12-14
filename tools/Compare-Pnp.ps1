# Compara el PnP actual (6 puntos) con el PnP ponderado (experimental) a partir
# de un rawlog del host grabado con --alt-pnp (12 columnas).
#
#   Simtrack.KinectHost.exe --freenect --rawlog=crudo.csv --alt-pnp
#   powershell -ExecutionPolicy Bypass -File .\tools\Compare-Pnp.ps1 -Path crudo.csv
#
# Mide el ruido de alta frecuencia (sd de la 1a diferencia / sqrt2) de cada
# estimador y la diferencia media/maxima entre ellos.
param([string]$Path = 'crudo.csv')

if (-not (Test-Path $Path)) {
    Write-Host "No encuentro $Path. Genera uno con --rawlog=crudo.csv --alt-pnp" -ForegroundColor Yellow
    exit 1
}

$rows = New-Object System.Collections.Generic.List[object]

foreach ($line in [System.IO.File]::ReadAllLines((Resolve-Path $Path))) {
    $p = $line.Split(';')
    if ($p.Length -lt 12) { continue }

    try {
        $rows.Add([pscustomobject]@{
            Ms = [double]::Parse($p[0], [System.Globalization.CultureInfo]::InvariantCulture)
            Yaw2D = [double]::Parse($p[1], [System.Globalization.CultureInfo]::InvariantCulture)
            Pitch = [double]::Parse($p[2], [System.Globalization.CultureInfo]::InvariantCulture)
            Roll  = [double]::Parse($p[3], [System.Globalization.CultureInfo]::InvariantCulture)
            PnpYaw = [double]::Parse($p[6], [System.Globalization.CultureInfo]::InvariantCulture)
            AltYaw = [double]::Parse($p[7], [System.Globalization.CultureInfo]::InvariantCulture)
            AltPitch = [double]::Parse($p[8], [System.Globalization.CultureInfo]::InvariantCulture)
            AltRoll = [double]::Parse($p[9], [System.Globalization.CultureInfo]::InvariantCulture)
            Err = [double]::Parse($p[10], [System.Globalization.CultureInfo]::InvariantCulture)
            AltErr = [double]::Parse($p[11], [System.Globalization.CultureInfo]::InvariantCulture)
        })
    } catch { }
}

Write-Host "Muestras: $($rows.Count)" -ForegroundColor Cyan
if ($rows.Count -lt 10) {
    Write-Host 'Muy pocas muestras (¿rawlog sin --alt-pnp?)' -ForegroundColor Yellow
    exit 1
}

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

function PairStats([scriptblock]$a, [scriptblock]$b) {
    $diff = New-Object System.Collections.Generic.List[double]
    $errsA = New-Object System.Collections.Generic.List[double]
    $errsB = New-Object System.Collections.Generic.List[double]

    foreach ($r in $rows) {
        $diff.Add([Math]::Abs((& $a $r) - (& $b $r)))
        $errsA.Add((& $a $r))
        $errsB.Add((& $b $r))
    }

    $max = ($diff | Measure-Object -Maximum).Maximum
    $mean = ($diff | Measure-Object -Average).Average
    return @($mean, $max)
}

function Line([string]$name, [scriptblock]$cur, [scriptblock]$alt) {
    $curNoise = Noise $cur
    $altNoise = Noise $alt
    $d = PairStats $cur $alt
    Write-Host ("  {0,-22} actual {1,6:F2}  alt {2,6:F2}  |dif| media {3,6:F2}  max {4,7:F2}" -f $name, $curNoise, $altNoise, $d[0], $d[1])
}

Write-Host 'Ruido de alta frecuencia (grados) y diferencia entre estimadores:' -ForegroundColor Cyan
Line 'yaw 2D vs PnP'   { param($r) $r.Yaw2D }  { param($r) $r.PnpYaw }
Line 'yaw PnP vs alt'  { param($r) $r.PnpYaw } { param($r) $r.AltYaw }
Line 'pitch actual/alt' { param($r) $r.Pitch } { param($r) $r.AltPitch }
Line 'roll actual/alt'  { param($r) $r.Roll }  { param($r) $r.AltRoll }

$errMean = ($rows | ForEach-Object { $_.Err } | Measure-Object -Average).Average
$altErrMean = ($rows | ForEach-Object { $_.AltErr } | Measure-Object -Average).Average
Write-Host ("Errores de reproyeccion: actual medio {0:F2} px, alt medio {1:F2} px" -f $errMean, $altErrMean)
