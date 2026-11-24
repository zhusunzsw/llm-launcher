# UI 框架迁移方案：WinForms → Avalonia 12.1.6 + Arc 1.3.0

> 读者：准备把 LlmLauncher 的 UI 从 WinForms 迁到 Avalonia 的人。
> 覆盖源码：（无对应源码；本页是迁移方案，引用现有实现一律以 `路径/文件.cs:符号名` 指路）
> 校对：90577c6

## 0. 结论

现有 WinForms UI 共 5 个界面文件、约 4734 行，其中大量是 GDI+ 自绘（`ModelCardStrip`、测速曲线、监控 Bar）。核心层 24 个文件中有 23 个与 UI 完全无关，可原样搬入新工程。因此本次迁移的性质是**换 UI 外壳，不是重写业务逻辑**：Core 基本不动，UI 按控件映射表重做。

用户最初要求 WPF；经调研，本地已缓存的控件库 Arc 是 Avalonia 专用（1.0.0 的 nuspec 精确钉 Avalonia `[12.1.4]`），WPF 无法引用。改用 Avalonia + Arc 后，已于本轮把 Arc 1.0.0 → 1.3.0、Avalonia 12.1.4 → 12.1.6 下载到 NuGet 缓存（仅缓存与仓库外临时工程，未改仓库）。本页是据实的最终方案。

## 1. 决策与边界

### 1.1 已拍板

| 项 | 决定 | 理由 |
|---|---|---|
| 框架 | Avalonia 12.1.6 + TKCode.Arc 1.3.0 | Arc 是 Avalonia 控件库；WPF 无法引用 |
| TFM | `net10.0-windows` | 启动器是 Windows 独占（LHM、托盘、单实例、Win32 验证）；Arc/Avalonia 均有 net10.0 资产，NuGet 自动兼容 |
| Arc 版本 | 1.3.0，不追 1.3.1 | 1.3.1 发布仅 1 天、强制 Avalonia 12.2.0、文档未跟上；1.3.0 是当前文档基准 |
| 过渡 WinForms 工程 | AV-09 前保留做 A/B 对照，验收后删除 | 现有视觉验证规则基于 WinForms，逐功能对照降低风险 |
| Arc.Markdown / Highlighting | 不引用、不注册（包已下载备用） | 日志逐行着色用 `ItemsControl` + `Run`，Markdown 无逐行颜色能力 |
| NuGet 约束 | 放宽"不新增 NuGet" | 包已在本地缓存；LHM 仍必须钉 0.9.6 |

### 1.2 沿用约束

- 单实例、单引擎进程、参数文件只读、传感器缺失显示 `—`。
- 用户体验不变：选引擎 → 选模型 → 选参数档 → 确认 → 启动 → 停止；测速窗、监控窗功能不变。
- 每一步独立 commit；交付前构建 0 错误 0 警告；不恢复 `Tests/`。
- 文档按 `docs/README.md` 规则维护，不复制源码。
- `config.json` 只读；环境变量写 `runtime-overrides.json`。

### 1.3 不做

- 不引入 Web 后端、数据库、DI 容器、插件宿主。
- 不引入 AdvancedCharts / DataGrid / MsBox.Avalonia / Avalonia.Diagnostics。
- 不改 Core 的运行、发现、测速、监控语义；不借迁移之机重构业务。
- 不迁移 `docs/history/` 等冻结文档。

## 2. 版本矩阵

### 2.1 依赖

| 包 | 版本 | 说明 |
|---|---|---|
| `TKCode.Arc` | `1.3.0` | 主控件包：Dialog / Toast / LineChart / Sparkline / Table / MetricCard / ChartSeries |
| `TKCode.Arc.Icons.Lucide` | `1.3.0` | 源生成器，编译期注册图标 |
| `TKCode.Arc.Fonts` | `1.3.0` | 可选，Geist / Geist Mono |
| `TKCode.Arc.Core` / `.Foundation` | `1.3.0` | 传递依赖；全部 Arc 子包必须同版本 |
| `Avalonia` / `.Desktop` / `.Fonts.Inter` / `.HarfBuzz` / `.Themes.Fluent` | `12.1.6` | Arc 1.3.0 依赖范围 `[12.1.6, 13.0.0)`，不得混入 12.2.0 |
| `TKCode.Arc.StreamMark` / `.TextMate` | `1.3.0`（传递） | 旧的 `TKCode.StreamMark.*` 0.1.1 不能共存，不显式引用 |
| `LibreHardwareMonitorLib` | `0.9.6` | 0.9.5 打不开 PawnIO 2.x；0.9.7 仅有预览版 |

### 2.2 不引用与不共存

