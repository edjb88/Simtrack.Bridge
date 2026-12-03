Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class G3 {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, UIntPtr e);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    public static void Key(byte vk){ keybd_event(vk,0,0,UIntPtr.Zero); keybd_event(vk,0,2,UIntPtr.Zero); System.Threading.Thread.Sleep(140); }
    public static void Alt(byte vk){ keybd_event(0x12,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); Key(vk); keybd_event(0x12,0,2,UIntPtr.Zero); System.Threading.Thread.Sleep(300); }
    public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(80); mouse_event(2,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(50); mouse_event(4,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(200); }
}
"@
$log = "$env:TEMP\zadig_toggle2.log"
Set-Content $log "=== toggling composite ==="
$p = Get-Process | Where-Object { $_.MainWindowTitle -eq 'Zadig' } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
$win = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
function FindById($id){ $c=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id); return $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$c) }
[G3]::SetForegroundWindow([IntPtr]$p.MainWindowHandle)
Start-Sleep -Milliseconds 400
[G3]::Alt(0x4F)   # Alt+O
[G3]::Key(0x28)   # down -> segundo item (Ignore Hubs or Composite Parents)
[G3]::Key(0x0D)   # enter
Start-Sleep -Milliseconds 500
$dev = FindById '1001'
$rect = $dev.Current.BoundingRectangle
[G3]::Click([int]($rect.X + $rect.Width - 12), [int]($rect.Y + $rect.Height/2))
Start-Sleep -Milliseconds 500
$seen = @{}
for ($i=0; $i -lt 120; $i++) {
    [G3]::Key(0x28)
    $name = (FindById '1001').Current.Name
    if (-not $seen.ContainsKey($name)) { $seen[$name]=1; Add-Content $log ("  '" + $name + "'") }
}
[G3]::Key(0x1B)
Add-Content $log ("total: " + $seen.Count)