# 图标资产

设计源 = 本目录 `.svg`（改设计改它们）；`.ico` / `.png` 是产物，由本目录
`build_icons.py` 生成（headless Edge 按**目标像素尺寸原生渲染**，不做位图缩放）：

```
python LlmLauncher\Assets\Icons\build_icons.py
```

改完 SVG（或脚本里同步的几何）重跑一次 + `dotnet build` 即可。

## 母题
终端提示符 `>_`：`>` = 启动，`_` = 光标（服务常驻、等你下一条指令）。
- ≥48px：带终端外框（`app.svg`）
- ≤32px：**删框留符号**（`app-glyph.svg`）——小尺寸下框会挤掉符号的呼吸空间，删元素而不是缩元素

托盘状态图标刻意与母题**不同形**（圆环/圆点/叉），避免「图标」和「状态灯」互相读混。

## 配色（与界面状态色同源，见 MainForm.Designer.cs）
| 用途 | 色值 |
|---|---|
| 运行中 / 主绿 | `#3fb950` |
| 空闲灰（未运行） | `#8b94a3` |
| 启动中黄 | `#d29922` |
| 失败红 | `#f85149` |
| 外框亮灰 | `#d6dbe3` |

## 文件
| 文件 | 消费方 |
|---|---|
| `app.ico`（16/24/32/48/64/128/256 帧） | csproj `ApplicationIcon`（exe 文件图标）+ `IconService.App`（标题栏/任务栏） |
| `tray-idle/run/warn/error.ico`（16+32 帧） | `IconService` → `MainForm.SetDot()` 随状态灯同步切换托盘图标 |
| `ic-*.svg`（24px 功能图标：启动/停止/测速/监控/网页对话/日志/导出） | **暂未接线**（界面按钮是纯文字幽灵按钮）；留作托盘菜单/未来工具栏的素材 |

## 16px 不糊的规矩
端点坐标全整数、笔画全偶数（2px 起，中心线压整数格 = 覆盖两个完整像素列）。
改 `tray-*.svg` / `app-glyph.svg` 时守住这条；空闲环 r=4.5/描边 3（环壁 3px）是实测下限，
再细就退化成毛边灰点。渲染的两个坑（32 帧 viewBox、inline svg 基线偏移）见 `build_icons.py` 头注释。
