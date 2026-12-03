Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class G5 {
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  public static void Key(byte vk){ keybd_event(vk,0,0,UIntPtr.Zero); keybd_event(vk,0,2,UIntPtr.Zero); System.Threading.Thread.Sleep(150); }
  public static void Alt(byte vk){ keybd_event(0x12,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(100); Key(vk); keybd_event(0x12,0,2,UIntPtr.Zero); }
}
"@
$p = Get-Process | Where-Object { $_.MainWindowTitle -eq 'Zadig' } | Select-Object -First 1
[G5]::SetForegroundWindow([IntPtr]$p.MainWindowHandle)
Start-Sleep -Milliseconds 600
[G5]::Alt(0x4F)
Start-Sleep -Milliseconds 700
$bmp = New-Object System.Drawing.Bitmap(1280,800)
$g=[System.Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen(0,0,0,0,$bmp.Size)
$bmp.Save('C:\Users\Eduu\Documents\deepseek-harness\default-workspace\zadig_menu_open.png',[System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
[G5]::Key(0x1B)