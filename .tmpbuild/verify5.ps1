$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;using System.Collections.Generic;using System.Runtime.InteropServices;using System.Text;
public class U5 {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  public static List<string> List(uint want) {
    var res = new List<string>();
    EnumWindows((h, l) => {
      uint pid; GetWindowThreadProcessId(h, out pid);
      if (pid == want) {
        var sb = new StringBuilder(256); GetWindowTextW(h, sb, 256);
        res.Add(h.ToInt64() + "|visible=" + IsWindowVisible(h) + "|" + sb.ToString());
      }
      return true;
    }, IntPtr.Zero);
    return res;
  }
}
"@
[void][U5]::SetProcessDpiAwarenessContext([IntPtr](-4))
$exe = 'C:\llm-launcher\LlmLauncher\bin\Debug\net10.0-windows\LlmLauncher.exe'
Start-Process -FilePath $exe -RedirectStandardOutput 'C:\llm-launcher\.tmpbuild\app.out' -RedirectStandardError 'C:\llm-launcher\.tmpbuild\app.err'
Start-Sleep -Seconds 6
$p = Get-Process LlmLauncher | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$h = $p.MainWindowHandle
'--- before ---'
[U5]::List([uint32]$p.Id) | ForEach-Object { $_ }
$root = [System.Windows.Automation.AutomationElement]::FromHandle($h)
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, '监控')
$btn = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
"btn=$($btn.Current.Name) type=$($btn.Current.ControlType.ProgrammaticName) enabled=$($btn.Current.IsEnabled)"
$btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
Start-Sleep -Seconds 5
'--- after ---'
$wins = [U5]::List([uint32]$p.Id)
$wins | ForEach-Object { $_ }
$mon = $wins | Where-Object { $_ -like '*性能监控*' } | Select-Object -First 1
if ($mon) {
  $monH = [IntPtr][int64]($mon.Split('|')[0])
  $r = New-Object U5+RECT
  [void][U5]::GetWindowRect($monH, [ref]$r)
  "mon rect=$($r.R - $r.L)x$($r.B - $r.T) at $($r.L),$($r.T)"
  $bmp = New-Object System.Drawing.Bitmap(($r.R - $r.L), ($r.B - $r.T))
  $g = [System.Drawing.Graphics]::FromImage($bmp); $hdc = $g.GetHdc()
  [void][U5]::PrintWindow($monH, $hdc, 2)
  $g.ReleaseHdc($hdc); $g.Dispose()
  $bmp.Save('C:\llm-launcher\.tmpbuild\shot_mon.png', [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
  'saved shot_mon.png'
}
$err = Get-Content 'C:\llm-launcher\.tmpbuild\app.err' -Tail 10
if ($err) { "ERR: $err" }
