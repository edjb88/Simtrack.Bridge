# Estima el ruido de alta frecuencia de la pose cruda del host.
# Uso:
#   .\Simtrack.KinectHost.exe --freenect --rawlog=crudo.csv
#   powershell -ExecutionPolicy Bypass -File .\tools\RawNoise.ps1 -Path crudo.csv
#
param([string]$Path = 'crudo.csv')

if (-not (Test-Path $Path)) {
    Write-Host "No encuentro $Path. Genera uno con: Simtrack.KinectHost.exe --freenect --rawlog=crudo.csv" -ForegroundColor Yellow
    exit 1
}

$lines = [System.IO.File]::ReadAllLines((Resolve-Path $Path))
$rows = New-Object System.Collections.Generic.List[object]

foreach ($line in $lines) {
    $p = $line.Split(';')
    if ($p.Length -lt 4) { continue }
    try {
        $rows.Add([pscustomobject]@{
            Ms = [double]::Parse($p[0], [System.Globalization.CultureInfo]::InvariantCulture)
            Y = [double]::Parse($p[1], [System.Globalization.CultureInfo]::InvariantCulture)
            P = [double]::Parse($p[2], [System.Globalization.CultureInfo]::InvariantCulture)
            R = [double]::Parse($p[3], [System.Globalization.CultureInfo]::InvariantCulture)
        })
    } catch { }
}

Write-Host "Muestras: $($rows.Count)" -ForegroundColor Cyan

function Noise([string]$name, [scriptblock]$get) {
    $d1 = New-Object System.Collections.Generic.List[double]
    $d2 = New-Object System.Collections.Generic.List[double]

    for ($i = 1; $i -lt $rows.Count; $i++) {
        $dt = ($rows[$i].Ms - $rows[$i - 1].Ms) / 1000.0
        if ($dt -gt 0.01 -and $dt -lt 0.08) { $d1.Add((& $get $rows[$i]) - (& $get $rows[$i - 1])) }
    }

    for ($i = 2; $i -lt $rows.Count; $i++) {
        $dt = ($rows[$i].Ms - $rows[$i - 2].Ms) / 1000.0
        if ($dt -gt 0.04 -and $dt -lt 0.12) { $d2.Add((& $get $rows[$i]) - 2 * (& $get $rows[$i - 1]) + (& $get $rows[$i - 2])) }
    }

    function Sd([System.Collections.Generic.List[double]]$v) {
        if ($v.Count -lt 2) { return 0.0 }
        $mean = ($v | Measure-Object -Average).Average
        $s = 0.0
        foreach ($x in $v) { $s += ($x - $mean) * ($x - $mean) }
        return [Math]::Sqrt($s / $v.Count)
    }

    $hf = (Sd $d1) / [Math]::Sqrt(2)
    $hf2 = (Sd $d2) / [Math]::Sqrt(6)
    Write-Host ("  {0,-5} ruido alta frecuencia ~ {1,5:F2} grados (1a dif), {2,5:F2} (2a dif)" -f $name, $hf, $hf2)
}

Noise 'yaw'   { param($r) $r.Y }
Noise 'pitch' { param($r) $r.P }
Noise 'roll'  { param($r) $r.R }