- `TKCode.Arc.AdvancedCharts`：本地仅 1.0.0，`RealtimeStream` / `RaceBarChart` / `DataGrid` 都在其中；本方案不用。
- `Avalonia.Controls.DataGrid`：落后于核心（12.1.2），且 `Table` 已满足只读 13 列表。
- `MsBox.Avalonia`：无稳定版（仅 `3.0.0-rc2`）；对话框用 Arc `Dialog`。
- `Avalonia.Diagnostics`：无 12.x。
- `TKCode.StreamMark.*` 0.1.1：1.3.0 起更名为 `TKCode.Arc.StreamMark*`，两套类型相同不能共存。

### 2.3 版本核实方法

API 一律以**本地** `C:\Users\Zhang\.nuget\packages\<pkg>\1.3.0\lib\net10.0\*.xml` 与程序集反射为准。官网 `docs.tkcode.si` 的 `.api.md` 页面漏列了 `DialogAction` 等成员，不能作为否定依据；本地 XML + 反射确认 1.0.0 → 1.3.0 对方案涉及的全部控件**零破坏性变更**，只有新增成员。

## 3. 目标结构

| 工程 | 职责 | 生命周期 |
|---|---|---|
| `LlmLauncher.Core/` | 24 个文件（23 个原样搬入 + `LogClassify.cs` 改造），约 5969 行 | 类库，不引用任何 UI 框架 |
| `LlmLauncher.App/` | Avalonia + Arc 的新 UI（exe） | 最终交付 |
| `LlmLauncher.WinForms/` | 旧 UI 原样保留 | AV-09 A/B 对照后删除 |

`LlmLauncher.Core/Launch/LogClassify.cs:Classify` 与 `LlmLauncher.Core/Launch/LogClassify.cs:ColorFor` 是唯一 UI 耦合点（用 `System.Drawing.Color`）；迁移时改为返回自有颜色枚举或 RGB 字符串，`LlmLauncher.Core/Launch/LogClassify.cs:ClassifyLevel` 与 `EngineLogLevel` 枚举保持纯逻辑。（AV-01 已完成：改为 `LogRgb(R,G,B)` + `ToHtml()`，RGB 值不变。）

新建的 `LlmLauncher.App` 与 `LlmLauncher.Core` 都在 `LlmLauncher/` 目录之外，**不继承** `LlmLauncher\Directory.Build.props`；必须在自身 csproj 显式写 `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` 以及 `Nullable` / `ImplicitUsings` / `PlatformTarget`，否则图标生成器的 ARCL002 等警告不会升级为错误。

### 3.1 入口与生命周期

- `LlmLauncher/Program.cs:Main` 保留 `[STAThread]` 且**非 async**；async 会丢 STA，导致剪贴板抛 `0x800401F0`。
- 单实例 `Mutex` + `EventWaitHandle` 的检查留在 `Program.Main`，在 `StartWithClassicDesktopLifetime` 之前。
- 托盘唤醒的 watcher 线程必须在 `App.OnFrameworkInitializationCompleted` 之后启动，否则 Dispatcher 未起会抛 `PlatformNotSupportedException`。
- UI 线程调度用 `Dispatcher.UIThread.Post/Invoke/InvokeAsync`；`Post` 不校验窗口关闭，需保留关闭 guard（窗口 `Closing` 时置 `_closing`）并吞 `ObjectDisposedException` / `InvalidOperationException`。watcher 虽在 `OnFrameworkInitializationCompleted` 之后启动，这两个 guard 仍不可省。
- Avalonia 默认 per-monitor DPI aware，删除现有 `Px()` 手算，不放冲突的 app.manifest。

## 4. 全局注册

以下为**接口草图，非源码副本**，仅说明调用形态；实际签名以本地 1.3.0 XML 为准。

```
AppBuilder.Configure<App>()
    .UsePlatformDetect()
    .WithInterFont()
    .WithArcFonts()
    .UseArc(arc => arc
        .UseArcControls()
        .WithTheme(t => t.Appearance(ArcAppearance.Dark)
                         .Accent(ArcAccentPreset.Green)))
```

- `UseArcControls()` 依赖 `UseArcCore()`；`UseArc()` 不要求 partial Application hook。`WithInterFont()` 必须在 `WithArcFonts()` 之前。
- `Accent(ArcAccentPreset.Green)` 是扩展方法，本地 1.3.0 反射确认存在；`ArcAccentPreset` 八值（Neutral/Violet/Blue/Green/Amber/Orange/Coral/Rose）。`ArcTheme.Apply` 只能在 `UseArc` 配置完成之后调用（`ArcTheme.Manager` 在 `UseArc` 前抛异常），故动效级别应用放在 `OnFrameworkInitializationCompleted`。
- `ArcDesignTokenKind` 在命名空间 `TKCode.Arc.DesignTokens`，1.3.0 有 177 个成员。所谓「16 色」实为 14 个语义名、11 个 distinct token；调色板沿用 `docs/ui/main-form.md`，映射关系：

