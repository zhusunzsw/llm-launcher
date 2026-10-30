$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;using System.Runtime.InteropServices;
public class U2 {
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
}
"@
[void][U2]::SetProcessDpiAwarenessContext([IntPtr](-4))
$exe = 'C:\llm-launcher\LlmLauncher\bin\Debug\net10.0-windows\LlmLauncher.exe'
Start-Process -FilePath $exe -RedirectStandardOutput 'C:\llm-launcher\.tmpbuild\app.out' -RedirectStandardError 'C:\llm-launcher\.tmpbuild\app.err'
Start-Sleep -Seconds 6
$p = Get-Process LlmLauncher | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$h = $p.MainWindowHandle
[void][U2]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 800
$root = [System.Windows.Automation.AutomationElement]::FromHandle($h)
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, '模型列表')
$el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
if ($el -eq $null) { 'CARD_STRIP_NOT_FOUND' } else {
  $el.SetFocus()
  Start-Sleep -Milliseconds 800
  "focus_set=$($el.Current.Name) hasKeyboardFocus=$($el.Current.HasKeyboardFocus)"
}
$r = New-Object U2+RECT
[void][U2]::GetWindowRect($h, [ref]$r)
"rect=$($r.R)-$($r.L)x$($r.B)-$($r.T)"
$bmp = New-Object System.Drawing.Bitmap(($r.R - $r.L), ($r.B - $r.T))
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$ok = [U2]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc); $g.Dispose()
$bmp.Save('C:\llm-launcher\.tmpbuild\shot_focus.png', [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
"printwindow=$ok foreground=$([U2]::GetForegroundWindow() -eq $h)"
