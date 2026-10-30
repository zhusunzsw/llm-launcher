$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName Microsoft.VisualBasic
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;using System.Runtime.InteropServices;
public class U3 {
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern IntPtr SetFocus(IntPtr h);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
  [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
  [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool f);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
}
"@
[void][U3]::SetProcessDpiAwarenessContext([IntPtr](-4))
$exe = 'C:\llm-launcher\LlmLauncher\bin\Debug\net10.0-windows\LlmLauncher.exe'
Start-Process -FilePath $exe -RedirectStandardOutput 'C:\llm-launcher\.tmpbuild\app.out' -RedirectStandardError 'C:\llm-launcher\.tmpbuild\app.err'
Start-Sleep -Seconds 6
$p = Get-Process LlmLauncher | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$h = $p.MainWindowHandle
$r = New-Object U3+RECT
function Shot([string]$out) {
  [void][U3]::GetWindowRect($h, [ref]$r)
  $bmp = New-Object System.Drawing.Bitmap(($r.R - $r.L), ($r.B - $r.T))
  $g = [System.Drawing.Graphics]::FromImage($bmp); $hdc = $g.GetHdc()
  [void][U3]::PrintWindow($h, $hdc, 2)
  $g.ReleaseHdc($hdc); $g.Dispose(); $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}
function Px([string]$png, [int]$x, [int]$y) { $b = New-Object System.Drawing.Bitmap($png); $c = $b.GetPixel($x, $y); $b.Dispose(); return ("#{0:x2}{1:x2}{2:x2}" -f $c.R, $c.G, $c.B) }
$fg = [U3]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 500
$isFg = ([U3]::GetForegroundWindow() -eq $h)
"setforeground=$fg isForeground=$isFg"
if (-not $isFg) {
  try { [Microsoft.VisualBasic.Interaction]::AppActivate($p.Id) | Out-Null; Start-Sleep -Milliseconds 700 } catch { "appactivate-failed" }
  "afterAppActivate isForeground=$([U3]::GetForegroundWindow() -eq $h)"
}
$i = 0
$png = "C:\llm-launcher\.tmpbuild\focus_$i.png"
Shot $png
"i=$i top(480,94)=$(Px $png 480 94) left(331,140)=$(Px $png 331 140) bot(480,188)=$(Px $png 480 188)"
for ($i = 1; $i -le 26; $i++) {
  [System.Windows.Forms.SendKeys]::SendWait('{TAB}')
  Start-Sleep -Milliseconds 500
  $png = "C:\llm-launcher\.tmpbuild\focus_$i.png"
  Shot $png
  $fe = ''
  try { $fe = [System.Windows.Automation.AutomationElement]::FocusedElement.Current.Name } catch { $fe = '?' }
  "i=$i focus=[$fe] top(480,94)=$(Px $png 480 94) left(331,140)=$(Px $png 331 140) bot(480,188)=$(Px $png 480 188)"
}