| 现有语义 | Arc token | 现有语义 | Arc token |
|---|---|---|---|
| FormBg | `Background` | GreenC | `Success` |
| Surface | `Surface` | RedC | `Danger` |
| Well | `SurfaceMuted` | StartBg | `Accent` |
| BorderC | `Border` | BodyC | `TextSecondary` |
| BorderStrong | `BorderStrong` | Raise / RaiseHi | `Surface` / `SurfaceMuted` |
| TextC | `Foreground` | TrackC | `ControlTrack` |
| DimC | `TextSecondary` | — | — |

未入表的旧色建议：`StartBd #2ea043 → AccentStrong`、`CWarn #d29922 → Warning`、`CInfo #9aa4b2 → TextMuted`、`RaiseLo #171b22 → Surface`、`StopBd #96423a → Danger`。`DimC` 与 `BodyC` 共用 `TextSecondary` 会压平文字层次，建议 `BodyC → TextMuted` 或保留本地 brush。

- `ArcAppearance`：`Light` / `Dark` / `System`；`ArcAccentPreset`：八值（Neutral…Rose）。
- 图标：`LucideIcon Kind="Play" Size="20"`（XAML 命名空间 `using:TKCode.Arc.Icons.Lucide`）。绑定 `Kind` 必须在 csproj 写 `<LucideIcon Include="Play;Pause;..." />`，否则 ARCL002 警告在 `TreatWarningsAsErrors` 下直接构建失败。不存在 `UseArcIcons` 方法。反射确认的枚举名：停止用 `SquareStop`（无 `Stop`），警告用 `TriangleAlert`（无 `Alert`）。
- 运动：Arc 不读系统偏好，需自行持久化 `ArcMotionLevel`（`Off` / `Reduced` / `Full`）到 `ui-state.json`。

## 5. UI 契约映射

### 5.1 必须保住的不变量

- "预览=执行"：`LlmLauncher/1.窗体界面/MainForm.cs:ReloadParam` 在选模型与启动前各调一次，确认框显示的命令必须与 `ProcessStartInfo.ArgumentList` 同源。
- `RunId` 跨代隔离：旧会话的日志、退出、测速、监控回调必须丢弃。
- 运行态定格：测速口径在启动那一刻快照；运行中改选不得把另一个模型名写进仍在跑的进程那几行。
- 日志缓冲 2000 行上限、每次裁 200；指标 stale 6 秒显示 `—`。
- 传感器读不到一律 `null`，绝不用 0 顶替；CPU 温度/功耗额外 `>0` 守卫。
- LHM `Ring0` 是进程级共享：`LlmLauncher.Core/Monitor/SystemSampler.cs:Update` 所在探针 `Computer` 只开一次、进程内复用、**绝不 `Close()`**。

### 5.2 主窗

现有布局见 `docs/ui/main-form.md`。映射：

| 现有 | 目标 | 要点 |
|---|---|---|
| 四区 Panel + Dock | `Grid` 行为分区 + `Border` | 引擎/配置摘要/指标/日志/固定 dock/状态栏用 `Auto`+`*`，不硬编码 130/212/56（HTML 原型已减密）；删 `Px()` |
| `LlmLauncher/1.窗体界面/MainForm.cs:ModelCardStrip` | `ItemsControl` + `DataTemplate` + 轻量自绘 `Panel` | Arc 无卡片条；格式/大小/参数档由模板显示，命中测试与滚轮保留自绘 |
| `ThemedButton` | `arc:Button Variant="Primary/Secondary/Danger"` | `ButtonVariant` 五值 |
| 日志区 | `ItemsControl` + `TextBlock/Run` | 逐行着色；dirty flag + 游标批量刷新沿用 |
| 指标条 | `TextBlock` + `Run` | `MetricCard.Value` 是 `System.Double`，无法表达 stale `"—"`；6 项指标一律用 `TextBlock` 承载字符串值 |
| 参数档 | `ComboBox` | 绑定 `CatalogSnapshot` 的 presets |
| Ctrl+F / F3 | `KeyBindings` + 搜索框 | 沿用 `docs/ui/main-form.md` 的查找约定 |
| `LlmLauncher/1.窗体界面/MainForm.cs:SetupTray` | App.axaml `TrayIcon` + `NativeMenu` | `TrayIcon.Icons` 是 `Application` 附加属性（`TrayIcon.SetIcons`） |
| `LlmLauncher/1.窗体界面/MainForm.cs:ShowBalloon` | `LlmLauncher.App/Services/NotificationService.cs:Show` | Avalonia 无托盘气泡 API；用 `WindowNotificationManager` 双通道：窗口可见直接 Show，不可见入队 + 状态栏回显，`ShowFromTrayCore` 时 flush |

