Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class G2 {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, UIntPtr e);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    public static void Key(byte vk){ keybd_event(vk,0,0,UIntPtr.Zero); keybd_event(vk,0,2,UIntPtr.Zero); System.Threading.Thread.Sleep(120); }
    public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(80); mouse_event(2,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(50); mouse_event(4,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(200); }
}
"@
$log = "$env:TEMP\zadig_list.log"
Set-Content $log "=== lista completa ==="
$p = Get-Process | Where-Object { $_.MainWindowTitle -eq 'Zadig' } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
$win = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
function FindById($id){ $c=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id); return $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$c) }
[G2]::SetForegroundWindow([IntPtr]$p.MainWindowHandle)
Start-Sleep -Milliseconds 400
$dev = FindById '1001'
$rect = $dev.Current.BoundingRectangle
[G2]::Click([int]($rect.X + $rect.Width - 12), [int]($rect.Y + $rect.Height/2))
Start-Sleep -Milliseconds 500
$seen = @{}
for ($i=0; $i -lt 80; $i++) {
    [G2]::Key(0x28)
    $name = (FindById '1001').Current.Name
    if (-not $seen.ContainsKey($name)) { $seen[$name]=1; Add-Content $log ("  '" + $name + "'") }
}
[G2]::Key(0x1B)
Add-Content $log ("total distintos: " + $seen.Count)