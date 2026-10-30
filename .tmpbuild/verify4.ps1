$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName Microsoft.VisualBasic
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;using System.Runtime.InteropServices;
public class U4 {
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
}
"@
[void][U4]::SetProcessDpiAwarenessContext([IntPtr](-4))
$exe = 'C:\llm-launcher\LlmLauncher\bin\Debug\net10.0-windows\LlmLauncher.exe'
Start-Process -FilePath $exe -RedirectStandardOutput 'C:\llm-launcher\.tmpbuild\app.out' -RedirectStandardError 'C:\llm-launcher\.tmpbuild\app.err'
Start-Sleep -Seconds 6
$p = Get-Process LlmLauncher | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$h = $p.MainWindowHandle
function Shot([IntPtr]$hw, [string]$out) {
  $r = New-Object U4+RECT
  [void][U4]::GetWindowRect($hw, [ref]$r)
  $bmp = New-Object System.Drawing.Bitmap(($r.R - $r.L), ($r.B - $r.T))
  $g = [System.Drawing.Graphics]::FromImage($bmp); $hdc = $g.GetHdc()
  [void][U4]::PrintWindow($hw, $hdc, 2)
  $g.ReleaseHdc($hdc); $g.Dispose(); $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}
Shot $h 'C:\llm-launcher\.tmpbuild\shot4.png'
# 打开监控窗
$root = [System.Windows.Automation.AutomationElement]::FromHandle($h)
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, '监控')
$btn = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
if ($btn -eq $null) { 'MONITOR_BUTTON_NOT_FOUND' } else {
  $btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
  Start-Sleep -Seconds 4
  $wd = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
  $wins = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $wd)
  "windows=$($wins.Count)"
  foreach ($w in $wins) { "win=[$($w.Current.Name)] hwnd=$($w.Current.NativeWindowHandle)" }
  $mon = $null
  foreach ($w in $wins) { if ($w.Current.Name -like '性能监控*') { $mon = $w } }
  if ($mon -eq $null) { 'MONITOR_WINDOW_NOT_FOUND' } else {
    $monH = [IntPtr]$mon.Current.NativeWindowHandle
    Shoot $monH 'C:\llm-launcher\.tmpbuild\shot_mon.png'
    $all = $mon.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    "elements=$($all.Count)"
    foreach ($el in $all) {
      $n = $el.Current.Name
      if ($n -ne $null -and $n.Trim() -ne '') { "  [$($el.Current.ControlType.ProgrammaticName.Split('.')[-1])] $n" }
    }
  }
}