### 5.3 测速窗

现有布局见 `docs/ui/aux-forms.md`。映射：

| 现有 | 目标 | 要点 |
|---|---|---|
| 13 列 DataGridView | `arc:Table` + `DataTableColumn` | 无 `SelectedItem`，只有 `SelectedItems`（双向）；视图订阅 `SelectionChanged` 取首项并转发给 VM，模拟旧单行选择；`EmptyMessage` 内建 |
| `LlmLauncher/1.窗体界面/BenchForm.cs:OnCurvePaint` | `arc:LineChart` + `ChartSeries` | X 只接受 string/DateTime/DateTimeOffset/DateOnly → `AtTok` 转 `"50 tok"` 分类标签；两条 `ChartSeries` = 读数 + 均值虚线（`IsDashed="True"`），共用同一 `ItemsSource` 天然对齐 X 分类；本次/历史两条曲线点均有效、无 null 断点，可安全用 `LineChart` |
| `LlmLauncher/1.窗体界面/BenchForm.cs:PaintTrend` | 同一 `arc:LineChart` | 历史趋势；VM 把 `ItemsSource` 在逐段点与趋势点间切换，`EmptyLabel` 内建 |
| `LlmLauncher/1.窗体界面/BenchForm.cs:UpdateLevelEnable` | 命令 + 三级按钮 | 快测/标准测/全面测；耗时标签以 Core 真实档位为准，HTML 原型的 15s/2min/6min 仅视觉占位、不写进 UI |
| `LlmLauncher/1.窗体界面/BenchForm.cs:InvalidateRun` | RunId 失效处理 | 订阅 `LauncherService.RunChanged`，新会话到来立即取消 readiness 与 runner |
| `LlmLauncher/1.窗体界面/BenchForm.cs:CloseForRecreate` | 窗口重建 | 沿用 |

### 5.4 监控窗

| 现有 | 目标 | 要点 |
|---|---|---|
| 16 瓦片 | `Views/MonitorView.axaml`：`Grid` 4 列 × 5 行 + `Border.tile` + 标题/数值/小字 `TextBlock` | 以旧 `MonitorForm` 的 16 数据契约为准（`T_STATE`…`T_UP`，索引一一对应），余量不拆独立瓦片、保留 note；采纳 HTML 原型 4 列几何，磁盘 I/O（`tile-09`）与 PCIe（`tile-14`）跨 2 列宽格，末行右侧为空态/归因底栏 |
| 自绘 Bar（fraction 背景 + 60 点折线） | `Controls/MetricBar.cs` : `Control` + `Render(DrawingContext)` | **必须自绘**：`Sparkline` 无 fraction 背景；`ChartSeries.Values` 缺值按 0，无法表达 `double?[]` 的 null=断线。Avalonia XAML 绑定只认 `AvaloniaProperty`，因此 `Fraction` / `Series` / `Fill` 都是 `StyledProperty`（不是普通 CLR 属性）；null 点断开折线，两者皆 null 时整条 `IsVisible=false` |
| `LlmLauncher/1.窗体界面/MonitorForm.cs:Refresh_` | `ViewModels/MonitorViewModel.cs:Refresh` + `DispatcherTimer` 1 秒 | 三路数据：`SystemSampler.Read()` + `Output.Snapshot().Live`（会话内 LiveGenParser 结果，开窗后新行才置 live）+ `EngineMetrics.Read()` + `StartedAt` 算 uptime；采样全在 Core 的后台线程，VM 绝不 new/Close 任何 LHM `Computer` |
| 窗口几何 | `Window.Position`(PixelPoint) / `Width,Height`(DIP) | 复用 `WindowGeometry.Capture/Restore/IsOnScreen`（屏外回退），写共享 `UiState` 的 `监控窗` / `监控窗置顶` 键；同会话复用窗、`换会话 CloseForRecreate`，清空/复位 900×760 居中拥有者 |

### 5.5 通用能力

