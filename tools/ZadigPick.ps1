Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Mouse2 {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    public const uint LEFTDOWN = 0x02;
    public const uint LEFTUP = 0x04;
    public static void Click(int x, int y) {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(120);
        mouse_event(LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(60);
        mouse_event(LEFTUP, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(250);
    }
    public static void Key(byte vk) {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 2, UIntPtr.Zero);
        System.Threading.Thread.Sleep(180);
    }
}
"@

$log = "$env:TEMP\zadig_pick.log"
Set-Content -Path $log -Value "=== seleccion de dispositivo ==="

$p = Get-Process | Where-Object { $_.MainWindowTitle -eq 'Zadig' } | Select-Object -First 1
if (-not $p) { Add-Content $log "Zadig no encontrado"; exit 1 }

$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
$win = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
if (-not $win) { Add-Content $log "ventana no accesible"; exit 1 }

function Find-ById($id) {
    $c = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
}

$device = Find-ById '1001'
$rect = $device.Current.BoundingRectangle
Add-Content $log ("inicial: '" + $device.Current.Name + "'")

[Mouse2]::Click([int]($rect.X + 60), [int]($rect.Y + $rect.Height / 2))
Start-Sleep -Milliseconds 500

$found = $false

for ($i = 0; $i -lt 80; $i++) {
    [Mouse2]::Key(0x28)   # Down
    Start-Sleep -Milliseconds 120

    $name = (Find-ById '1001').Current.Name
    Add-Content $log ("paso " + $i + ": '" + $name + "'")

    if ($name -match 'Kinect|Xbox|NUI') {
        $found = $true
        break
    }
}

if ($found) {
    [Mouse2]::Key(0x0D)   # Enter
    Start-Sleep -Milliseconds 400
    Add-Content $log ("SELECCIONADO: '" + (Find-ById '1001').Current.Name + "'")
} else {
    [Mouse2]::Key(0x1B)
    Add-Content $log "NO encontrado el Kinect en la lista"
}
