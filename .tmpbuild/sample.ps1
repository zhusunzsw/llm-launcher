param([string]$Png = "C:\llm-launcher\.tmpbuild\shot1.png")
Add-Type -AssemblyName System.Drawing
$b = New-Object System.Drawing.Bitmap($Png)
function Px($x, $y) { $c = $b.GetPixel($x, $y); "#{0:x2}{1:x2}{2:x2}" -f $c.R, $c.G, $c.B }
function ScanV($x, $y0, $y1) {
  $out = @(); $prev = ''; $start = $y0
  for ($y = $y0; $y -le $y1; $y++) { $c = Px $x $y; if ($c -ne $prev) { if ($prev -ne '') { $out += "$prev@$start-$($y-1)" }; $prev = $c; $start = $y } }
  $out += "$prev@$start-$y1"; $out -join ' '
}
function ScanH($y, $x0, $x1) {
  $out = @(); $prev = ''; $start = $x0
  for ($x = $x0; $x -le $x1; $x++) { $c = Px $x $y; if ($c -ne $prev) { if ($prev -ne '') { $out += "$prev@$start-$($x-1)" }; $prev = $c; $start = $x } }
  $out += "$prev@$start-$x1"; $out -join ' '
}
"PANEL_BG(650,67)   = $(Px 650 67)"
"COMBO_ENGINE(400,67)= $(Px 400 67)"
"COMBO_FILTER(450,487)= $(Px 450 487)"
"ROW y=67 组合行: $(ScanH 67 270 530)"
"START 竖扫 x=1195 y=884..930: $(ScanV 1195 884 930)"
"STOP  竖扫 x=1070 y=886..928: $(ScanV 1070 886 928)"
"GHOST 竖扫 x=860  y=886..928: $(ScanV 860 886 928)"
"CMD井(200,300) = $(Px 200 300)  LOG井(200,700) = $(Px 200 700)"