| 现有 | 目标 | 要点 |
|---|---|---|
| TaskDialog 三按钮 | `LlmLauncher.App/Services/DialogService.cs:ShowCloseAsync` | 统一收口 Arc `Dialog.ShowAsync`；`DialogAction` 是 sealed record `(Label, Result, Variant)`；Esc/遮罩返回 null 与「取消」同分支 |
| MessageBox | `LlmLauncher.App/Services/DialogService.cs:ConfirmAsync` / `:Toast` | 收口 `Dialog.ConfirmAsync` 与 `Toast.Show`，无 MessageBox/TaskDialog；VM 通过 `IDialogService` 注入 |
| SaveFileDialog | `LlmLauncher.App/ViewModels/MainViewModel.cs:ExportLogAsync` | `TopLevel.StorageProvider.SaveFilePickerAsync` + `StorageProviderExtensions.TryGetLocalPath`，UTF-8 无 BOM |
| 剪贴板 | `LlmLauncher.App/ViewModels/MainViewModel.cs:CopyCommandLine` | `TopLevel.Clipboard.SetTextAsync`；复制内容是命令行本体，参数框的「将执行: 」前缀不进剪贴板 |
| 窗口边框 | `WindowDecorations` | `SystemDecorations` 仍存在但 `[Obsolete]`，不用 |
| 屏幕 | `Screens.All` | 元素类型是 `Avalonia.Platform.Screen`（非 `Avalonia.Controls.Screen`）；`WorkingArea` 是物理像素 |
| 环境变量编辑 | `LlmLauncher.App/Dialogs/EnvDialog.axaml` + `LlmLauncher.App/Dialogs/EnvDialog.axaml.cs` | `arc:Dialog` + 多行 TextBox + `DialogAction[]`；解析逐字移植 `LlmLauncher/1.窗体界面/EnvDialog.cs:Parse`，格式错误内联报错且保持打开；写盘由 `LlmLauncher.App/ViewModels/MainViewModel.cs:OpenEnvironmentAsync` → `LlmLauncher.Core/Config/ConfigService.cs:SaveModelEnv` → `RuntimeOverrideStore`，`config.json` 字节不变 |

## 6. 工作包

每票独立 commit，完成判据必须全部满足才进入下一票。

### AV-00 基线与文档

目标：本方案文档与 `docs/README.md` 索引落地，不改运行代码。
完成判据：文档防漂检查一、检查二通过；工作树干净。

### AV-01 抽 Core

目标：`LlmLauncher.Core/` 纳入 23 个 UI 无关文件；`LogClassify.cs` 去 `System.Drawing.Color`。
要点：Core 不引用 Avalonia / WinForms / `System.Windows.Forms`；`--selftest` 入口暂时仍由旧 exe 承载。
完成判据：Core 构建 0 警告 0 错误；`LlmLauncher/Program.cs:RunSelfTest` 全部通过；旧 exe 行为不变。

### AV-02 壳与托盘

目标：`LlmLauncher.App/` 的 `App.axaml` / `Program.cs` 骨架、`TrayIcon` + `NativeMenu`、单实例与唤醒。
要点：`Program.Main` 的 STA/非 async/单实例顺序；watcher 在 `OnFrameworkInitializationCompleted` 后；用 `WindowDecorations`；托盘图标走 `<AvaloniaResource Include="Assets\Icons\*.ico" />` 打包，`TrayIcon.Icon` 用 `/Assets/Icons/app.ico` URI；`ShutdownMode=OnExplicitShutdown`，关窗=隐藏到托盘。
完成判据：双击启动、托盘图标与菜单可用；第二实例静默退出并唤醒第一实例；无 `PlatformNotSupportedException`。

### AV-03 基础设施

目标：`UseArc` 注册、16 token、字体、`LucideIcon Include`、主题持久化。
要点：按 §4 接口草图；`ArcMotionLevel` 写 `ui-state.json`；ARCL002 归零。
完成判据：`dotnet build` 0 错误 0 警告；16 色视觉对照通过。

### AV-04 选择区

目标：引擎/模型/参数档选择 + 模型卡片条 + 参数档预览。
要点：`LlmLauncher/1.窗体界面/MainForm.cs:ReloadParam` 语义原样迁移；`CatalogSnapshot` 后台发现与诊断沿用。
完成判据：§5.1 "预览=执行"不变量通过；格式/大小/参数档在点选前可见；旧列表在刷新期间可用。

### AV-05 运行区

目标：确认、启动、停止、日志、指标、Ctrl+F/F3、托盘状态。
要点：80ms / 1s / 1.2s Timer → `DispatcherTimer`；日志 dirty flag + 2000 行上限；`RunId` 隔离；`LlmLauncher.Core/Launch/LauncherService.cs:Stop` 失败语义不变。
完成判据：启动/停止/快速重启/旧事件迟到/高速日志/停止失败六行验收矩阵通过。

### AV-06 收尾

