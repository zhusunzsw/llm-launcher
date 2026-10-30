$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;using System.Collections.Generic;using System.Runtime.InteropServices;using System.Text;
public class U6 {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
  public static List<long> List(uint want) {
    var res = new List<long>();
    EnumWindows((h, l) => { uint pid; GetWindowThreadProcessId(h, out pid); if (pid == want && IsWindowVisible(h)) res.Add(h.ToInt64()); return true; }, IntPtr.Zero);
    return res;
  }
}
"@
[void][U6]::SetProcessDpiAwarenessContext([IntPtr](-4))
$exe = 'C:\llm-launcher\LlmLauncher\bin\Debug\net10.0-windows\LlmLauncher.exe'
Start-Process -FilePath $exe -RedirectStandardOutput 'C:\llm-launcher\.tmpbuild\app.out' -RedirectStandardError 'C:\llm-launcher\.tmpbuild\app.err'
Start-Sleep -Seconds 6
$p = Get-Process LlmLauncher | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, '监控')
$root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
Start-Sleep -Seconds 5
$handles = [U6]::List([uint32]$p.Id)
$monH = $null
foreach ($hh in $handles) {
  $el = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$hh)
  if ($el.Current.Name -like '性能监控*') { $monH = [IntPtr]$hh; "mon=[$($el.Current.Name)]" }
}
if ($monH -ne $null) {
  $mon = [System.Windows.Automation.AutomationElement]::FromHandle($monH)
  $all = $mon.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
  foreach ($el in $all) {
    $n = $el.Current.Name
    if ($n -ne $null -and $n.Trim() -ne '') { "$n" }
  }
}
