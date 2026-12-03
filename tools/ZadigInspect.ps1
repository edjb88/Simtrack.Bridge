Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Mouse {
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
        System.Threading.Thread.Sleep(200);
    }
    public static void Key(byte vk) {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 2, UIntPtr.Zero);
        System.Threading.Thread.Sleep(150);
    }
}
"@

$log = "$env:TEMP\zadig_auto.log"
function Log($text) { Add-Content -Path $log -Value $text }

Log "=== inicio ==="

$p = Get-Process | Where-Object { $_.MainWindowTitle -eq 'Zadig' } | Select-Object -First 1
if (-not $p) { Log "Zadig no encontrado"; exit 1 }

$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
$win = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
if (-not $win) { Log "ventana no accesible"; exit 1 }

Log ("PID=" + $p.Id)

function Find-ById($id) {
    $c = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
}

$device = Find-ById '1001'
if (-not $device) { Log "no encuentro el selector de dispositivo"; exit 1 }

Log ("dispositivo actual: " + $device.Current.Name)
$rect = $device.Current.BoundingRectangle
Log ("rect: " + $rect.X + "," + $rect.Y + " " + $rect.Width + "x" + $rect.Height)

[Mouse]::Click([int]($rect.X + $rect.Width / 2), [int]($rect.Y + $rect.Height / 2))
Start-Sleep -Milliseconds 700

$items = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)))

Log ("items visibles: " + $items.Count)

for ($i = 0; $i -lt $items.Count; $i++) {
    Log ("  item " + $i + ": '" + $items.Item($i).Current.Name + "'")
}

if ($items.Count -eq 0) {
    # probar con Pane (Zadig usa panes para la lista)
    $panes = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Pane)))
    Log ("panes: " + $panes.Count)
    for ($i = 0; $i -lt [Math]::Min($panes.Count, 40); $i++) {
        Log ("  pane " + $i + ": '" + $panes.Item($i).Current.Name + "' id=" + $panes.Item($i).Current.AutomationId)
    }
}

[Mouse]::Key(0x1B)  # Escape
Log "=== fin ==="