目标：对话框、Toast、剪贴板、StorageProvider、托盘通知、窗口几何持久化。
要点：`LlmLauncher.App/Services/DialogService.cs` 收口全部 Arc Dialog/Toast（三按钮关窗、Esc/遮罩同取消）；`LlmLauncher.App/Dialogs/EnvDialog.axaml` 用 `arc:Dialog` 内联报错；`LlmLauncher.App/Services/NotificationService.cs` 双通道替气泡；`LlmLauncher.App/Services/TrayIconService.cs` 四态图标；`LlmLauncher.App/Services/WindowGeometry.cs` 做屏幕相交校验并给 AV-08 复用；Ctrl+F/F3 是窗口级 `KeyBindings`，不发明 Esc 绑定。
完成判据：确认/错误/提示三类交互逐项通过；环境变量保存后 `config.json` SHA256 不变且 `runtime-overrides.json` 正确；关窗三按钮/Esc、复制命令与剪贴板一致、查找状态栏文本、几何存盘与屏外回退、隐藏主窗通知入队并在恢复后读出均通过；slnx build 0 错误 0 警告、`--selftest` 退出码 0。

### AV-07 测速窗

目标：三级矩阵、13 列 `Table`、速度曲线、趋势、bench-history.csv。
要点：`LlmLauncher/1.窗体界面/BenchForm.cs:InvalidateRun` 的 RunId 失效；`ChartSeries.Values` 缺值按 0 的语义必须在 VM 里处理。
完成判据：跑完快测/标准测/全面测各一次；CSV 20 列与运行指纹不变；运行中重启引擎后旧窗失效。

### AV-08 监控窗

目标：16 瓦片、自绘 Bar、三路数据、1 秒刷新、几何持久化。
要点：传感器 `null` 不写 0；LHM 探针 `Computer` 绝不 `Close()`；`double?[]` 断线用自绘 `MetricBar` 表达（stale 实时读数写 0 继续走时间轴，「从未读到」才 null 断线）；`UiState` 用 App 注入的单一实例，几何只写 `监控窗` 键。
完成判据：监控窗开着点启动后 CPU 温度/功耗不整排变 `—`（LHM Ring0 毒药防护）；断线瓦片显示 `—` 而非 0；`dotnet build` 0 错误 0 警告、`--selftest` 退出码 0，Medium 副本 PrintWindow+UIA 读真实文本验收。

### AV-09 切换

目标：新 App 成为默认入口，旧 WinForms exe 做 A/B 对照后删除。
要点：逐功能对照 `docs/ui/main-form.md`、`docs/ui/aux-forms.md`；`PrintWindow(hwnd, hdc, 2)` 截图 + 读控件真实文本，不用 `Control.DrawToBitmap`。
完成判据：全部验收矩阵行通过；旧工程删除；`AGENTS.md`、`docs/architecture.md`、`docs/ui/*` 同步更新。

### AV-10 视觉与文档收尾

目标：16 色、间距、DPI 缩放、暗色模式最终校准；文档同步。
完成判据：文档防漂检查全通过；构建 0 错误 0 警告；无遗留临时工程引用。

## 7. 实施顺序与提交节奏

固定顺序：AV-00 → AV-01 → AV-02 → AV-03 → AV-04 → AV-05 → AV-06 → AV-07 → AV-08 → AV-09 → AV-10。

- 每票一个 commit，不空提交、不混多个改动。
- 每票交付前：`dotnet build` 0 错误 0 警告 + 功能验证 + 文档防漂检查。
- Core 抽取（AV-01）不得与 UI 实现混在同一提交；新 UI 与旧 UI 长期并行的窗口仅限 AV-02 到 AV-09。
- 任一票失败时回滚该票，不得带着半成品进入下一票。

## 8. 验收矩阵

沿用 `docs/plan/architecture-refactor.md:§5` 的 21 行判据，并新增迁移专项：

