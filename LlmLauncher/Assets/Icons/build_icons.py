# -*- coding: utf-8 -*-
"""从本目录的 SVG 设计源生成 .ico / .png 产物（headless Edge 按目标像素尺寸原生渲染，不做位图缩放）。

用法：python build_icons.py   （在本目录跑，产物覆盖写回本目录）
依赖：Windows + Microsoft Edge + Pillow。改 SVG 后重跑一次，再 dotnet build。

历史坑（别改回去）：
1. 32px 托盘帧曾用 viewBox="0 0 32 32" 配 16 系坐标，圆心 (8,8) 落在 32 画布的左上角
   → 高 DPI 托盘取 32 帧时图标贴边被裁。现在所有 16 系图形统一 viewBox="0 0 16 16"，
   只改渲染 width/height，几何永远居中。
2. 渲染页里 svg 必须 display:block：inline 时它坐在文字基线上，整幅图被行盒往下顶
   ~3px，16px 帧底部被裁（托盘图标「看不全」的真实原因）。
3. APP 的值是 (viewBox, lambda) 元组，取用时必须 f() 调用。曾写 render(*APP[k], s)
   把 lambda 对象本身当 inner 传进去，f-string 输出 "<function <lambda> at 0x...>"，
   Edge 渲染出**全透明帧**——app.ico 七个尺寸全空，图标「消失」。托盘与预览 PNG
   当时都写了 f()，所以只有 app.ico 中招。校验办法：解 IDAT 看是否全零字节。
"""
import os, struct, subprocess, sys, tempfile
from io import BytesIO
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"

GREEN = "#3fb950"; TEXT = "#d6dbe3"; DIM = "#8b94a3"; RED = "#f85149"; WARN = "#d29922"

# ---- 设计源（与 .svg 文件一致；SVG 是给人看的母本，这里是可参数化的同一套几何） ----
def glyph(c):
    return (f'<path d="M4 4 L9 8 L4 12" fill="none" stroke="{c}" stroke-width="2" '
            f'stroke-linecap="round" stroke-linejoin="round"/>'
            f'<path d="M10 10 H14" fill="none" stroke="{c}" stroke-width="2" stroke-linecap="round"/>')

APP = {
    "16":  ("0 0 16 16",  lambda: glyph(GREEN)),
    "24":  ("0 0 16 16",  lambda: glyph(GREEN)),
    "32":  ("0 0 16 16",  lambda: glyph(GREEN)),
    "48":  ("0 0 48 48",  lambda: f'<rect x="7" y="9" width="34" height="30" rx="4" fill="none" stroke="{TEXT}" stroke-width="4"/>'
                                  f'<path d="M15 18 L22 24 L15 30" fill="none" stroke="{GREEN}" stroke-width="6" stroke-linecap="round" stroke-linejoin="round"/>'
                                  f'<path d="M27 30 H33" fill="none" stroke="{GREEN}" stroke-width="6" stroke-linecap="round"/>'),
    "256": ("0 0 256 256",lambda: f'<rect x="44" y="44" width="168" height="152" rx="20" fill="none" stroke="{TEXT}" stroke-width="12"/>'
                                  f'<path d="M82 92 L110 120 L82 148" fill="none" stroke="{GREEN}" stroke-width="16" stroke-linecap="round" stroke-linejoin="round"/>'
                                  f'<path d="M134 148 H174" fill="none" stroke="{GREEN}" stroke-width="16" stroke-linecap="round"/>'),
}
# 托盘：全部 16 系 viewBox，尺寸靠渲染分辨率放大（几何居中，笔画按物理像素走）
TRAY = {
    "idle":  lambda: f'<circle cx="8" cy="8" r="4.5" fill="none" stroke="{DIM}" stroke-width="3"/>',
    "run":   lambda: f'<circle cx="8" cy="8" r="5" fill="{GREEN}"/>',
    "warn":  lambda: f'<circle cx="8" cy="8" r="5" fill="{WARN}"/>',
    "error": lambda: f'<path d="M4 4 L12 12 M12 4 L4 12" fill="none" stroke="{RED}" stroke-width="2" stroke-linecap="round"/>',
}

def render(vb, inner, size):
    # svg{display:block} 是必须的：inline svg 坐在文字基线上，行盒把它往下顶 ~3px，
    # 16px 渲染时底部直接被裁（实测 bbox 3,6,13,16 → 加 display:block 后 3,3,13,13 居中）。
    html = ('<!doctype html><meta charset="utf-8">'
            '<style>html,body{margin:0;padding:0;background:transparent;overflow:hidden}svg{display:block}</style>'
            f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="{vb}" width="{size}" height="{size}">{inner}</svg>')
    with tempfile.TemporaryDirectory() as d:
        open(os.path.join(d, "i.html"), "w", encoding="utf-8").write(html)
        png = os.path.join(d, "o.png")
        subprocess.run([EDGE, "--headless", "--disable-gpu", "--force-device-scale-factor=1",
                        "--default-background-color=00000000", f"--window-size={size},{size}",
                        f"--screenshot={png}", f"file:///{d.replace(os.sep, '/')}/i.html"],
                       capture_output=True, check=True)
        im = Image.open(png).convert("RGBA")
        if im.size != (size, size):
            im = im.crop((0, 0, size, size)) if min(im.size) >= size else im.resize((size, size))
        return im

def pack_ico(path, frames):  # frames: [(size, Image)]，PNG 压缩帧（Vista+ 标准）
    bufs = []
    for _, im in frames:
        b = BytesIO(); im.save(b, "PNG"); bufs.append(b.getvalue())
    out = bytearray(struct.pack("<HHH", 0, 1, len(frames)))
    off = 6 + 16 * len(frames)
    for (size, _), buf in zip(frames, bufs):
        w = size if size < 256 else 0
        out += struct.pack("<BBBBHHII", w, w, 0, 0, 1, 32, len(buf), off); off += len(buf)
    for buf in bufs: out += buf
    open(path, "wb").write(bytes(out))
    print("wrote", os.path.basename(path), [s for s, _ in frames])

# app.ico：每个尺寸用各自的简化变体（16/24/32 无框，48+ 带框）
# 注意 f() 必须调用：APP[k] 是 (viewBox, lambda)，直接 render(*APP[k], s) 会把 lambda
# 对象本身当 inner 传进去，f-string 写成 "<function <lambda> at 0x...>"，渲染出全透明帧。
app_frames = []
for k in ("16", "24", "32", "48", "256"):
    vb, f = APP[k]
    for s in ([int(k)] if k != "256" else [64, 128, 256]):
        app_frames.append((s, render(vb, f(), s)))
pack_ico(os.path.join(HERE, "app.ico"), app_frames)

for name in TRAY:
    pack_ico(os.path.join(HERE, f"tray-{name}.ico"),
             [(s, render("0 0 16 16", TRAY[name](), s)) for s in (16, 32)])

# 预览/规范用 PNG
for k, (vb, f) in APP.items():
    render(vb, f(), int(k)).save(os.path.join(HERE, f"app-{k}.png"))
for name, f in TRAY.items():
    for s in (16, 32):
        render("0 0 16 16", f(), s).save(os.path.join(HERE, f"tray-{name}-{s}.png"))
print("done")
