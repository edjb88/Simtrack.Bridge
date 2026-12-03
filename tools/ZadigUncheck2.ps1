Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class G7 {
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
  [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint dx,uint dy,uint d,UIntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  public static void Key(byte vk){ keybd_event(vk,0,0,UIntPtr.Zero); keybd_event(vk,0,2,UIntPtr.Zero); System.Threading.Thread.Sleep(180); }
  public static void Alt(byte vk){ keybd_event(0x12,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(120); Key(vk); keybd_event(0x12,0,2,UIntPtr.Zero); }
  public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(150); mouse_event(2,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); mouse_event(4,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(400); }
  public static void Focus(IntPtr h){
    ShowWindow(h, 9);
    uint pid; uint tid = GetWindowThreadProcessId(h, out pid);
    uint cur = GetCurrentThreadId();
    AttachThreadInput(cur, tid, true);
    SetForegroundWindow(h);
    AttachThreadInput(cur, tid, false);
    System.Threading.Thread.Sleep(600);
  }
}
"@
$p = Get-Process | Where-Object { $_.MainWindowTitle -eq 'Zadig' } | Select-Object -First 1
$h = [IntPtr]$p.MainWindowHandle
[G7]::Focus($h)
Start-Sleep -Milliseconds 500
[G7]::Alt(0x4F)
Start-Sleep -Milliseconds 800
$bmp = New-Object System.Drawing.Bitmap(1280,800)
$g=[System.Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen(0,0,0,0,$bmp.Size)
$bmp.Save('C:\Users\Eduu\Documents\deepseek-harness\default-workspace\zadig_menu2.png',[System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
[G7]::Click(750,552)
Start-Sleep -Milliseconds 400
[G7]::Key(0x1B)
Start-Sleep -Milliseconds 400
$bmp2 = New-Object System.Drawing.Bitmap(1280,800)
$g2=[System.Drawing.Graphics]::FromImage($bmp2); $g2.CopyFromScreen(0,0,0,0,$bmp2.Size)
$bmp2.Save('C:\Users\Eduu\Documents\deepseek-harness\default-workspace\zadig_after2.png',[System.Drawing.Imaging.ImageFormat]::Png)
$g2.Dispose(); $bmp2.Dispose()