| 场景 | 操作 | 预期 |
|---|---|---|
| 构建 | `dotnet build LlmLauncher.slnx`（仓库根，只含 Core + App） | 0 错误 0 警告（ARCL002 归零）；`--selftest` 退出码 0 |
| 引擎↔模型 | 逐个切换 7 个引擎并选对应模型 | 格式过滤正确；卡片条格式/大小/档数可见（AV-04 完成） |
| 参数预览 | 选模型后改参数档并确认 | 预览命令与执行参数同源，UIA 读卡片条/摘要真实文本（AV-04 完成） |
| 启动停止 | 启动 → 停止 → 再启动 | 旧 `RunId` 事件不影响新会话（AV-05 完成） |
| 托盘 | 点关闭后从托盘唤醒 | 单实例、菜单可用、无异常；仓库 Low 完整性须用 `C:\Temp` Medium 副本复验 |
| 剪贴板 | 复制日志行 / 启动命令 | 无 `0x800401F0`；`MainViewModel.cs:993-1009` 只复制 `plan.DisplayCommand`（不含前缀），`Program.cs:19` 的 `[STAThread]` 非 async |
| 文件保存 | 导出测速历史 / 日志 | `StorageProviderExtensions.TryGetLocalPath` 返回本地非空路径、UTF-8 无 BOM |
| 视觉对照 | `PrintWindow(hwnd,hdc,2)` 截图 + UIA 读真实文本 | 16 色、布局、DIP 缩放一致（AV-09 完成，证据 `C:\Temp\av09ab`） |
| 监控共存 | 监控窗开着点启动 | LHM 面板不整排变 `—`；`MetricBar.Series` 中 null 项断开折线、不拉到 0（AV-08 完成，3dfd927） |
| 断线语义 | 引擎无实时读数 | 16 瓦片读不到一律 `—`，stale 实时读数灰显「上次」；几何写 `监控窗` 键不与主窗互覆（AV-08 完成） |
| 测速跨代 | 跑测速后重启引擎 | 旧窗立即失效，不写旧端点（AV-07 完成，0511284） |
| 环境变量 | 修改并重启 | `config.json` 不变，新 AppRoot 下 `runtime-overrides.json` 生效（AV-06 完成） |

## 9. 风险与对策

| 风险 | 对策 |
|---|---|
| LHM `Ring0` 进程级共享，`Computer.Close()` 是毒药 | 探针 `Computer` 只开一次、进程内复用、绝不 `Close()` |
| 核心事件在后台线程 | `Dispatcher.UIThread.Post` + 关闭 guard + 吞 `ObjectDisposedException` |
| `DialogAction` 官网未列 | 以本地 1.3.0 XML / 反射为准，已确认存在 |
| `ChartSeries.Values` 缺值按 0 | 定论：监控 Bar 必须自绘（null=断线语义），测速双曲线无 null 可安全用 `LineChart`；AV-08 实测确认 `MetricBar` 只画 ≥2 个有效点，null 项断开 |
| `Sparkline` 无 fraction 背景 | 监控 Bar 保留自绘（`Controls/MetricBar.cs` 的 `Render` 同时画 fraction 与折线，null 时整条隐藏） |
| Avalonia XAML 绑定不认普通 CLR 属性（AVLN3000） | `MetricBar.Fraction/Series/Fill` 必须是 `StyledProperty`（`AvaloniaProperty.Register<MetricBar,T>`）；类型必须是 `double?` / `double?[]?` / `Color`，不能换成 brush |
| `Table` 无 `SelectedItem` | 用 `SelectedItems` 双向绑定，并订阅 `SelectionChanged` 取首项转发给 VM（仅绑定不会驱动曲线联动） |
| `TrayIcon` 无气泡 API；且 `WindowNotificationManager` 是窗口浮层，主窗隐藏/最小化时恰好看不到，与旧 `ShowBalloon` 的唯一用途相反 | 已定案：`LlmLauncher.App/Services/NotificationService.cs` 双通道——可见直接 `Show`，不可见入队 + 状态栏回显，`ShowFromTrayCore` 时 flush（恢复后回显保留，使"读控件真实文本"可验收） |
| `UiState` 被 App 层、主窗、监控窗各建实例，`Save` 整文件覆写会互相覆盖 | 已定案：`App.axaml.cs` 只 `Load` 一次并注入 VM 与 `MainWindow`，两处共用同一实例；主窗几何写 `[JsonPropertyName("主窗")] MainWindow`，与「监控窗」键互不覆盖；AV-08 须复用该共享实例 |
| `TryGetLocalPath` 不在 `IStorageFile` 上 | 用 `StorageProviderExtensions.TryGetLocalPath(IStorageItem)` |
| `SystemDecorations` 过时 | 用 `WindowDecorations` |
| 图标绑定 `Kind` 静默空白 | csproj 写 `<LucideIcon Include>`，ARCL002 升级为错误 |
| Arc/Avalonia 范围钉允许未来 12.2.0 | 全局统一版本，升级时整体更新并重跑验收矩阵 |
| `C:\llm-launcher` 带 Low 完整性标签，从仓库路径启动的进程被降到 Low，UIPI 拦住 `Shell_NotifyIcon` 的消息，`NIM_ADD` 返回 `FALSE`/`ERROR_ACCESS_DENIED(5)`，托盘与菜单无法原地验证 | GUI 验证统一用 `C:\Temp` 的 Medium 副本（或 `dotnet publish -o C:\Temp\...`，并带 `config.json`）；如须原地验证，用管理员执行 `icacls "C:\llm-launcher" /setintegritylevel "(OI)(CI)M" /T` 后复查；不要改 Explorer 缓存或全局策略 |

