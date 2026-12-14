# Diagnóstico de Simtrack Bridge (Kinect + puente TrackIR/NPClient)
#
# EJECUTAR COMO ADMINISTRADOR. Al terminar deja el resultado en
# "diagnostico.txt", en esta misma carpeta.

#Requires -RunAsAdministrator

$ErrorActionPreference = 'Continue'

$logPath = Join-Path $PSScriptRoot 'diagnostico.txt'

try {
    Start-Transcript -Path $logPath -Force | Out-Null
}
catch {
    Write-Host "No se pudo crear $logPath" -ForegroundColor Yellow
}

function Write-Section($text) {
    Write-Host ''
    Write-Host "=== $text ===" -ForegroundColor Cyan
}

Write-Section '1. Procesos de Simtrack'

Get-Process -Name 'Simtrack.App', 'Simtrack.KinectHost' -ErrorAction SilentlyContinue |
    Select-Object ProcessName, Id, StartTime, MainWindowTitle | Format-Table -AutoSize

Write-Section '2. Puertos UDP en uso (4246 Kinect, 4247 externo, 4248 motor)'

Get-NetUDPEndpoint -ErrorAction SilentlyContinue |
    Where-Object { $_.LocalPort -in 4246, 4247, 4248 } |
    Select-Object LocalAddress, LocalPort, OwningProcess | Format-Table -AutoSize

Write-Section '3. Registro TrackIR / NPClient (lo que buscan los juegos)'

foreach ($key in @(
    'HKLM:\SOFTWARE\NaturalPoint\NATURALPOINT\NPClient Location',
    'HKLM:\SOFTWARE\WOW6432Node\NaturalPoint\NATURALPOINT\NPClient Location',
    'HKCU:\Software\NaturalPoint\NATURALPOINT\NPClient Location')) {

    $path = (Get-ItemProperty -Path $key -ErrorAction SilentlyContinue).Path

    if ($path) {
        $dll64 = Test-Path (Join-Path $path 'NPClient64.dll')
        $dll32 = Test-Path (Join-Path $path 'NPClient.dll')
        Write-Host "$key -> $path  (64 bits: $dll64 · 32 bits: $dll32)"
    }
    else {
        Write-Host "$key -> (no existe)" -ForegroundColor Yellow
    }
}

Write-Section '4. Reglas de firewall de Simtrack'

Get-NetFirewallRule -ErrorAction SilentlyContinue |
    Where-Object { $_.DisplayName -like 'Simtrack Bridge*' } |
    Select-Object DisplayName, Enabled, Direction, Action, Profile | Format-Table -AutoSize

Write-Section '5. Últimas líneas del log del Kinect'

$candidates = @(
    (Join-Path $PSScriptRoot 'kinect.log'),
    (Join-Path $env:LOCALAPPDATA 'Simtrack\kinect.log'),
    (Join-Path (Split-Path $PSScriptRoot -Parent) 'kinect.log')
) | Where-Object { Test-Path $_ }

if ($candidates) {
    foreach ($log in $candidates) {
        Write-Host "--- $log"
        Get-Content $log -Tail 8 -ErrorAction SilentlyContinue
    }
}
else {
    Write-Host 'No se encontró kinect.log.' -ForegroundColor Yellow
}

Write-Section '6. Resumen'

Write-Host 'Si "KINECT" no aparece en la app:'
Write-Host '  - Comprueba que el Kinect tiene el driver libusbK (Zadig) en "Xbox NUI Camera".'
Write-Host '  - Prueba un puerto USB 2.0 y que el sensor tenga corriente.'
Write-Host '  - La app debe arrancarse ANTES que el juego.'
Write-Host 'Si el Kinect funciona pero el juego no te detecta:'
Write-Host '  - Pulsa INSTALAR TRACKIR en la app (o ejecuta el instalador).'
Write-Host '  - Comprueba que las rutas del punto 3 apuntan a la carpeta TrackIR con las dos DLL.'

try { Stop-Transcript | Out-Null } catch { }
