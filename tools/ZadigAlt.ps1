Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Gui {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, UIntPtr e);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    public static void Key(byte vk) { keybd_event(vk,0,0,UIntPtr.Zero); keybd_event(vk,0,2,UIntPtr.Zero); System.Threading.Thread.Sleep(150); }
    public static void Alt(byte vk) { keybd_event(0x12,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); Key(vk); keybd_event(0x12,0,2,UIntPtr.Zero); System.Threading.Thread.Sleep(300); }
    public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(100); mouse_event(2,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(60); mouse_event(4,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(250); }
}
"@

$log = "$env:TEMP\zadig_alt.log"
Set-Content $log "=== alt menu + combo ==="

$p = Get-Process | Where-Object { $_.MainWindowTitle -eq 'Zadig' } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
$win = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
if (-not $win) { Add-Content $log "no win"; exit 1 }

function FindById($id) {
    $c = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
}

[Gui]::SetForegroundWindow([IntPtr]$p.MainWindowHandle)
Start-Sleep -Milliseconds 500

# Alt+O -> primer elemento del menu (List All Devices) -> Enter
[Gui]::Alt(0x4F)
[Gui]::Key(0x28)
[Gui]::Key(0x0D)
Start-Sleep -Milliseconds 500

$device = FindById '1001'
$rect = $device.Current.BoundingRectangle
Add-Content $log ("nombre tras menu: '" + $device.Current.Name + "'")

# clic en la flecha derecha del desplegable
[Gui]::Click([int]($rect.X + $rect.Width - 12), [int]($rect.Y + $rect.Height / 2))
Start-Sleep -Milliseconds 600

for ($i = 0; $i -lt 40; $i++) {
    [Gui]::Key(0x28)
    $name = (FindById '1001').Current.Name
    Add-Content $log ("  " + $i + ": '" + $name + "'")
    if ($name -match 'Kinect|Xbox|NUI') { break }
}

Add-Content $log ("final: '" + (FindById '1001').Current.Name + "'")
[Gui]::Key(0x1B)
