param([string]$Out = "C:\llm-launcher\.tmpbuild\shot.png", [int]$Tabs = 0)
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class W {
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  public struct RECT { public int L; public int T; public int R; public int B; }
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
}
"@
# 必须最先调用：本进程 DPI-unaware 时 GetWindowRect 拿到的是虚拟化坐标（1034x758），
# 而窗口实际按 1275x900 渲染 —— PrintWindow 只会截到左上角那一块，右侧与底栏全丢。
[W]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null
$p = Get-Process LlmLauncher -ErrorAction Stop | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $p) { Write-Output "NO_WINDOW"; exit 1 }
$h = $p.MainWindowHandle
[W]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 400
if ($Tabs -gt 0) { [System.Windows.Forms.SendKeys]::SendWait(("{TAB}" * $Tabs)); Start-Sleep -Milliseconds 500 }
$r = New-Object W+RECT
[W]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.R - $r.L; $ht = $r.B - $r.T
$bmp = New-Object System.Drawing.Bitmap($w, $ht)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$ok = [W]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc)
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
Write-Output ("saved=" + $Out + " size=" + $w + "x" + $ht + " printwindow=" + $ok)
