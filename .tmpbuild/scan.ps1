param([string]$Png = "C:\llm-launcher\.tmpbuild\shot3.png")
Add-Type -AssemblyName System.Drawing
$b = New-Object System.Drawing.Bitmap($Png)
function C([int]$x, [int]$y) { $c = $b.GetPixel($x, $y); return ("#{0:x2}{1:x2}{2:x2}" -f $c.R, $c.G, $c.B) }
function ScanV([int]$x, [int]$y0, [int]$y1) {
  $o = New-Object System.Collections.ArrayList
  $p = ''; $s = $y0
  for ($y = $y0; $y -le $y1; $y++) {
    $c = C $x $y
    if ($c -ne $p) { if ($p -ne '') { [void]$o.Add("$p@$s-$($y-1)") }; $p = $c; $s = $y }
  }
  [void]$o.Add("$p@$s-$y1")
  return ($o -join ' ')
}
function ScanH([int]$y, [int]$x0, [int]$x1) {
  $o = New-Object System.Collections.ArrayList
  $p = ''; $s = $x0
  for ($x = $x0; $x -le $x1; $x++) {
    $c = C $x $y
    if ($c -ne $p) { if ($p -ne '') { [void]$o.Add("$p@$s-$($x-1)") }; $p = $c; $s = $x }
  }
  [void]$o.Add("$p@$s-$x1")
  return ($o -join ' ')
}
"START V 1195: " + (ScanV 1195 876 930)
"STOP  V 1070: " + (ScanV 1070 876 930)
"GHOST V  860: " + (ScanV 860 876 930)
"START H y=906: " + (ScanH 906 1118 1275)
"START H y=884: " + (ScanH 884 1118 1275)
