$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;using System.Runtime.InteropServices;
public class U7 {
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
}
"@
[void][U7]::SetProcessDpiAwarenessContext([IntPtr](-4))
$exe = 'C:\llm-launcher\LlmLauncher\bin\Debug\net10.0-windows\LlmLauncher.exe'
Start-Process -FilePath $exe -RedirectStandardOutput 'C:\llm-launcher\.tmpbuild\app.out' -RedirectStandardError 'C:\llm-launcher\.tmpbuild\app.err'
Start-Sleep -Seconds 6
$p = Get-Process LlmLauncher | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$h = $p.MainWindowHandle
$r = New-Object U7+RECT
[void][U7]::GetWindowRect($h, [ref]$r)
$bmp = New-Object System.Drawing.Bitmap(($r.R - $r.L), ($r.B - $r.T))
$g = [System.Drawing.Graphics]::FromImage($bmp); $hdc = $g.GetHdc()
[void][U7]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc); $g.Dispose(); $bmp.Save('C:\llm-launcher\.tmpbuild\shot5.png', [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
'--- 空态/提示类文本 ---'
$root = [System.Windows.Automation.AutomationElement]::FromHandle($h)
$all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
$seen = @{}
foreach ($el in $all) {
  $n = $el.Current.Name
  if ($n -ne $null -and $n.Trim() -ne '' -and -not $seen.ContainsKey($n)) {
    $seen[$n] = 1
    if ($n -match '还没|先选择|参数来自|实时显示|重新扫描') { "HINT: $n" }
  }
}