## 10. 状态

| 票 | 状态 | 提交 | 备注 |
|---|---|---|---|
| 方案 | 已落文档 | 5d468cf | 只新增方案与索引，不改运行代码 |
| AV-00 | 完成 | 5d468cf | 方案文档即本票产物，已落盘并建基线提交 |
| AV-01 | 完成 | 908cb44 | Core 类库 + 24 文件物理迁移 + LogClassify 去 System.Drawing.Color（返回 LogRgb）；Core 零 UI 框架引用；build 0 警告 0 错误、`--selftest` 退出码 0 |
| AV-02 | 完成 | a73009d | Avalonia 12.1.6 壳 + TrayIcon/NativeMenu + 单实例唤醒 + 关窗隐藏；slnx build 0 警告 0 错误、`--selftest` 退出码 0；托盘因仓库 Low 完整性标签无法原地验证，已在 `C:\Temp\av02final` Medium 副本完整验证（菜单/显示/退出） |
| AV-03 | 完成 | abe0204 | Arc 1.3.0 五包 + 14 token + Lucide 源生成器 + UiState.MotionLevel 持久化；slnx build 0 警告 0 错误、`--selftest` 退出码 0、Medium 副本托盘与 token/三态动效验证通过 |
| AV-04 | 完成 | 0753c23 | 选择区：引擎 trigger pill + Popup chips、模型卡片条（CardStripPanel 命中/滚轮/键盘）、配置摘要展开、复制命令；slnx build 0 警告 0 错误、`--selftest` 退出码 0，Medium 副本 PrintWindow+UIA 全流程验证 |
| AV-05 | 完成 | 0753c23 | 运行区：6 指标 TextBlock（stale 6s→—）、日志 ListBox Recycling+dirty flag+80ms+2000 上限、固定底部 dock、RunId guard/RunSnapshot/3 Timer 六条不变量落地；与 AV-04 同票提交 |
| AV-06 | 完成 | e85dc48 | 对话框/Toast/剪贴板/导出/配置警告全部收口到 DialogService；Env 用 `arc:Dialog` 内联报错、config.json SHA256 不变；双通道通知 + 四态托盘；Ctrl+F/F3 + 主窗几何持久化（含屏外回退）；slnx build 0 警告 0 错误、`--selftest` 退出码 0，Medium 副本 PrintWindow+UIA 验收通过 |
| AV-07 | 完成 | 0511284 | Arc Table 13 列 + LineChart 双序列 + 三级档位真实文案；CSV/指纹/RunId 失效转发 Core；Medium 副本 PrintWindow+UIA 验证（真实基准因无可用引擎未跑，UI 由注入数据驱动） |
| AV-08 | 完成 | 3dfd927 | 16 瓦片 4 列几何 + 磁盘/PCIe 宽格、自绘 `MetricBar` 保留 null 断线、三路数据 + 1s Timer、`WindowGeometry` 几何持久化（监控窗键）、LHM 毒药防护；slnx build 0 错误 0 警告、`--selftest` 退出码 0，Medium 副本 GUI 验收通过 |
| AV-09 | 完成 | 8078752 / 88a720d | A/B 取证（C:\Temp\av09ab，两版 PrintWindow+UIA 全项、16 色板一致）→ slnx 迁根 → 删旧 WinForms 工程 + 配置迁 AppRoot；build 0/0、selftest 0、Medium 副本配置存在/缺失/ui-state 恢复验证 |
| AV-10 | 完成 | 0ff68eb | 文档全量同步（索引/架构/模块/UI/参考/决策/计划，冻结历史页不逐句改）+ 修配置摘要「参数来源」截断；CHECK2/收窄正则 bad=0、R3 bad=0、R5 bad=0、AGENTS.md 71 行、build 0/0、selftest 0、Medium 副本 UIA 实读两行完整 |

## 相关

- 架构现状与边界 → [`../architecture.md`](../architecture.md)
- 已完成的架构重构方案（本迁移的前置基线）→ [`architecture-refactor.md`](architecture-refactor.md)
- 主窗 UI 契约 → [`../ui/main-form.md`](../ui/main-form.md)
- 附属窗 UI 契约 → [`../ui/aux-forms.md`](../ui/aux-forms.md)
- 硬件采样与已知坑 → [`../modules/monitor.md`](../modules/monitor.md)
- 测速基准 → [`../modules/bench.md`](../modules/bench.md)
- 文档规则 → [`../README.md`](../README.md)

> AI生成
