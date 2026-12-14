# Prueba de sesion larga (4.8): arranca la app, muestrea memoria/handles/CPU de
# Simtrack.App y Simtrack.KinectHost, detecta reinicios del host (cambio de PID)
# y anota el tamano de kinect.log, latency.log y poses.csv. Al terminar resume.
#
#   powershell -ExecutionPolicy Bypass -File .\tools\Test-Soak.ps1 -Minutes 15
#   powershell -ExecutionPolicy Bypass -File .\tools\Test-Soak.ps1 -Minutes 30 -Exe "C:\...\Simtrack.App.exe" -Out soak.csv -LeaveRunning
#
# Por defecto usa ..\..\_publish\Simtrack.App.exe y para la app al acabar.
param(
    [double]$Minutes = 15,
    [int]$IntervalSec = 15,
    [string]$Exe = "",
    [string]$Out = "soak.csv",
    [switch]$LeaveRunning
)

if (-not $Exe) {
    $Exe = Join-Path (Split-Path $PSScriptRoot -Parent) '..\_publish\Simtrack.App.exe'
}

if (-not (Test-Path $Exe)) {
    Write-Host "No encuentro $Exe (usa -Exe)" -ForegroundColor Yellow
    exit 1
}

$Exe = (Resolve-Path $Exe).Path
$dir = Split-Path $Exe -Parent
$logDir = ''

# Los registros pueden estar junto al exe (modo portable) o en LocalAppData.
if (Test-Path (Join-Path $dir 'kinect.log')) {
    $logDir = $dir
} else {
    $candidate = Join-Path $env:LOCALAPPDATA 'Simtrack'
    if (Test-Path (Join-Path $candidate 'kinect.log')) { $logDir = $candidate }
}

function Get-FileKb([string]$name) {
    if (-not $logDir) { return 0 }
    $p = Join-Path $logDir $name
    if (Test-Path $p) { return [int]((Get-Item $p).Length / 1024) }
    return 0
}

Get-Process -Name Simtrack.App, Simtrack.KinectHost -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $Exe
$psi.UseShellExecute = $false
$psi.CreateNoWindow = $true
$psi.EnvironmentVariables['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = (Join-Path (Split-Path $Exe -Parent) '.bundle')
[System.Diagnostics.Process]::Start($psi) | Out-Null
Start-Sleep -Seconds 6

$rows = New-Object System.Collections.Generic.List[object]
$start = Get-Date
$end = $start.AddMinutes($Minutes)
$lastHostPid = 0
$restarts = 0
$lastReport = $start

Write-Host ("Soak: {0} durante {1} min, cada {2} s; logs en {3}" -f $Exe, $Minutes, $IntervalSec, $(if ($logDir) { $logDir } else { '(no encontrados)' })) -ForegroundColor Cyan

while ((Get-Date) -lt $end) {
    $now = Get-Date
    $app = Get-Process -Name Simtrack.App -ErrorAction SilentlyContinue | Select-Object -First 1
    $hostProc = Get-Process -Name Simtrack.KinectHost -ErrorAction SilentlyContinue | Select-Object -First 1

    if (-not $app) {
        Write-Host ("App cerrada a los {0:F1} min; fin del soak." -f ($now - $start).TotalMinutes) -ForegroundColor Yellow
        break
    }

    $hostPid = if ($hostProc) { $hostProc.Id } else { 0 }
    if ($hostPid -ne $lastHostPid -and $lastHostPid -ne 0) { $restarts++ }
    $lastHostPid = $hostPid

    $row = [pscustomobject]@{
        Time = $now.ToString('HH:mm:ss')
        Min = [Math]::Round(($now - $start).TotalMinutes, 1)
        AppPid = $app.Id
        AppWS = [Math]::Round($app.WorkingSet64 / 1MB, 1)
        AppPvt = [Math]::Round($app.PrivateMemorySize64 / 1MB, 1)
        AppHandles = $app.HandleCount
        AppCpu = [Math]::Round($app.TotalProcessorTime.TotalSeconds, 1)
        HostPid = $hostPid
        HostWS = if ($hostProc) { [Math]::Round($hostProc.WorkingSet64 / 1MB, 1) } else { 0 }
        HostPvt = if ($hostProc) { [Math]::Round($hostProc.PrivateMemorySize64 / 1MB, 1) } else { 0 }
        HostHandles = if ($hostProc) { $hostProc.HandleCount } else { 0 }
        HostCpu = if ($hostProc) { [Math]::Round($hostProc.TotalProcessorTime.TotalSeconds, 1) } else { 0 }
        HostRestarts = $restarts
        KinectKb = Get-FileKb 'kinect.log'
        KinectOld = [bool](Test-Path (Join-Path $logDir 'kinect.log.old'))
        LatencyKb = Get-FileKb 'latency.log'
        LatencyOld = [bool](Test-Path (Join-Path $logDir 'latency.log.old'))
        PosesKb = Get-FileKb 'poses.csv'
        PosesOld = [bool](Test-Path (Join-Path $logDir 'poses.csv.old'))
    }

    $rows.Add($row)
    $rows | Export-Csv -Path $Out -NoTypeInformation -Encoding UTF8

    if (($now - $lastReport).TotalSeconds -ge 60) {
        $lastReport = $now
        Write-Host ("{0} min: app {1} MB/{2} handles  host {3} MB/{4} handles  reinicios {5}  poses.csv {6} KB" -f `
            $row.Min, $row.AppWS, $row.AppHandles, $row.HostWS, $row.HostHandles, $row.HostRestarts, $row.PosesKb)
    }

    Start-Sleep -Seconds $IntervalSec
}

if ($rows.Count -gt 0) {
    $first = $rows[0]
    $last = $rows[$rows.Count - 1]
    Write-Host ''
    Write-Host '--- Resumen ---' -ForegroundColor Cyan
    Write-Host ("Duracion: {0:F1} min, {1} muestras" -f $last.Min, $rows.Count)
    Write-Host ("App:  WS {0} -> {1} MB (+{2})  privada {3} -> {4} MB  handles {5} -> {6}  CPU {7} s" -f `
        $first.AppWS, $last.AppWS, [Math]::Round($last.AppWS - $first.AppWS, 1), $first.AppPvt, $last.AppPvt, $first.AppHandles, $last.AppHandles, $last.AppCpu)
    Write-Host ("Host: WS {0} -> {1} MB  privada {2} -> {3} MB  handles {4} -> {5}  CPU {6} s  reinicios {7}" -f `
        $first.HostWS, $last.HostWS, $first.HostPvt, $last.HostPvt, $first.HostHandles, $last.HostHandles, $last.HostCpu, $restarts)
    Write-Host ("Logs: kinect {0} KB (rotado {1}), latency {2} KB (rotado {3}), poses {4} KB (rotado {5})" -f `
        $last.KinectKb, $last.KinectOld, $last.LatencyKb, $last.LatencyOld, $last.PosesKb, $last.PosesOld)
    Write-Host ("CSV: {0}" -f (Resolve-Path $Out -ErrorAction SilentlyContinue))
}

if (-not $LeaveRunning) {
    Get-Process -Name Simtrack.App, Simtrack.KinectHost -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}
