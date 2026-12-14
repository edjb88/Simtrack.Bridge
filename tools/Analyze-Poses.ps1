# Analiza poses.csv (LogCsv) y saca metricas de calidad: tasa, temblor (sd y
# saltos por muestra) y latencia. No necesita el Kinect ni la app en marcha.
#
#   powershell -ExecutionPolicy Bypass -File .\tools\Analyze-Poses.ps1 [-Path poses.csv]
#
param(
    [string]$Path = ''
)

$ErrorActionPreference = 'Stop'

if (-not $Path) {
    $candidates = @(
        (Join-Path $PSScriptRoot 'poses.csv'),
        (Join-Path $env:LOCALAPPDATA 'Simtrack\poses.csv')
    ) | Where-Object { Test-Path $_ }

    if (-not $candidates) {
        Write-Host 'No encuentro poses.csv. Activa "LogCsv": true y usa la app un rato, o pasa -Path.' -ForegroundColor Yellow
        exit 1
    }

    $Path = $candidates | Select-Object -First 1
}

# Compartido: el CSV puede estar abierto por la app mientras escribe.
$fs = [System.IO.FileStream]::new($Path, 'Open', 'Read', 'ReadWrite')
$sr = [System.IO.StreamReader]::new($fs)
$text = $sr.ReadToEnd()
$sr.Close(); $fs.Close()
$lines = $text -split "`r?`n" | Where-Object { $_ -ne '' }
if ($lines.Length -lt 2) {
    Write-Host "Sin filas en $Path"
    exit 1
}

$groups = @{}

for ($i = 1; $i -lt $lines.Length; $i++) {
    $parts = $lines[$i].Split(';')
    if ($parts.Length -lt 9) { continue }

    if (-not $groups.ContainsKey($parts[2])) {
        $groups[$parts[2]] = [System.Collections.Generic.List[object]]::new()
    }

    $groups[$parts[2]].Add($parts)
}

foreach ($name in $groups.Keys) {
    $g = $groups[$name]
    $n = $g.Count
    if ($n -lt 2) { continue }

    $t0 = [long]$g[0][1]
    $t1 = [long]$g[$n - 1][1]
    $dur = ($t1 - $t0) / 1000.0
    $rate = if ($dur -gt 0) { $n / $dur } else { 0 }

    Write-Host ''
    Write-Host ("=== {0}: {1} muestras, {2:N1} s, {3:N1} Hz ===" -f $name, $n, $dur, $rate) -ForegroundColor Cyan

    $fields = @(
        @{ Name = 'X (cm)';     Index = 3 },
        @{ Name = 'Y (cm)';     Index = 4 },
        @{ Name = 'Z (cm)';     Index = 5 },
        @{ Name = 'Yaw (deg)';  Index = 6 },
        @{ Name = 'Pitch (deg)'; Index = 7 },
        @{ Name = 'Roll (deg)'; Index = 8 }
    )

    foreach ($f in $fields) {
        $sum = 0.0; $sum2 = 0.0
        $prev = 0.0
        $maxStep = 0.0
        $steps = [System.Collections.Generic.List[double]]::new()
        $first = $true

        foreach ($row in $g) {
            $v = [double]::Parse($row[$f.Index], [System.Globalization.CultureInfo]::InvariantCulture)
            $sum += $v
            $sum2 += $v * $v

            if (-not $first) {
                $d = [Math]::Abs($v - $prev)
                $steps.Add($d)
                if ($d -gt $maxStep) { $maxStep = $d }
            }

            $prev = $v
            $first = $false
        }

        $mean = $sum / $n
        $sd = [Math]::Sqrt([Math]::Max(0.0, $sum2 / $n - $mean * $mean))

        $steps.Sort()
        $p95 = if ($steps.Count -gt 0) { $steps[[Math]::Min($steps.Count - 1, [int]($steps.Count * 0.95))] } else { 0.0 }

        Write-Host ("  {0,-12} media {1,8:F2}  sd {2,7:F2}  salto p95 {3,7:F2}  max {4,7:F2}" -f $f.Name, $mean, $sd, $p95, $maxStep)
    }

    if ($g[0].Length -gt 9) {
        $sum = 0.0
        $count = 0
        $lat = [System.Collections.Generic.List[double]]::new()

        foreach ($row in $g) {
            if ($row.Length -le 9 -or [string]::IsNullOrWhiteSpace($row[9])) { continue }
            $v = [double]::Parse($row[9], [System.Globalization.CultureInfo]::InvariantCulture)
            $sum += $v
            $lat.Add($v)
            $count++
        }

        if ($count -gt 0) {
            $lat.Sort()
            Write-Host ("  latencia     media {0:F1} ms  p95 {1:F1} ms  max {2:F1} ms" -f ($sum / $count), $lat[[Math]::Min($lat.Count - 1, [int]($lat.Count * 0.95))], $lat[$lat.Count - 1])
        }
    }
}

Write-Host ''
Write-Host 'Lectura: sd = temblor con la cabeza quieta (objetivo < 0,3 grados); salto p95 = cambios bruscos entre muestras (giros falsos si es grande).' -ForegroundColor Gray
