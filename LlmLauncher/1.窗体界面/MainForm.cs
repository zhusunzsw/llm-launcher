using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using LlmLauncher.Core;
using LlmLauncher.Data;

namespace LlmLauncher;

public partial class MainForm : Form
{
    private const int MaxUiLogLines = 2000;
    private const int LogTrimChunk  = 200;    // 一次多裁几行，摊还掉 RichTextBox 前部删除的搬移成本

    private readonly ConfigService   _cfg    = new();     // 路径基准 = AppContext.BaseDirectory
    private readonly EngineService   _eng    = new();
    private readonly ModelService    _mod    = new();
    private readonly ParamService    _ps     = new();
    private readonly LauncherService _launch = new();
    private readonly UiState         _ui;                 // 上次的引擎/模型选择（跨重启）
    private readonly LogFile         _logFile = new();    // 引擎输出的磁盘副本（UI 只留 2000 行）
    private BenchForm? _benchForm;             // 测速窗口（非模态，单实例：重复点「测速」只是置前）
    private MonitorForm? _monitorForm;         // 性能面板（同上：非模态单实例，与引擎生命周期无关）
    private long _benchRunGen;                 // 引擎启动代数：每次成功 Start 使用 RunId
    private long _benchFormGen;                // 现测速窗创建时的启动代数；不一致 = 窗内口径已过期，须重建

    /// <summary>测速口径 = **启动那一刻**的引擎/模型/host/port 快照（null = 启动时没解析出 host/port，无法测速）。
    /// 不能在点「测速」时现读 _selEngine/_selModel：运行期两个下拉不禁用，改选后新建测速窗会把 B 的模型名
    /// 写进连着的 A 进程的数据行，而端口相同时完全静默 —— 与「看到的 = 执行的」直接冲突。
    /// IsLlamaFamily 也是快照的一部分：引擎族判据同样不能被运行期改选污染。</summary>
    private (bool IsLlamaFamily, string Display, string ModelDisplay, string Host, int Port, string? ApiKey)? _benchSnapshot;

    /// <summary>本次运行的 KV 池容量（引擎 capacity 行解析结果，未出现 = null）。
    /// 在 OnLogLine 里**边收边解析**并常驻，而不是开测速窗时现从 LogBox 快照里找：
    /// 引擎日志超过 MaxUiLogLines 被裁切、或用户点了「清空」后，capacity 行就不在快照里了，
    /// 测速窗会静默退回默认 16384，导致换页场景永不触发（量到的是普通 prefill）。</summary>
    private int? _kvCapacity;

    /// <summary>正在运行的模型显示名（标题栏/托盘用）。与 _benchSnapshot 分开：后者在参数里没写
    /// --host/--port 时恒为 null（无法测速），但引擎照样在跑，标题不能因此不显示模型名。</summary>
    private string? _runningModelDisplay;

    /// <summary>「最近」菜单（引擎 + 模型 + 参数档，见 UiState.Recents）：每次点开按当前记录重建。
    /// 最多 5 条，不值得缓存；重建才能立刻反映刚启动的那一次。</summary>
    private readonly ContextMenuStrip _recentMenu = new() { Font = UiFont };

    private List<Engine> _engines = new();
    private List<Model>  _models  = new();
    private Engine? _selEngine;
    private Model?  _selModel;
    private Param?  _selParam;
    // ---------------- 参数档（同一模型的几套 .txt）----------------
    // 默认档 = 模型同名 .txt（Model.ParamPath）；预设档 = 同目录 `模型名.档名.txt`。
    // 参数文件仍然只读：这里只是「选读哪一个」，不提供任何写回。
    private readonly List<string> _presetTags = new();                      // 当前模型的预设档名（已排序）
    private readonly Dictionary<string, string> _presetPaths = new();        // 档名 → .txt 绝对路径
    private readonly Dictionary<string, string> _presetPick = new();         // 模型路径 → 选中的档（空串 = 默认档）
    private bool _presetFilling;                                            // 下拉回填中，别把回填当用户操作

    // ---------------- 运行指标条（日志标题下方一条）----------------
    // 数据源是**引擎自己打印的日志行**（LiveGenParser 解析），所以不运行/没输出时自然没有读数。
    // 为什么不在主窗每秒跑 LHM 取显存：实测一次采样 250ms 左右，放主线程每秒一次会明显卡界面；
    // 显存余量那类读数继续归「性能监控」窗（它有独立线程与 1s 节拍）。
    private LiveGenParser _live = new(true);            // 解析引擎日志里的 tok/s、prefill、draft 命中
    private readonly object _liveGate = new();           // _live 由后台线程 Feed、UI 线程读，必须串起来
    private readonly System.Windows.Forms.Timer _metricsTimer = new() { Interval = 1000 };

    private readonly System.Windows.Forms.Timer _copyTimer = new() { Interval = 1200 };
    private int _logLineCount;                // LogBox 当前行数：RichTextBox 没有内建行数上限，只能自己记账
    // 日志缓冲：无论当前过滤成什么样，最近 MaxUiLogLines 行原文都留在这里（含颜色，不重算正则）。
    // _logView 是「显示中的行 → _logLines 下标」，跳错误行要靠它把可见行号映射回原文。
    private readonly List<(string Line, Color Color)> _logLines = new();
    private readonly List<int> _logView = new();
    private int _logFilter;                   // 0 全部 / 1 警告+错误 / 2 仅错误
    private bool _stopping;                   // 「停止」重入保护（替代 StopBtn.Enabled=false，原因见 OnStopClick）
    private bool _shutdownInProgress;
    private bool _closeApproved;

    // 配置/引擎类警告（缺 config.json、exe 找不到…）：常驻状态栏前缀 + ToolTip 全文。
    // 不能只写一次就走了 —— 后续任何 SetStatus 都会把它盖掉，用户再也看不到。
    private string _cfgWarnText = string.Empty;
    private int    _warnCount;

    // ---------------- 托盘（关闭可选「缩小到托盘」，引擎继续运行）----------------
    private NotifyIcon? _trayIcon;
    private ToolStripMenuItem? _trayToggle;   // 动态项：未运行「启动模型」/ 运行中「停止模型」
    private ToolStripMenuItem? _trayWeb;      // 动态项：运行中（且有 host/port）才可点，见 SetRunning()
    private bool _trayExit;   // true = 从托盘菜单点「退出」，真退出；false = 普通关窗

    // 日志分级配色（对应原型 B 风格）
    private static readonly Color CWarn = Color.FromArgb(210, 153, 34);
    private static readonly Color CErr  = Color.FromArgb(248, 81, 73);
    private static readonly Color COk   = Color.FromArgb(63, 185, 80);

    /// <summary>参数卡首行「将执行」的字体。静态复用：SelectionFont 每次赋值都新建 Font，
    /// 按模型切换频率新建会一路留下 GDI 句柄等 GC 收。</summary>
    private static readonly Font CmdLineFont = new("Consolas", 9.5F, FontStyle.Bold);


    public MainForm()
    {
        InitializeComponent();

        // 先读上次的选择，再挂 Load（RefreshAll 的回填要拿它当默认值）
        _ui = UiState.Load(_cfg.AppRoot);

        Load        += (_, _) => RefreshAll();
        FormClosing += OnFormClosing;

        RefreshBtn.Click              += (_, _) => RefreshAll();
        EngineCb.SelectedIndexChanged += (_, _) => OnEngineChanged();
        ModelCards.SelectedIndexChanged += (_, _) => OnModelChanged();
        PresetCb.SelectedIndexChanged += (_, _) =>
        {
            if (_presetFilling || _selModel == null) return;
            _presetPick[_selModel.Path] = CurrentParamPath();   // 记住本会话的选择，切回来还在
            ReloadParam();
        };
        RecentBtn.Click               += OnRecentClick;
        StartBtn.Click                += OnStartClick;
        StopBtn.Click                 += OnStopClick;
        CopyBtn.Click                 += OnCopyClick;
        OpenParamBtn.Click            += OnOpenParamClick;
        EnvBtn.Click                  += OnEnvClick;
        ConfigBtn.Click               += (_, _) => OnOpenConfigClick();
        ClearLogBtn.Click             += OnClearLogClick;
        ExportBtn.Click               += OnExportClick;
        LogDirBtn.Click               += (_, _) => OnOpenLogsClick();
        LogFindBox.KeyDown            += OnLogFindKeyDown;
        LogFilterCb.SelectedIndexChanged += (_, _) =>
        {
            _logFilter = Math.Max(0, LogFilterCb.SelectedIndex);
            RebuildLog();                     // 被过滤掉的行一直在缓冲里，切回来就原样出现
        };
        ErrNavBtn.Click               += OnLogErrClick;
        KeyDown                       += OnMainKeyDown;
        // 日志空态提示用的是叠在 LogBox 之上的 LogHintLbl（Designer 里建）。不能用 LogBox.Paint：
        // RichTextBox 是原生控件，Paint 里画的会被原生重绘立刻擦掉，实测完全看不见。

        // 「已复制 ✓」1.2 秒后还原。Timer 只在这里建一次（字段初始化），
        // 点多少次都只是重新计时，不再每点一次就 new 一个把旧的丢掉。
        _copyTimer.Tick += (_, _) =>
        {
            _copyTimer.Stop();
            if (!IsDisposed) CopyBtn.Text = "复制";
        };

        // 指标条：每秒取一次解析快照（解析本身在后台线程，见 OnLogLine）。
        // 常开：未运行时只是把三格刷成「—」，一次属性比较开销，没有可感知成本。
        _metricsTimer.Tick += (_, _) => UpdateMetrics();
        _metricsTimer.Start();

        // 这两个事件在**后台线程**触发（见 docs/modules/launch.md），必须切回 UI 线程
        _launch.LogLine += OnEngineLogLine;
        _launch.Exited  += OnEngineExited;

        BenchBtn.Click += OnBenchClick;
        MonitorBtn.Click += OnMonitorClick;
        WebBtn.Click += OnWebClick;

        SetupTray();
        SetRunning();
    }

    // ---------------- 托盘 ----------------
    private void SetupTray()
    {
        var menu = new ContextMenuStrip();

        // 「性能监控」直接开面板、**不**先把主窗拉出来：实测主窗 Hide() 或最小化时
        // 子窗 Show(owner) 仍可见且在前台（见 docs/ui/main-form.md §7.2），所以不必 ShowFromTray()。
        menu.Items.Add("性能监控", null, (_, _) => OnMonitorClick(null, EventArgs.Empty));

        // 动态项：文字与可用性由 SetRunning() 刷新（运行中才能停、选好引擎+模型才能启）
        _trayToggle = new ToolStripMenuItem("启动模型");
        _trayToggle.Click += (_, _) =>
        {
            if (_launch.IsRunning) OnStopClick(null, EventArgs.Empty);
            else                   OnStartClick(null, EventArgs.Empty);
        };
        menu.Items.Add(_trayToggle);

        // 主窗缩进托盘时状态行看不见，所以这里的「网页对话」也要自己置灰 —— 不能像底栏那样
        // 靠 OnWebClick 的守卫把原因写进状态行（用户根本看不到那行字）。
        _trayWeb = new ToolStripMenuItem("打开网页对话");
        _trayWeb.Click += (_, _) => OnWebClick(null, EventArgs.Empty);
        menu.Items.Add(_trayWeb);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("打开日志目录", null, (_, _) => OnOpenLogsClick());
        menu.Items.Add("打开 config.json", null, (_, _) => OnOpenConfigClick());

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("显示主窗口", null, (_, _) => ShowFromTray());
        menu.Items.Add("退出",       null, (_, _) => ExitFromTray());

        _trayIcon = new NotifyIcon
        {
            Text   = BaseTitle,   // 运行后由 UpdateTitle() 追加模型名
            Icon   = IconService.TrayIdle,   // 状态图标由 SetDot() 跟着状态灯切换
            ContextMenuStrip = menu,
            Visible = true,
        };
        _trayIcon.DoubleClick += (_, _) => ShowFromTray();
    }

    /// <summary>主窗当前不在用户眼前（缩托盘 / 最小化）。此时后台发生的事只有气泡能告诉用户，
    /// 主窗开着时再弹气泡就是噪音。</summary>
    private bool MainWindowOutOfSight => !Visible || WindowState == FormWindowState.Minimized;

    /// <summary>借用已存在的托盘图标弹一条气泡。超时后自动消失；托盘被关了（真退出路径）就跳过。</summary>
    private void ShowBalloon(string title, string body, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (_trayIcon == null || IsDisposed) return;
        try
        {
            _trayIcon.BalloonTipTitle = title;
            _trayIcon.BalloonTipText  = body;
            _trayIcon.BalloonTipIcon  = icon;
            _trayIcon.ShowBalloonTip(5000);
        }
        catch { /* 气泡失败不该影响结果 —— 结果在表格与 CSV 里 */ }
    }

    /// <summary>
    /// 从托盘/最小化拿回主窗。**单实例唤醒也走这里**（第二个实例被拒时叫醒本实例，见 Program.cs），
    /// 所以必须是 public —— 否则用户双击图标会「没反应」。
    /// </summary>
    public void ShowFromTray()
    {
        if (IsDisposed) return;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ExitFromTray()
    {
        _trayExit = true;
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _trayIcon?.Visible = false;   // 真退出才走这里；先隐藏再释放，避免任务栏残留图标
        _trayIcon?.Dispose();

        // _launch / _copyTimer 都活到窗体销毁。Dispose(bool) 已被 Designer 占用（只
        // Dispose components），所以在这里一并收口，否则是句柄与进程对象的泄漏。
        _launch.Dispose();            // 内部 => Stop()：顺带兜底不留占显存的孤儿进程
        _copyTimer.Dispose();
        _logFile.Dispose();           // 关掉引擎日志文件句柄（没开过就是 no-op）
        StatusTip.Dispose();

        base.OnFormClosed(e);
    }

    private void OnFormClosing(object? s, FormClosingEventArgs e)
    {
        // 普通关窗（点右上角 ×）：问一句「缩小到托盘还是退出」；
        // 从托盘菜单「退出」点过来（_trayExit）则直接走真退出流程。
        if (!_closeApproved && !_trayExit && e.CloseReason == CloseReason.UserClosing)
        {
            // 三个动作各配一个说人话的按钮（MessageBox 的「是/否/取消」对不上语义，所以用 TaskDialog）。
            var btnTray = new TaskDialogButton("最小化");
            var btnExit = new TaskDialogButton("退出");
            var btnNone = new TaskDialogButton("取消");
            var page = new TaskDialogPage
            {
                Caption = "本地大模型启动器",
                Heading = "关闭窗口",
                Text    = "缩小到托盘（引擎继续运行），还是退出程序？",
                Icon    = TaskDialogIcon.Information,
                // ESC 和右上角 × 由 AllowCancel 接管，返回的是静态 TaskDialogButton.Cancel（不是上面那个
                // 「取消」按钮），所以下面必须一并按取消处理，否则 ESC 会静默什么都不做。
                AllowCancel = true,
                Buttons = { btnTray, btnExit, btnNone },
            };
            var r = TaskDialog.ShowDialog(this, page, TaskDialogStartupLocation.CenterOwner);
            if (r == btnNone || r == TaskDialogButton.Cancel) { e.Cancel = true; return; }
            if (r == btnTray) { e.Cancel = true; Hide(); return; }   // 最小化到托盘
            // 「退出」→ 继续往下走
        }

        if (_closeApproved || !_launch.IsRunning) return;
        var r2 = MessageBox.Show("引擎仍在运行，退出将强制停止它。继续？", "确认退出",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r2 != DialogResult.Yes) { e.Cancel = true; return; }
        e.Cancel = true;
        BeginShutdown();
    }

    private async void BeginShutdown()
    {
        if (_shutdownInProgress) return;
        _shutdownInProgress = true;
        _stopping = true;
        Enabled = false;
        SetStatus("正在停止…", CWarn);
        try
        {
            var result = await _launch.StopAsync();
            if (!result.Success)
            {
                Enabled = true;
                SetRunning();
                SetDot(CErr);
                SetStatus(result.Error ?? "停止失败", CErr);
                MessageBox.Show(this, result.Error ?? "停止失败", "停止失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            _closeApproved = true;
            Enabled = true;
            Close();
        }
        finally
        {
            _shutdownInProgress = false;
            _stopping = false;
        }
    }

    // ---------------- 扫描 / 刷新 ----------------
    private void RefreshAll()
    {
        // 重扫前记住当前选择（用引擎名 / 模型全路径，而不是下拉索引——重扫后顺序可能变），
        // 重扫后尽量回填。否则用户每点一次「重新扫描」都得把引擎和模型重选一遍。
        // 首次进窗口时没有当前选择，退回上次运行记住的那一组（_ui），重启即自动就位。
        var prevEngineName = _selEngine?.Name ?? NullIfEmpty(_ui.Engine);
        var prevModelPath  = _selModel?.Path  ?? PathFromModelKey(_ui.Model);

        _cfg.Reload();   // 刷新 = 重读 config.json（见 docs/reference/config.md），再重扫引擎目录
        _engines = _eng.GetEngines(_cfg.Current);

        EngineCb.Items.Clear();
        foreach (var en in _engines) EngineCb.Items.Add(en.Display);
        EngineCb.SelectedIndex = -1;
        EngineCb.Enabled = _engines.Count > 0;

        _models = new List<Model>();
        ModelCards.Clear();
        _selEngine = null; _selModel = null; _selParam = null;
        ShowParamEmpty();

        var warn = new List<string>();
        warn.AddRange(_cfg.Warnings);      // 缺 config.json / 解析失败
        warn.AddRange(_eng.Warnings);      // exe 找不到 / 命中多个
        warn.AddRange(_mod.Warnings);      // 模型目录扫不动（不再静默）
        if (_engines.Count == 0) warn.Add("未检测到任何可用引擎，请检查 config.json 的「引擎」节点。");

        // 回填放在写状态**之前**：回填会经 OnEngineChanged / OnModelChanged 级联，而它们
        // 各自会写自己的状态文案；警告存成常驻字段（见 SetStatus），不会被后续文案盖掉。
        RestoreSelection(prevEngineName, prevModelPath);

        _warnCount    = warn.Count;
        _cfgWarnText  = string.Join("\n", warn);
        SetStatus($"已加载 {_engines.Count} 个引擎", warn.Count > 0 ? CWarn : DimC);

        SetRunning();
    }

    /// <summary>重扫后按名字回填原选择。逐级赋 SelectedIndex，让既有的
    /// OnEngineChanged / OnModelChanged 照常级联刷新模型列表与参数卡，不另写一份逻辑。</summary>
    private void RestoreSelection(string? engineName, string? modelPath)
    {
        if (engineName == null) return;

        var ei = _engines.FindIndex(e => e.Name == engineName);
        if (ei < 0) return;                     // 该引擎已从 config.json 拿掉 → 保持未选
        EngineCb.SelectedIndex = ei;            // → OnEngineChanged：填 _models 与卡片条

        if (modelPath == null) return;

        var mi = _models.FindIndex(m => m.Path == modelPath);
        if (mi < 0) return;                     // 模型文件已不在 → 停在引擎级
        ModelCards.SelectedIndex = mi;          // → OnModelChanged：读参数、刷参数卡
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    /// <summary>ui-state.json 里的「模型」是相对 模型目录 的键；还原成绝对路径，文件已不在则返回 null。
    /// 键是按 <see cref="ConfigService.ModelKey"/> 存的，所以换了模型根目录也仍然命中。</summary>
    private string? PathFromModelKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var full = Path.Combine(_cfg.Current.ModelDir, key.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(full) ? full : null;
    }

    // ---------------- 最近使用（引擎 + 模型 + 参数档） ----------------

    /// <summary>启动成功后把当前组合记到最前（同一组合只留一条，最多 5 条）。
    /// 记的是**真正启动过的**组合，不是「点过几次下拉」—— 否则一堆没跑起来的组合会把有用的挤掉。</summary>
    private void RememberRecent()
    {
        if (_selEngine == null || _selModel == null) return;
        var preset = PresetCb.Visible && PresetCb.SelectedIndex > 0 && PresetCb.SelectedItem is string tag
            ? tag : string.Empty;
        var key = ConfigService.ModelKey(_cfg.Current.ModelDir, _selModel.Path);

        _ui.Recents.RemoveAll(r => r.Engine == _selEngine.Name && r.Model == key && r.Preset == preset);
        _ui.Recents.Insert(0, new UiState.Recent { Engine = _selEngine.Name, Model = key, Preset = preset });
        while (_ui.Recents.Count > 5) _ui.Recents.RemoveAt(_ui.Recents.Count - 1);
        _ui.Save(_cfg.AppRoot);
    }

    /// <summary>点「最近」弹菜单。用不了的条目置灰留在原位，不静默清理：
    /// 引擎被从 config.json 拿掉、模型文件被删都是「暂时」的事，用户把东西放回去就能点。</summary>
    private void OnRecentClick(object? s, EventArgs e)
    {
        _recentMenu.Items.Clear();
        if (_ui.Recents.Count == 0)
            _recentMenu.Items.Add(new ToolStripMenuItem("（启动过一次后，这里记住最近 5 组）") { Enabled = false });

        foreach (var r in _ui.Recents)
        {
            var engine = _engines.Find(en => en.Name == r.Engine);
            var modelPath = PathFromModelKey(r.Model);

            var item = new ToolStripMenuItem();
            if (engine == null)
            {
                item.Text = $"{r.Engine} · （引擎已不在配置里）";
                item.Enabled = false;
            }
            else if (modelPath == null)
            {
                item.Text = $"{engine.Display} · {r.Model}（模型文件已不在）";
                item.Enabled = false;
            }
            else
            {
                item.Text = engine.Display + " · " + Path.GetFileNameWithoutExtension(modelPath)
                          + (r.Preset.Length > 0 ? " · " + r.Preset : string.Empty);
                var pick = r;                       // 闭包捕获：循环变量在 C# 里已是每轮新变量，这里显式取一份更清楚
                item.Click += (_, _) => ApplyRecent(pick, modelPath);
            }
            _recentMenu.Items.Add(item);
        }

        _recentMenu.Show(RecentBtn, new Point(0, RecentBtn.Height));
    }

    /// <summary>切到记录里的组合：先走既有的 RestoreSelection（会级联刷模型列表与参数卡），再补参数档。
    /// 档文件后来被删了 → 回落到默认档，而不是报错。</summary>
    private void ApplyRecent(UiState.Recent r, string modelPath)
    {
        RestoreSelection(r.Engine, modelPath);
        if (_selModel == null) return;

        var idx = r.Preset.Length == 0 ? 0 : _presetTags.IndexOf(r.Preset) + 1;   // 0 = 默认档
        if (idx < 0 || idx >= PresetCb.Items.Count) idx = 0;
        _presetPick[_selModel.Path] = string.Empty;   // 以这条记录为准，覆盖该模型上次的会话记忆
        PresetCb.SelectedIndex = idx;                 // → SelectedIndexChanged：写 _presetPick + ReloadParam

        SetStatus($"已切到「{_selModel.Display}」" + (idx > 0 ? $" · 参数档 {r.Preset}" : string.Empty), DimC);
    }

    // ---------------- 选引擎 → 刷模型 ----------------
    private void OnEngineChanged()
    {
        _selEngine = EngineCb.SelectedIndex >= 0 ? _engines[EngineCb.SelectedIndex] : null;
        _selModel = null; _selParam = null;

        ShowParamEmpty();

        _models = _selEngine == null
            ? new List<Model>()
            : _mod.GetModels(_cfg.Current.ModelDir, _selEngine);   // 传整个 Engine，不硬编码格式

        // 换引擎 = 换一整套模型：不保留旧选中（旧的属于另一个引擎，留着只会指错）。
        ModelCards.SetCards(_models.Select(BuildCard));
        // 空态统一（UI 评审 S4）：一处只说「为什么空」，另两处只说「怎么办」—— 三处口径合为
        // 「为什么空 —— 怎么办」，同一句读法，DimC 同一档颜色（见 LogHintLbl / ParamEmptyHint）。
        ModelCards.EmptyText = _selEngine == null
            ? "还没选择引擎 —— 用上面「引擎」下拉挑一个"
            : $"该引擎下没有 *.{_selEngine.ModelFormat} 模型 —— 放进模型目录后点右上角「重新扫描」";
        FillPresets();                       // _selModel 已清空 → 档位下拉隐藏

        // 三个读数按引擎族解析（llama.cpp 与 NInfer 的日志完全不同）；换引擎必须换解析器，
        // 否则切到另一个族后读数会一直停在上一族的旧值上。
        lock (_liveGate) _live = new LiveGenParser(_selEngine?.IsLlamaFamily ?? true);
        UpdateMetrics();

        if (_selEngine == null)       SetStatus("请选择引擎");
        else if (_models.Count == 0)  SetStatus($"「{_selEngine.Display}」下未找到 *.{_selEngine.ModelFormat} 模型");
        else                          SetStatus($"「{_selEngine.Display}」：{_models.Count} 个模型");

        SetRunning();
    }

    // ---------------- 选模型 → 读参数 ----------------
    private void OnModelChanged()
    {
        _selModel = ModelCards.SelectedIndex >= 0 ? _models[ModelCards.SelectedIndex] : null;

        // 文件元信息（大小/修改时间）已在 BuildCard 建卡时取过并回填 _selModel —— 这里不再 stat。

        FillPresets();                       // 换模型 = 换一整套档位，必须在读参数之前
        ReloadParam();
        SetRunning();

        // 只在真的选中模型时记住：重扫/清空下拉会途经 _selModel=null，那时写盘等于把记忆擦掉
        if (_selEngine != null && _selModel != null)
        {
            _ui.Engine = _selEngine.Name;
            _ui.Model  = ConfigService.ModelKey(_cfg.Current.ModelDir, _selModel.Path);
            _ui.Save(_cfg.AppRoot);
        }
    }

    /// <summary>列当前模型的参数档并回填上次的选择。没有预设档就把下拉整个隐藏 ——
    /// 大多数模型只有一个同名 .txt，常驻一个只有一个选项的下拉只是噪声。</summary>
    private void FillPresets()
    {
        _presetFilling = true;
        PresetCb.Items.Clear();
        _presetTags.Clear();
        _presetPaths.Clear();

        if (_selModel != null)
        {
            var dir = Path.GetDirectoryName(_selModel.Path) ?? string.Empty;
            var baseName = Path.GetFileNameWithoutExtension(_selModel.Path);
            try
            {
                // `模型名.*.txt`：注意真实文件是 `X.gguf` 配 `X.txt`（换扩展名），
                // 所以档位形如 `X.低显存.txt`，而不是 `X.gguf.低显存.txt`。
                foreach (var f in Directory.EnumerateFiles(dir, baseName + ".*.txt"))
                {
                    var name = Path.GetFileName(f);
                    var tag = name.Substring(baseName.Length + 1, name.Length - baseName.Length - 5);
                    if (tag.Length == 0) continue;
                    _presetPaths[tag] = f;
                    _presetTags.Add(tag);
                }
            }
            catch { /* 目录读不动 → 当作没有预设档，不提示（参数卡里仍显示默认档） */ }
            _presetTags.Sort(StringComparer.OrdinalIgnoreCase);
        }

        PresetCb.Items.Add("默认");
        foreach (var tag in _presetTags) PresetCb.Items.Add(tag);
        PresetLbl.Visible = PresetCb.Visible = _presetTags.Count > 0;

        var want = _selModel != null && _presetPick.TryGetValue(_selModel.Path, out var v) ? v : string.Empty;
        var idx = 0;
        if (want.Length > 0)
        {
            foreach (var kv in _presetPaths)
                if (kv.Value == want) { idx = PresetCb.Items.IndexOf(kv.Key); break; }
        }
        PresetCb.SelectedIndex = idx < 0 ? 0 : idx;

        _presetFilling = false;
    }

    /// <summary>当前生效的参数文件路径：选了预设档就是那个文件，否则模型同名 .txt（可能为空）。
    /// 档文件在选完之后被删掉时退回默认档 —— 与 ReloadParam 每次启动前重读的口径一致。</summary>
    private string CurrentParamPath()
    {
        if (_selModel == null) return string.Empty;
        if (PresetCb.SelectedItem is string tag && _presetPaths.TryGetValue(tag, out var path) && File.Exists(path))
            return path;
        return _selModel.ParamPath;
    }

    /// <summary>重读当前选中模型的同名 .txt 并刷新参数卡。**唯一的读取入口**：
    /// 选中模型、启动前各调一次。参数文件在记事本里改完就点「启动」是最常见的用法，
    /// 若只在选中模型时读一次，改完不重选模型就会用**旧参数**启动 ——
    /// 而确认框显示的也是旧命令，「看到的 = 执行的」在那一刻不成立。</summary>
    private void ReloadParam()
    {
        _selParam = _selEngine != null && _selModel != null
            ? _ps.Read(
                CurrentParamPath(),           // 选了预设档就是那个文件；都没有时为空 → HasFile = false
                _cfg.Current.ModelDir,
                _cfg.Current.TemplateDir,
                _selEngine,                   // 契约：整个 Engine（用于剔除 exe 名与模型参数）
                AllModelFormats())            // 裸位置模型路径的剔除后缀 = 配置全部「模型格式」（T6）
            : null;

        UpdateParamCard();
    }

    private LaunchPlan? BuildCurrentPlan(int? portOverride = null) =>
        _selEngine == null || _selModel == null
            ? null
            : LaunchPlanBuilder.Build(_selEngine, _selModel, _selParam,
                                      _cfg.GetModelEnv(_selModel.Path), portOverride);

    /// <summary>配置里全部「模型格式」值（已归一化，去重）。ParamService 剔除裸位置模型路径用；
    /// 配置新增格式后无需改代码（T6：原先 ParamService 写死 .gguf/.ninfer）。</summary>
    private List<string> AllModelFormats() =>
        _cfg.Current.Engines.Values
            .Where(v => v != null && v.ModelFormat.Length > 0)
            .Select(v => v.ModelFormat)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>参数卡空态。原先三处直接 Clear()，168px 高的井里一片纯黑、一个字都不说（UI 评审 S4）：
    /// 用户分不清「还没选模型」和「这个模型没有参数文件」。</summary>
    private const string ParamEmptyHint = "还没选择引擎与模型 —— 参数来自模型同名的 .txt 文件（只读，行首 # 为注释）";

    private void ShowParamEmpty()
    {
        ParamBox.Clear();
        ParamBox.SelectionColor = DimC;       // 空态是说明文字、不是内容，用 DimC 与正文的 BodyC 拉开
        ParamBox.SelectedText   = ParamEmptyHint;
        ParamBox.Select(0, 0);                // 收起插入点：只读框也会把选区画成高亮
    }

    private void UpdateParamCard()
    {
        if (_selModel == null) { ShowParamEmpty(); return; }

        var sb = new StringBuilder();

        // 「将执行」是点「启动服务」前唯一必须核对的一行 —— 放首屏，
        // 否则会被下面的参数明细挤到 168px 框的可视区之外（实测只看得见 1/7 内容）。
        // 运行中改选后必须点明：这行描述的是**下次启动**，不是正在跑的那个（下拉运行期不禁用）。
        var stale = _launch.IsRunning && _benchSnapshot is { } snap && snap.ModelDisplay != _selModel.Display;
        sb.AppendLine("将执行" + (stale ? "（重启后生效，当前运行的是另一个模型）" : string.Empty) + ": "
                      + (BuildCurrentPlan()?.DisplayCommand ?? string.Empty));
        sb.AppendLine();

        sb.AppendLine("模型: " + _selModel.Display);
        if (_selModel.SizeText.Length > 0) sb.AppendLine("大小: " + _selModel.SizeText);
        sb.AppendLine("文件: " + _selModel.Path);

        if (_selParam is { HasFile: true } pf)
        {
            sb.AppendLine("参数文件: " + pf.SourceFile);
            sb.AppendLine();
            // 空格连接而非逐 token 换行：参数文件一行可能含多个 token，拆行会平白多出几十行。
            sb.AppendLine(string.Join(" ", pf.Args));

            if (pf.Rewritten.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("已重写路径:");
                foreach (var r in pf.Rewritten) sb.AppendLine("  " + r);
            }
        }
        else
        {
            sb.AppendLine();
            // 配置类引擎（strata）：参数不在同名 .txt 里，就在「文件」那一行指向的 json 里
            // （上面已打印）。说成「无同名 .txt」会让用户以为参数丢了。
            sb.AppendLine(_selEngine is { ModelIsConfigFile: true }
                ? "（参数在该文件内：顶层采样键 + args 数组；改完需重启引擎）"
                : "（无同名 .txt → 启动时使用引擎默认参数）");
            sb.AppendLine(string.Join(" ", _selEngine?.DefaultArgs ?? new List<string>()));
        }

        // 模型环境变量（runtime-overrides.json 优先，旧 config.json「模型」节点兼容回退，
        // 「环境变量」按钮编辑）——与启动时注入 LauncherService 的是同一份（GetModelEnv），
        // 保证"看到的 = 执行的"。
        var env = _cfg.GetModelEnv(_selModel.Path);
        sb.AppendLine();
        sb.AppendLine(env.Count > 0 ? $"环境变量 ({env.Count}):" : "环境变量: （无，点「环境变量」添加）");
        foreach (var kv in env) sb.AppendLine("  " + kv.Key + "=" + kv.Value);

        // 缺陷#4：Warnings 无条件渲染 — 读失败时 SourceFile 清空但 Warnings 有内容。
        // 用模式匹配取非空实例，而不是先把 hasFile 收进 bool：后者编译器无法据此收窄
        // _selParam，会留下两处 CS8602（解引用可能出现空引用）。
        if (_selParam is { Warnings.Count: > 0 } pw)
        {
            sb.AppendLine();
            sb.AppendLine("警告:");
            foreach (var w in pw.Warnings) sb.AppendLine("  " + w);
        }

        ParamBox.Text = sb.ToString();

        // 左内边距：ParamBox 是**满宽**的（`Location.X = 0`，为的是与 LogBox 共用同一条左右基准、
        // 两条竖滚动条对齐，见 Designer 注释），于是正文从窗体左缘起排 —— 实测 125% 下首个文字像素
        // 在 x=12，比自己的标题「启动命令」（x=34）还靠左 22px，正文顶死在边框上。
        // 用 SelectionIndent 只挪**文字**，不动控件几何：右移控件会破坏上面那条已记档的布局约束。
        // LogicalToDeviceUnits 而非写死像素：125%/150% 下缩放的才是同一个视觉边距。
        // 缩进是段落格式、不是空格，复制/导出不受影响。
        ParamBox.SelectAll();
        ParamBox.SelectionIndent = ParamBox.LogicalToDeviceUnits(16);
        ParamBox.Select(0, 0);           // 收起选区：只读框也会把选区画成高亮

        // 首行「将执行」加粗提亮：它是启动前唯一必须核对的一行，要与下面的元数据/参数明细
        // 拉开层次（原先同色同字重，视线落不到真正要执行的命令上）。WordWrap 下命令行会折行，
        // 但按逻辑换行符取首行即可，折行处仍属同一段。
        var firstLineEnd = ParamBox.Text.IndexOf('\n');
        if (firstLineEnd > 0)
        {
            ParamBox.Select(0, firstLineEnd);
            ParamBox.SelectionFont  = CmdLineFont;
            ParamBox.SelectionColor = TextC;
            // 元信息（模型/大小/文件/参数/token 串/环境变量/警告）整段压到 BodyC：
            // 它们原先和首行同为 #c9d1dc，7 行同权重地糊在一起，真正要核对的命令反而淹没在中间。
            ParamBox.Select(firstLineEnd, ParamBox.TextLength - firstLineEnd);
            ParamBox.SelectionColor = BodyC;
            ParamBox.Select(0, 0);           // 收起选区：只读框也会把选区画成高亮
        }

        // 参数串三色：开关 / 路径 / 其它。命令行是插值后的整段，
        // `--n-gpu-layers 99` 与 `-m C:\Local_Llm\models\...` 同色时，扫一眼分不出谁是开关、谁被改过。
        // 只染参数串：上面的元信息（模型/大小/环境变量/警告）保持 BodyC 一色，
        // 否则「分层」又退回所有行同权重。
        if (_selParam is { HasFile: true, Args.Count: > 0 } pa) ColorArgs(pa.Args);
    }

    // ---------------- 启动 / 停止 ----------------
    /// <summary>确认框里的命令截断：MessageBox 不等宽、不可滚动、不可复制，27B 的长命令叠上环境变量
    /// 会把框撑成一大坨甚至超出屏幕。完整命令常驻主窗「启动命令」区，那里可选中复制。</summary>
    private static string Clip(string s) => s.Length <= 400
        ? s
        : s[..400] + "\n…（已截断；完整命令见主窗「启动命令」区，可复制）";

    /// <summary>启动前的显存预算提示：**权重文件大小** vs 当前显存余量。只提示不拦截 ——
    /// 比的是权重，KV 缓存与计算缓冲没有可靠的本地估算来源（层数/头数/GQA 都在引擎里、参数文件也不保证写全），
    /// 所以措辞只说「权重放不放得下」，不说「跑不跑得起来」。读不到显卡时返回空串，绝不让这个检查挡住启动。</summary>
    private string VramBudgetNote()
    {
        if (_selModel is not { SizeBytes: > 0 }) return string.Empty;
        if (SystemSampler.ProbeVram() is not { } v) return string.Empty;

        var modelGb = _selModel.SizeBytes / 1073741824.0;
        var freeGb  = v.FreeMib / 1024.0;
        var totalGb = v.TotalMib / 1024.0;
        var verdict = modelGb > totalGb
            ? "比整张卡还大，必须把一部分层 offload 到内存（-ngl）"
            : modelGb > freeGb
                ? "超出当前余量，多半要分层 offload（-ngl）才放得下"
                : "权重放得下（不含 KV 缓存与计算缓冲）";
        return $"显存预检：模型 {modelGb:0.00} GB ｜ 显存 {freeGb:0.00} GB 余 / {totalGb:0.00} GB 共 — {verdict}\n\n";
    }

    private void OnStartClick(object? s, EventArgs e)
    {
        if (_selEngine == null || _selModel == null) { SetStatus("请先选择引擎和模型"); return; }

        // 启动前重读一次 .txt：用户常在记事本里改完参数直接点「启动」，不重选模型。
        // 不重读的话下面确认框显示的、以及真正执行的都还是改之前的旧参数。
        ReloadParam();

        // 确认框、进程参数与环境变量全部取同一份 LaunchPlan。
        var plan = BuildCurrentPlan();
        if (plan == null) return;
        if (plan.Endpoint is { } hpv && !LaunchProbe.IsPortFree(hpv.Host, hpv.Port))
        {
            var busy = LaunchProbe.OccupierOf(hpv.Port);
            var free = LaunchProbe.FindFreePort(hpv.Host, hpv.Port);
            var ans2 = MessageBox.Show(
                $"端口 {hpv.Port} 已被占用{(busy == null ? "" : $"（{busy}）")}，"
                + "直接启动大概率会因 bind 失败而立即退出。\n\n"
                + (free is { } fp
                    ? $"是否改用空闲端口 {fp} 启动？\n\n是 = 用 {fp} 启动（只改这一次，不写回 .txt）\n"
                      + "否 = 仍用原端口启动"
                    : "没找到可用替代端口，仍用原端口启动。"),
                "端口被占用", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (ans2 == DialogResult.Yes && free is { } chosen)
            {
                plan = BuildCurrentPlan(chosen);
                if (plan == null) return;
            }
        }

        var cmd = plan.DisplayCommand;
        var src = plan.ParamSourceFile.Length > 0 ? plan.ParamSourceFile : "无同名 .txt → 引擎默认参数";

        var envNote = new StringBuilder();
        if (plan.Environment.Count > 0)
        {
            envNote.AppendLine("环境变量（调起前等效 set）:");
            foreach (var kv in plan.Environment) envNote.AppendLine("  " + kv.Key + "=" + kv.Value);
            envNote.AppendLine();
        }

        var portNote = plan.PortOverride is { } po ? $"⚠ 已改用端口 {po}（原端口被占用）\n\n" : string.Empty;
        var vramNote = VramBudgetNote();

        var ans = MessageBox.Show(
            $"即将执行：\n\n{Clip(cmd)}\n\n{envNote}参数来源：{src}\n\n{vramNote}{portNote}确认启动？",
            "确认启动", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (ans != DialogResult.Yes) return;

        ClearLog();
        _logFile.Begin(_cfg.AppRoot, plan.EngineDisplay);   // 一次启动一个日志文件
        if (_logFile.Path.Length > 0) OnLogLine("[日志] 本次输出的磁盘副本：" + _logFile.Path);
        SetDot(CWarn);   // 启动中 → 黄
        SetStatus("正在启动…", CWarn);

        var runId = _launch.Start(plan, out var err);
        if (runId > 0)
        {
            _benchRunGen = runId;   // 新一代运行：旧测速窗（若有）固化的 host/port/模型/KV 池作废

            // 测速口径定格在**启动这一瞬**：此后用户改下拉不再影响已跑起来的服务，
            // 测速窗与 CSV 记录的永远是真正被启动的那个组合。
            // ponytail: 只认参数里的 --host/--port；.txt 没写就退化成「不可测速」（引擎自身默认端口不猜）
            _benchSnapshot = plan.Endpoint == null ? null
                : (plan.IsLlamaFamily, plan.EngineDisplay, plan.ModelDisplay,
                   plan.Endpoint.Value.Host, plan.Endpoint.Value.Port, plan.ApiKey);
            _kvCapacity = null;   // 新一代运行：容量行重新等（上一代的容量不适用于新进程）
            lock (_liveGate) _live = new LiveGenParser(plan.IsLlamaFamily);   // 读数从零开始，不继承上一次运行
            UpdateMetrics();
            _runningModelDisplay = plan.ModelDisplay;
            RememberRecent();     // 真跑起来了才记「最近」，失败的组合不进菜单

            SetRunning();
            SetStatus("运行中", COk);

            // 主窗缩在托盘/最小化时，启动成功的唯一反馈就是这条气泡（确认框点完就没了）
            if (MainWindowOutOfSight) ShowBalloon("已启动", $"「{plan.ModelDisplay}」正在加载…");

            // 进程活着 ≠ 服务可连（加载 27B 期间可达数十秒），而「测速」按钮只要进程活就可用
            if (plan.Endpoint is { } ready)
                _ = ProbeReadyAsync(ready.Host, ready.Port, _benchRunGen);
        }
        else
        {
            SetRunning();
            SetDot(CErr);    // 启动失败 → 红，不再回落成「已停止」的灰
            SetStatus("启动失败：" + err, CErr);
            MessageBox.Show(err, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void OnStopClick(object? s, EventArgs e)
    {
        // 防连点不用 StopBtn.Enabled=false：WinForms 给禁用的 Flat 按钮画的是近黑文字
        // （实测 #070a0c 压在 #171b22 上 ≈1.1:1），底栏会出现一个只有红框、看不见字的空按钮。
        // 改用重入标志，让「停止」始终以 #f85149 可读（5.2:1）；未运行时点击是 no-op。
        if (_stopping || !_launch.IsRunning) return;
        _stopping = true;
        try
        {
            SetStatus("正在停止…", CWarn);

            // Stop() 里等 taskkill 最多 5 秒 → 放后台，别冻住 UI
            var result = await _launch.StopAsync();

            SetRunning();
            if (!result.Success)
            {
                SetDot(CErr);
                SetStatus(result.Error ?? "停止失败", CErr);
                MessageBox.Show(this, result.Error ?? "停止失败", "停止失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            SetStatus("已停止");
            if (MainWindowOutOfSight) ShowBalloon("已停止", "引擎已停止，显存已释放");
        }
        finally { _stopping = false; }
    }

    // ---------------- 测速（独立窗口：选项/过程/结果都在里面）----------------
    private void OnBenchClick(object? s, EventArgs e)
    {
        if (!_launch.IsRunning) { SetStatus("请先启动服务再测速"); return; }
        if (_benchSnapshot == null) { SetStatus("启动参数里没有 --host/--port，无法测速", CWarn); return; }
        if (_benchForm is { IsDisposed: false } && _benchFormGen == _benchRunGen)
        { _benchForm.Show(); _benchForm.Activate(); return; }

        // 引擎重启过（换引擎/换模型/改参数）→ 旧测速窗固化的 host/port/模型显示名/KV 池全部过期：
        // 端口没变时能跑但 CSV 里引擎/模型列记错，端口变了直接连错服务。强制关旧窗重建。
        if (_benchForm is { IsDisposed: false }) _benchForm.CloseForRecreate();
        _benchForm = null;

        // 口径一律取启动快照，不现读当前下拉 —— 运行期改选只影响下一次启动，不污染本次数据行
        var snap = _benchSnapshot.Value;

        // LogBox.Lines 仍带过去：测速窗后开，实时行只能收到之后的。KV 池容量不走这份快照 ——
        // 它可能已被 2000 行裁切或「清空」冲掉，所以由主窗边收边解析，这里直接传结果。
        _benchForm = new BenchForm(_launch, snap.Host, snap.Port, snap.IsLlamaFamily, snap.Display,
            snap.ModelDisplay, _cfg.Current.Benchmark, _cfg.AppRoot, LogBox.Lines, _kvCapacity, snap.ApiKey);
        _benchForm.Notify += (title, body) => Ui(() => ShowBalloon(title, body));
        _benchFormGen = _benchRunGen;
        _benchForm.Show(this);
        SetStatus("测速窗口已打开");
    }

    // ---------------- 性能监控（独立窗口：电脑性能 + 实时 tok/s / draft 命中）----------------
    private void OnMonitorClick(object? s, EventArgs e)
    {
        // 与「测速」不同：面板不依赖服务，未启动时也照常看 CPU/内存/GPU（那正是它的一半用途）
        if (_monitorForm is { IsDisposed: false }) { _monitorForm.Show(); _monitorForm.Activate(); return; }

        // 引擎族决定解析哪一族实时格式串（gguf = llama.cpp 系 / ninfer = NInfer）；
        // 未启动时按当前下拉选中的引擎给，够用——面板起来后引擎重启也不换族（用户重开面板即可）。
        // 端点传的是取值函数而非值：引擎重启换端口后，面板下一次刷新就自己连到新服务，
        // 不用重开窗（测速窗的教训见 OnBenchClick 里那段 CloseForRecreate 注释）。
        _monitorForm = new MonitorForm(_launch, _selEngine?.IsLlamaFamily ?? true,
            _selEngine?.Display ?? "未选择引擎", LogBox.Lines,
            () => _benchSnapshot is { } bs ? (bs.Host, bs.Port, bs.ApiKey) : null,
            _ui, _cfg.AppRoot);
        _monitorForm.Show(this);
        SetStatus("性能面板已打开");
    }

    // ---------------- 网页对话（用系统浏览器打开引擎自带的 WebUI）----------------
    private void OnWebClick(object? s, EventArgs e)
    {
        if (!_launch.IsRunning) { SetStatus("请先启动服务再打开网页对话"); return; }
        // 与测速同源：地址取**启动那一刻**的快照，不现读下拉 —— 运行期改选只影响下一次启动
        if (_benchSnapshot == null) { SetStatus("启动参数里没有 --host/--port，无法确定网页地址", CWarn); return; }
        var url = LaunchProbe.WebUiUrl(_benchSnapshot.Value.Host, _benchSnapshot.Value.Port);
        try
        {
            // UseShellExecute 交给系统默认浏览器（与「打开参数文件」同一套做法）。
            // 不判服务是否已就绪就打开：探活只是状态行的提示，进程可能还在加载权重，
            // 此时浏览器会报连不上，刷新即可 —— 不为此多存一份就绪状态。
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            SetStatus($"已打开网页对话（{url}）");
        }
        catch (Exception ex) { SetStatus($"打不开浏览器：{ex.Message}", CWarn); }
    }

    /// <summary>启动后等待服务真正可连：端口能连上即算就绪。**只更新状态行，不改变任何可用性判定**——
    /// 两个引擎的健康端点未实测，探活失败不能当成启动失败（进程可能只是还在加载权重）。
    /// 代数比对保证：期间又启动了一代 / 已停止时，这条晚到的结论直接丢弃。</summary>
    private async Task ProbeReadyAsync(string host, int port, long gen)
    {
        var addr = System.Net.IPAddress.TryParse(host, out var ip) ? ip : System.Net.IPAddress.Loopback;
        var ok   = false;
        for (var i = 0; i < 30 && !ok; i++)            // 最多 30×1s = 30s
        {
            if (gen != _benchRunGen || !_launch.IsRunning) return;
            using (var c = new System.Net.Sockets.TcpClient())
            {
                try
                {
                    var t = c.ConnectAsync(addr, port);
                    if (await Task.WhenAny(t, Task.Delay(600)) == t)
                    {
                        await t;   // 必须 await：否则被拒的连接会把异常留成 unobserved
                        ok = true;
                    }
                }
                catch { ok = false; }
            }
            if (!ok) await Task.Delay(1000);
        }

        Ui(() =>
        {
            if (gen != _benchRunGen || !_launch.IsRunning) return;
            if (ok)
            {
                SetStatus($"服务已就绪（{host}:{port}）", COk);
                // 启动气泡说的是「正在加载…」，就绪这条是它的收尾 —— 同样只在看不见主窗时才发
                if (MainWindowOutOfSight) ShowBalloon("服务已就绪", $"{host}:{port} 已可连接");
            }
            else SetStatus($"服务 30 秒内未响应（{host}:{port}），可能仍在加载模型", CWarn);
        });
    }

    // ---------------- 全局状态 ----------------

    /// <summary>按引擎的真实运行状态刷新按钮与状态灯。
    /// 不再接收调用方传入的 running：那个形参与 <c>_launch.IsRunning</c> 恒等
    /// （Start 返回 true 时 _proc 已置位），是死参数。</summary>
    private void SetRunning()
    {
        var busy = _launch.IsRunning;
        var ready = !busy && _selEngine != null && _selModel != null;
        // 「启动服务」不置灰，改手动降级背色/字色：SetColorMode(Dark) 下系统禁用态文字是近黑
        // （#070a0c 压 Surface 仅 1.15），看起来像渲染坏了 —— 与「停止/测速」用 ForeColor 表示
        // 不可用是同一套做法。Start 自身有「已有引擎在运行」守卫，OnStartClick 首行也有空选守卫。
        StartBtn.BackColor = ready ? StartBg : Surface;
        StartBtn.ForeColor = ready ? Color.White : DimC;
        // 「停止」故意不置灰：禁用态文字不可读（见 OnStopClick），未运行时由 _stopping/IsRunning 守成 no-op。
        // 改用灰色文字表示「当前没有可停的服务」，读得出且不抢眼（#8b94a3 压在 #171b22 上 ≈5.6:1）。
        StopBtn.ForeColor = busy ? RedC : DimC;
        // 「测速」同理：服务未运行时灰字提示不可用（点下去会被 OnBenchClick 拦下）
        BenchBtn.ForeColor = busy ? TextC : DimC;
        // 「网页对话」与测速同一档：还多一个条件 —— 启动参数里没 host/port 时不知道开哪个地址
        WebBtn.ForeColor = busy && _benchSnapshot != null ? TextC : DimC;
        SetDot(busy ? COk : DimC);

        // 托盘动态项跟着走：文字说清点下去会发生什么，不可用时置灰（ToolStripMenuItem 的
        // 禁用态是灰字、读得出，不像 Flat 按钮那样近乎全黑 —— 所以这里可以放心 Enabled=false）
        if (_trayToggle != null)
        {
            _trayToggle.Text    = busy ? "停止模型" : "启动模型";
            _trayToggle.Enabled = busy || (_selEngine != null && _selModel != null);
        }
        // 托盘里这个项只对应**正在跑的服务**：没在跑、或不知道 host/port 就置灰
        if (_trayWeb != null) _trayWeb.Enabled = busy && _benchSnapshot != null;

        UpdateTitle();
    }

    /// <summary>标题栏与托盘提示带上**正在运行**的模型名。
    /// 运行期两个下拉不禁用，改选后界面各处说的都是「下次启动」；标题若只说「本地大模型启动器」，
    /// 切到别的窗口/缩进托盘后就再也认不出跑的是哪个模型（原先只有 _benchSnapshot 知道）。
    /// 未运行时回到基础标题，不留上一次的名字。</summary>
    private void UpdateTitle()
    {
        var running = _launch.IsRunning ? _runningModelDisplay : null;
        var title = running == null ? BaseTitle : $"{BaseTitle} — {running}";
        Text = title;
        if (_trayIcon != null) _trayIcon.Text = title;
    }

    private const string BaseTitle = "本地大模型启动器";

    // ---------------- 指标条读数 ----------------
    private const string Dash = "—";

    /// <summary>读数「还算实时」的窗口。**新鲜度不说明「多久以前」**：生成停下后 tok/s 就停在最后一次读数上，
    /// 光判 Freshness 会让那个数一直亮着冒充实时。过了这个窗口一律「—」，与监控窗的 StaleAfter 同一口径。</summary>
    private static readonly TimeSpan MetricStaleAfter = TimeSpan.FromSeconds(6);

    /// <summary>每秒把日志里解析到的三个数刷到指标条。**读不到一律显示「—」**，不用 0 顶替
    /// （0 tok/s 与「这次请求还没报数」是两件事）。完整 16 格读数（显存/温度/PCIe/磁盘）仍在「性能监控」窗。</summary>
    private void UpdateMetrics()
    {
        if (IsDisposed || !IsHandleCreated) return;

        double? tps, pf, draft;
        LiveGenParser.Freshness ft, fp, fd;
        DateTime tpsAt, pfAt;
        lock (_liveGate)
        {
            tps   = _live.TokSPerSec;         ft   = _live.TokSFreshness;   tpsAt = _live.TokSAt;
            pf    = _live.PrefillTokSPerSec;  fp   = _live.PrefillFreshness;
            draft = _live.DraftPct;           fd   = _live.DraftFreshness;
            pfAt  = _live.PrefillAt;          // draft 与 prefill 同一行到达，解析器只有这一个时刻
        }

        // 未运行时不看解析器的残留：上一次运行的最后一行可能还躺在里面。
        var running = _launch.IsRunning;
        var now     = DateTime.Now;
        var tpsOk   = running && ft == LiveGenParser.Freshness.Live && now - tpsAt <= MetricStaleAfter;
        var pfOk    = running && fp != LiveGenParser.Freshness.None && now - pfAt <= MetricStaleAfter;
        var draftOk = running && fd != LiveGenParser.Freshness.None && now - pfAt <= MetricStaleAfter;

        SetMetric(MTpsV,   tpsOk   && tps   is { } a ? $"{a:0.0} tok/s" : Dash);
        SetMetric(MPfV,    pfOk    && pf    is { } b ? $"{b:0.0} tok/s" : Dash);
        SetMetric(MDraftV, draftOk && draft is { } c ? $"{c:0} %" : Dash);
    }

    private static void SetMetric(Label lbl, string text)
    {
        if (lbl.Text == text) return;      // 值没变就不碰控件：每秒一次 SetText 会白引一次重绘
        lbl.Text = text;
        lbl.ForeColor = text == Dash ? DimC : COk;
    }

    /// <summary>卡片所需的三项元信息一次取全：格式、大小、参数档数。
    /// 顺手把 SizeBytes / Modified 回填进 Model —— 参数卡的「大小」行与显存预检都要用，
    /// 在这里填过，选中时就不必再读一次盘（原实现是在 OnModelChanged 里惰性 stat）。</summary>
    private ModelCardStrip.Card BuildCard(Model m)
    {
        long bytes = -1;
        try
        {
            var fi = new FileInfo(m.Path);
            if (fi.Exists) { bytes = fi.Length; m.SizeBytes = bytes; m.Modified = fi.LastWriteTime; }
        }
        catch { /* 取不到就显示「—」，参数卡少一行而已 —— 不为一次 stat 失败拦住整个列表 */ }

        var tiers = 1 + CountPresetTiers(m.Path);
        var dir   = _cfg.Current.ModelDir;
        var rel   = dir.Length > 0 && m.Path.StartsWith(dir, StringComparison.OrdinalIgnoreCase)
            ? m.Path[dir.Length..].TrimStart('\\', '/')
            : string.Empty;
        // 标题 = **文件名**，副标题 = **子目录**：真实仓库里模型多在子目录下
        // （models\Qwen3.8-27B\kvmem_ninfer\xxx.ninfer），若标题直接用相对路径，
        // 一是跟副标题重复、二是长名从右往左被截掉，几张卡只剩相同的前缀（区分全在被截掉那段）。
        // 模型就在 模型目录 根下时子目录为空串，那条小字不占位；完整路径在 ToolTip 里。
        var slash = rel.LastIndexOfAny(new[] { '\\', '/' });
        var sub   = slash > 0 ? rel[..slash] : string.Empty;

        return new ModelCardStrip.Card(
            Path.GetFileNameWithoutExtension(m.Path),
            sub,
            "." + (_selEngine?.ModelFormat ?? string.Empty),
            bytes < 0 ? Dash : FormatSize(bytes),
            tiers,
            m.Path + (tiers > 1 ? $"\n{tiers} 套参数：默认档 + {tiers - 1} 个预设档" : "\n只有默认档（模型同名 .txt）"));
    }

    /// <summary>该模型有几个预设档（不含默认档）。与 FillPresets 用同一条命名约定
    /// （`模型名.档名.txt`），但不共用代码：这里只要个数、那里要档名与排序。</summary>
    private static int CountPresetTiers(string modelPath)
    {
        try
        {
            var baseName = Path.GetFileNameWithoutExtension(modelPath);
            var dir = Path.GetDirectoryName(modelPath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
            return Directory.GetFiles(dir, baseName + ".*.txt").Length;
        }
        catch { return 0; }
    }

    private static string FormatSize(long bytes)
    {
        // 1 MB 以下按 KB：strata 这类引擎的"模型文件"只是几百字节到几 KB 的描述符，
        // 一律按 MB 取整会显示成 "0 MB"，看着像没读到文件。
        if (bytes < 1048576) return $"{bytes / 1024.0:0.#} KB";
        var gb = bytes / 1073741824.0;
        return gb >= 1 ? $"{gb:0.00} GB" : $"{bytes / 1048576.0:0} MB";
    }

    // ---------------- 参数串三色 ----------------
    // 开关用蓝（与绿=路径、BodyC=值三档区分）；BodyC 与绿都是既有常量，蓝色是本项新加的：
    // 四色日志里已经用了绿/黄/红，「开关」需要与「值」拉开但不能撞上任何级别色。
    private static readonly Color ArgFlagC = Color.FromArgb(159, 208, 255);

    /// <summary>把参数串里的每个 token 按类上色（开关 / 路径 / 值）。
    /// 只改 SelectionColor，不改文本 —— 复制、导出、启动传给引擎的都是原文。</summary>
    private void ColorArgs(IReadOnlyList<string> args)
    {
        var text = string.Join(" ", args);
        if (text.Length == 0) return;

        // 必须从「参数文件:」之后开始找：同一串 token 在首行「将执行」里已经出现过一次
        // （预览 = exe + 同一个参数列表）。直接全串查找会命中最上面那行，
        // 结果是元信息行被染色、真正的参数段反而还是 BodyC。
        var anchor = ParamBox.Text.IndexOf("参数文件:", StringComparison.Ordinal);
        var start  = anchor < 0 ? -1 : ParamBox.Text.IndexOf(text, anchor + 5, StringComparison.Ordinal);
        if (start < 0) return;   // 找不到（例如正文被换行拆开）就整段保持 BodyC，不算错

        var pos = 0;
        foreach (var tok in args)
        {
            var at = text.IndexOf(tok, pos, StringComparison.Ordinal);
            if (at < 0) break;
            ParamBox.Select(start + at, tok.Length);
            ParamBox.SelectionColor = IsFlag(tok) ? ArgFlagC : LooksLikePath(tok) ? GreenC : BodyC;
            pos = at + tok.Length;
        }

        ParamBox.Select(0, 0);   // 收起选区：只读框也会把选区画成高亮
    }

    /// <summary>是不是开关。必须排除 \`-1\` 这类**负数值**（测速/种子参数里很常见）：
    /// 只看首字符会把 \`--seed -1\` 的 \`-1\` 也染成蓝色开关。</summary>
    private static bool IsFlag(string tok) =>
        tok.Length > 1 && tok[0] == '-' && (char.IsLetter(tok[1]) || tok[1] == '-');

    private static bool LooksLikePath(string tok) =>
        tok.Contains('\\') || tok.Contains('/') || (tok.Length > 1 && tok[1] == ':');

    // ---------------- 模型卡片条（替代原模型下拉）----------------
    /// <summary>一排横向卡片（横向滚轮 / ←→ 翻）。为什么不用下拉：下拉只给一个名字，
    /// 而「这个 .ninfer 属于哪个引擎、多大、有几套参数」得点开再逐个看 —— 卡片把这三项放在
    /// **点下去之前**，选错引擎/模型这类错误在点下去之前就能发现。
    /// 嵌套在 MainForm 内：直接复用 Designer 的调色板与字体常量，不另造一份副本。</summary>
    private sealed class ModelCardStrip : Panel
    {
        internal sealed record Card(string Title, string Sub, string Format, string Size, int Tiers, string Tip);

        private const int CardW = 236;
        private const int CardH = 72;
        private const int Gap   = 8;
        private const int PadX  = 16;
        private const int PadY  = 6;

        private readonly List<Card> _cards = new();
        private readonly ToolTip _tip = new() { InitialDelay = 500 };
        private int _sel = -1, _hover = -1, _scroll;

        // 下面的常量全按 96 DPI 写。窗体的 AutoScaleMode.Dpi 只缩控件几何，缩不到自绘内容，
        // 而字体（pt）是 GDI+ 按实际 DPI 渲染的 —— 不换算就是「字变大、卡片不变大」，
        // 150%/200% 下卡片里的字会被裁掉。绘制与命中判定都过一遍 Px。
        private float K => DeviceDpi / 96f;
        private int Px(int v) => (int)Math.Round(v * K);

        internal event EventHandler? SelectedIndexChanged;

        internal ModelCardStrip()
        {
            // UserPaint 才走 OnPaint，DoubleBuffer 防滚动/悬停时闪
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.Selectable, true);
            TabStop   = true;
            BackColor = FormBg;      // 与外层同色：卡片之间露出的就是窗体底色
            Enabled   = false;       // 没卡片时不接受焦点 / 键盘
            // 自绘控件对屏幕阅读器是完全不透明的：给一条固定的名字/角色，否则读屏只报「面板」（UI 评审 S2）。
            AccessibleName = "模型列表";
            AccessibleRole = AccessibleRole.List;
        }

        /// <summary>没有卡片时显示的一行字（没选引擎 / 该引擎下没模型 —— 两种情况说法不同）。
        /// 它和 SelectedIndex 都只在代码里设：对设计器隐藏，否则 WinForms 分析器要求给出序列化方式（WFO1000）。</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal string EmptyText { get; set; } = "先选择引擎";

        internal int Count => _cards.Count;
        internal Card? Selected => _sel >= 0 && _sel < _cards.Count ? _cards[_sel] : null;

        internal void SetCards(IEnumerable<Card> cards)
        {
            _cards.Clear();
            _cards.AddRange(cards);
            _scroll  = 0;
            _sel     = -1;      // 列表整体换过：旧下标对新列表没有意义，一律全不选（要还原由 RestoreSelection 再点一次）
            Enabled  = _cards.Count > 0;
            Invalidate();
        }

        internal void Clear()
        {
            _cards.Clear();
            _sel = -1; _hover = -1; _scroll = 0;
            Enabled = false;
            Invalidate();
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal int SelectedIndex
        {
            get => _sel;
            set
            {
                var v = value >= 0 && value < _cards.Count ? value : -1;
                if (v == _sel) return;      // 同值不触发：重扫回填时不必白读一遍参数
                _sel = v;
                EnsureVisible();
                Invalidate();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private int ContentW
        {
            get
            {
                var n = _cards.Count;
                return Px(PadX) * 2 + n * Px(CardW) + Math.Max(0, n - 1) * Px(Gap);
            }
        }

        private void ClampScroll() => _scroll = Math.Max(0, Math.Min(_scroll, Math.Max(0, ContentW - Width)));

        /// <summary>面板是 Anchor=Left|Right，窗口一拉宽夹取范围就变了 —— 不重夹的话 _scroll 会停在
        /// 一个现在超范围的值上：左端几张卡被推到屏幕外，而滚动条因「内容不再溢出」已经收起，
        /// 鼠标就没有任何回去的路（只有键盘的 EnsureVisible 还能救）。跨屏改 DPI 同理（Px 全变）。</summary>
        protected override void OnSizeChanged(EventArgs e)
        {
            ClampScroll();
            Invalidate();
            base.OnSizeChanged(e);
        }

        /// <summary>键盘选中后把卡滚进可视区（←→ 到头时不会走出屏幕）。</summary>
        private void EnsureVisible()
        {
            if (_sel < 0) return;
            var cw = Px(CardW);
            var x  = Px(PadX) + _sel * (cw + Px(Gap));
            if (x < _scroll) _scroll = x;
            else if (x + cw > _scroll + Width) _scroll = x + cw - Width;
            ClampScroll();
        }

        private int HitTest(int x)
        {
            var raw = x + _scroll - Px(PadX);
            if (raw < 0) return -1;
            var step = Px(CardW) + Px(Gap);
            var i = raw / step;
            return i < _cards.Count && raw % step <= Px(CardW) ? i : -1;   // 落在卡片间隙 = 没命中
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            // 横向滚：一格 120 → 约半张卡。竖向滚轮在这里没有别的含义（卡片条只有一行）。
            if (ContentW > Width) { _scroll -= (int)Math.Round(e.Delta * K); ClampScroll(); Invalidate(); }
            base.OnMouseWheel(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var hit = HitTest(e.X);
            if (hit != _hover)
            {
                _hover = hit;
                _tip.SetToolTip(this, hit >= 0 ? _cards[hit].Tip : string.Empty);   // 全路径只在悬停里给
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();                       // 先拿焦点：拿到后 ←→ / Home / End 才能用
            var hit = HitTest(e.X);
            if (hit >= 0) SelectedIndex = hit;
            base.OnMouseDown(e);
        }

        // 方向键会被父容器当焦点导航吃掉，必须先声明为输入键
        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Left or Keys.Right or Keys.Home or Keys.End || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_cards.Count > 0)
            {
                switch (e.KeyCode)
                {
                    case Keys.Left:  SelectedIndex = _sel <= 0 ? 0 : _sel - 1; e.Handled = true; break;
                    case Keys.Right: SelectedIndex = _sel < 0 ? 0 : Math.Min(_cards.Count - 1, _sel + 1); e.Handled = true; break;
                    case Keys.Home:  SelectedIndex = 0; e.Handled = true; break;
                    case Keys.End:   SelectedIndex = _cards.Count - 1; e.Handled = true; break;
                }
            }
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e)  { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(FormBg);

            if (_cards.Count == 0)
            {
                using var empty = new SolidBrush(DimC);
                g.DrawString(EmptyText, UiFont, empty, Px(PadX), Px(PadY + 22));
                return;
            }

            var cw  = Px(CardW);
            // 焦点在整条面板上（TabStop），所以得自己指出「当前是哪张卡」：没选中时算第一张，
            // 与 OnKeyDown 里 Right 键从 -1 起跳到 0 的口径一致。
            var cur = _sel >= 0 ? _sel : 0;
            for (var i = 0; i < _cards.Count; i++)
            {
                var x = Px(PadX) + i * (cw + Px(Gap)) - _scroll;
                if (x + cw < 0 || x > Width) continue;           // 滚出可视区的不画（模型多时省一半绘制）
                var r = new Rectangle(x, Px(PadY), cw, Px(CardH));
                DrawCard(g, _cards[i], r, i == _sel, i == _hover);
                // UI 评审 S2：原先 OnGotFocus 只 Invalidate，画面没有任何变化 —— Tab 进来后
                // 用户看不出焦点在卡片条上（WCAG 2.4.7 不达标）。
                if (Focused && i == cur) DrawFocusRing(g, r);
            }

            DrawScrollBar(g);
        }

        private void DrawCard(Graphics g, Card card, Rectangle r, bool selected, bool hover)
        {
            using (var path = Rounded(r, 6))
            using (var bg = new SolidBrush(selected || hover ? Raise : Surface))
            using (var bd = new Pen(selected ? GreenC : BorderC))
            {
                g.FillPath(bg, path);
                g.DrawPath(bd, path);
            }

            // 选中再加一条左侧 3px 绿条：只靠边框色区分，在 125% DPI 下几乎看不出来。
            if (selected)
                using (var bar = new SolidBrush(GreenC))
                    g.FillRectangle(bar, r.X + 1, r.Y + 1, Px(3), r.Height - 2);

            var pad  = Px(12);
            var tx   = r.X + pad;
            var tw   = r.Width - pad * 2;
            using (var b = new SolidBrush(selected ? TextC : BodyC))
                g.DrawString(card.Title, MidBoldFont, b, new RectangleF(tx, r.Y + Px(8), tw, Px(18)), Ellipsis);
            // 副标题只在有子目录时才有意义（同目录的模型，副标题就是文件名的重复）；
            // 空串时 DrawString 画不出任何东西，正好。
            using (var b = new SolidBrush(DimC))
                g.DrawString(card.Sub, UiFont, b, new RectangleF(tx, r.Y + Px(27), tw, Px(15)), Ellipsis);

            // 底部一行：格式徽章 + 大小 + 右对齐档数
            var fy = r.Y + Px(47);
            var fw = (int)Math.Ceiling(g.MeasureString(card.Format, MonoSmFont).Width) + Px(12);
            using (var path = Rounded(new Rectangle(tx, fy, fw, Px(18)), Px(4)))
            using (var bd = new Pen(BorderStrong)) g.DrawPath(bd, path);
            using (var b = new SolidBrush(GreenC))
                g.DrawString(card.Format, MonoSmFont, b, new PointF(tx + Px(6), fy + Px(1)));
            using (var b = new SolidBrush(BodyC))
                g.DrawString(card.Size, MonoSmFont, b, new PointF(tx + fw + Px(10), fy + Px(1)));

            var tier  = card.Tiers > 1 ? $"{card.Tiers} 档参数" : "仅默认档";
            var tierW = g.MeasureString(tier, UiFont).Width;
            using (var b = new SolidBrush(DimC))
                g.DrawString(tier, UiFont, b, new PointF(r.Right - pad - tierW, fy + Px(2)));
        }

        /// <summary>焦点圈画在卡片**外侧** 2px：卡片自身已有 1px 边框和选中时的 3px 绿条，
        /// 圈套在里头会和它们糊成一团。近白色 1px，与选中绿/悬停底都不撞色。</summary>
        private void DrawFocusRing(Graphics g, Rectangle r)
        {
            using var path = Rounded(Rectangle.Inflate(r, Px(2), Px(2)), Px(7));
            using var pen  = new Pen(TextC);
            g.DrawPath(pen, path);
        }

        private void DrawScrollBar(Graphics g)
        {
            if (ContentW <= Width) return;
            var h = Px(3);
            var y = Height - Px(4);
            using (var tb = new SolidBrush(BorderC)) g.FillRectangle(tb, new Rectangle(0, y, Width, h));
            var thumbW    = Math.Max(Px(24), (int)((double)Width * Width / ContentW));
            var maxScroll = Math.Max(1, ContentW - Width);
            var thumbX    = (int)((Width - thumbW) * ((double)_scroll / maxScroll));
            using var hb = new SolidBrush(BorderStrong);
            g.FillRectangle(hb, new Rectangle(thumbX, y, thumbW, h));
        }

        private static readonly StringFormat Ellipsis = new(StringFormatFlags.NoWrap)
        { Trimming = StringTrimming.EllipsisCharacter, Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near };

        private static GraphicsPath Rounded(Rectangle r, int radius)
        {
            var d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    /// <summary>状态灯与托盘图标**一次设色同步两处**：主窗缩进托盘后，托盘图标就是状态灯本身，
    /// 两者各写一套必然漂移。色值即状态（与 StatusDot 现有口径一致）：绿=运行、黄=启动中、红=失败、灰=未运行。
    /// 图标是 IconService 的静态实例，换引用不新建 GDI 句柄。</summary>
    private void SetDot(Color color)
    {
        StatusDot.ForeColor = color;
        if (_trayIcon != null)
            _trayIcon.Icon = color == COk   ? IconService.TrayRun
                           : color == CWarn ? IconService.TrayWarn
                           : color == CErr  ? IconService.TrayError
                           : IconService.TrayIdle;
    }

    /// <summary>状态文字默认灰（提示类文案）；强调型状态用带色重载——过渡黄、运行绿、失败红。
    /// 原先文字恒灰、只有圆点变色，运行中/启动失败都得靠圆点间接读。</summary>
    private void SetStatus(string text) => SetStatus(text, DimC);

    private void SetStatus(string text, Color color)
    {
        // 配置/引擎类警告常驻：RefreshAll 写下的警告原先会被后续 SetStatus（选引擎、启动中、运行中…）
        // 直接盖掉，界面上再也看不到。这里把它压成前缀徽标 + ToolTip 全文，状态色仍归调用方。
        var warn = _cfgWarnText.Length > 0;
        StatusLbl.Text = warn ? $"⚠ {_warnCount} 项配置警告 · {text}" : text;
        StatusLbl.ForeColor = color;
        // 全文既在 ToolTip 里、也能点开（UI 评审 S4）：只挂 ToolTip 的话鼠标不悬停就看不到
        // 到底哪几项出了问题，而状态行本身被 AutoEllipsis 截断。
        StatusLbl.Cursor = warn ? Cursors.Hand : Cursors.Default;
        StatusTip.SetToolTip(StatusLbl, warn ? _cfgWarnText + "\n\n当前状态：" + text : text);
    }

    /// <summary>配置警告全文：与状态行 ToolTip 同一份 _cfgWarnText，避免两处各写一套。</summary>
    private void ShowConfigWarnings()
    {
        if (_cfgWarnText.Length == 0) return;
        MessageBox.Show(this, _cfgWarnText, $"{_warnCount} 项配置警告", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>把动作切回 UI 线程（事件来自后台线程）。语义见 <see cref="UiThread.Post"/>。</summary>
    private void Ui(Action action) => UiThread.Post(this, action);

    // ---------------- 日志 / 退出（**后台线程 → Ui()**）----------------
    private void OnEngineLogLine(long runId, string line)
    {
        if (runId != _launch.CurrentRunId) return;
        OnLogLine(line);
    }

    private void OnLogLine(string line)
    {
        // 落盘留在**调用线程**（LauncherService 的后台线程）做：UI 线程不必等磁盘。
        // LogFile 内部加锁，且 AutoFlush —— 引擎崩溃时不丢最后几行，正是最想看的那几行。
        _logFile.Write(line);
        // 实时读数在**调用线程**喂（引擎后台线程）：正则在后台跑，UI 线程每秒只取一次快照。
        lock (_liveGate) _live.Feed(line);
        var color = LogClassify.Classify(line);   // 分级只算一次：过滤与着色共用同一个结果
        Ui(() =>
        {
            // KV 池容量在启动期打一次（capacity 行），之后可能被 2000 行裁切或「清空」冲掉，
            // 所以**边收边解析**并常驻。解析到了就不再重试（每行一次正则可接受，但没必要）。
            if (_kvCapacity == null)
                _kvCapacity = BenchmarkService.ParseKvCapacity(new[] { line });

            // 缓冲始终留原文（最近 MaxUiLogLines 行）：过滤只是不往面板里画，
            // 切回「全部等级」时这些行原样回来 —— 所以不能像旧实现那样直接丢掉颜色算完的行。
            _logLines.Add((line, color));
            if (_logLines.Count > MaxUiLogLines)
            {
                // 裁掉最旧一段后重画一次（每 200 行触发一次，摊还成本可忽略）。
                // 旧实现是逐行原生 Select+SelectedText="" 删除，在「过滤后可见行与缓冲不同步」时
                // 行号对不上，故选重画这条唯一不会错的口径。
                _logLines.RemoveRange(0, Math.Min(LogTrimChunk, _logLines.Count));
                RebuildLog();
            }

            if (PassFilter(color)) AppendRendered(_logLines.Count - 1);
            if (_logLineCount > 0) LogHintLbl.Visible = false;   // 有内容了，撤掉空态提示
            LogBox.SelectionStart = LogBox.TextLength;
            LogBox.ScrollToCaret();
        });
    }

    /// <summary>当前等级过滤是否放行这一行。错误行在任何档位都可见（跳错误行依赖这一点）。</summary>
    private bool PassFilter(Color color) => _logFilter switch
    {
        1 => color == LogClassify.Warn || color == LogClassify.Err,
        2 => color == LogClassify.Err,
        _ => true,
    };

    /// <summary>把缓冲里第 bufIdx 行追加到面板末尾（带分级色与左内边距，参数卡/日志井同一条边距）。</summary>
    private void AppendRendered(int bufIdx)
    {
        var (line, color) = _logLines[bufIdx];
        // 左内边距：LogBox 与 ParamBox 同为满宽井（Location.X = 0），不加就贴着窗体左缘（x=12），
        // 比标题「运行日志」（x=34）还靠左。缩进是**段落**格式，新追加的行不会自动继承上面
        // 设置过的那次缩进，所以必须逐行设 —— 与 SelectionColor 同一个位置、同一个道理。
        LogBox.SelectionStart  = LogBox.TextLength;
        LogBox.SelectionColor  = color;
        LogBox.SelectionIndent = LogBox.LogicalToDeviceUnits(16);
        LogBox.AppendText(line + Environment.NewLine);
        _logView.Add(bufIdx);                 // 可见行号 → 缓冲下标，跳错误行靠它反查原文
        _logLineCount = _logView.Count;
    }

    /// <summary>按当前过滤重建面板。切换过滤、以及缓冲裁切后调用 —— 唯一的口径是「从缓冲重画」。</summary>
    private void RebuildLog()
    {
        LogBox.Clear();
        _logView.Clear();
        _logLineCount = 0;
        for (var i = 0; i < _logLines.Count; i++)
            if (PassFilter(_logLines[i].Color)) AppendRendered(i);
        LogHintLbl.Visible = _logView.Count == 0;
    }

    /// <summary>从当前位置往下跳下一条错误行，到底回绕；命中的行在日志里选中并滚到可见。</summary>
    private void OnLogErrClick(object? s, EventArgs e)
    {
        if (_logView.Count == 0) { SetStatus("日志里没有错误行", DimC); return; }

        var cur = Math.Max(0, LogBox.GetLineFromCharIndex(LogBox.SelectionStart));
        for (var i = cur + 1; i < _logView.Count; i++)
            if (_logLines[_logView[i]].Color == LogClassify.Err) { SelectLogLine(i, false); return; }
        for (var i = 0; i <= cur && i < _logView.Count; i++)
            if (_logLines[_logView[i]].Color == LogClassify.Err) { SelectLogLine(i, true); return; }

        SetStatus("日志里没有错误行", DimC);
    }

    private void SelectLogLine(int viewLine, bool wrapped)
    {
        var at = LogBox.GetFirstCharIndexFromLine(viewLine);
        if (at < 0) return;
        var text = _logLines[_logView[viewLine]].Line;
        LogBox.Select(at, text.Length);
        LogBox.ScrollToCaret();
        var head = text.Length > 60 ? text[..60] + "…" : text;
        SetStatus($"{(wrapped ? "已从头回绕到" : "定位到")}错误行 {viewLine + 1}/{_logView.Count}：{head}", CErr);
    }

    // ---------------- 复制命令 / 清空日志 ----------------
    private void OnCopyClick(object? s, EventArgs e)
    {
        if (_selEngine == null || _selModel == null) { SetStatus("未选择模型，无可复制的命令"); return; }

        ReloadParam();   // 与「启动」同源：复制的必须是将要执行的那条命令
        var plan = BuildCurrentPlan();
        if (plan == null) return;
        Clipboard.SetText(plan.DisplayCommand);
        CopyBtn.Text = "已复制 ✓";

        _copyTimer.Stop();   // 重复点击 = 重新计时（Stop+Start 才会重置倒数）
        _copyTimer.Start();
    }

    /// <summary>清空日志。必须同时归零行计数，否则下一次裁切会按过期的行号算错位置。</summary>
    private void ClearLog()
    {
        LogBox.Clear();
        _logLines.Clear();           // 缓冲一起清：否则「清空」后切一次过滤，旧行又会冒回来
        _logView.Clear();
        _logLineCount = 0;
        LogHintLbl.Visible = true;   // 回到空态提示
    }

    private void OnClearLogClick(object? s, EventArgs e) => ClearLog();

    // ---------------- 日志查找 / 导出 / 目录 ----------------
    /// <summary>回车或 F3 = 从当前位置往下找下一个；到底就回绕到开头。查找串为空不动作。
    /// 用 RichTextBox 原生 Find（区分大小写关闭），不必自己遍历文本。</summary>
    private void OnLogFindKeyDown(object? s, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter && e.KeyCode != Keys.F3) return;
        e.SuppressKeyPress = true;   // 否则 Enter 在 TextBox 里会响一声
        FindNextLog();
    }

    /// <summary>窗体级快捷键（KeyPreview=true）：Ctrl+F 把焦点送进查找框，F3 直接找下一个。
    /// 焦点在任何位置都生效 —— 焦点在日志正文里时也能按。</summary>
    private void OnMainKeyDown(object? s, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.F)
        {
            e.SuppressKeyPress = true;
            LogFindBox.Focus();
            LogFindBox.SelectAll();
        }
        else if (e.KeyCode == Keys.F3)
        {
            e.SuppressKeyPress = true;
            FindNextLog();
        }
    }

    private void FindNextLog()
    {
        var needle = LogFindBox.Text;
        if (needle.Length == 0) return;

        // 从选区末尾起找，才能「再按一次」跳到下一个而不是停在同一个；到底回绕。
        var from = LogBox.SelectionStart + LogBox.SelectionLength;
        var at = LogBox.Find(needle, from, RichTextBoxFinds.None);
        if (at < 0) at = LogBox.Find(needle, 0, RichTextBoxFinds.None);
        if (at < 0) { SetStatus($"日志中未找到「{needle}」", CWarn); return; }

        LogBox.Select(at, needle.Length);
        LogBox.ScrollToCaret();
        SetStatus($"已定位「{needle}」");
    }

    /// <summary>打开 logs/（历次启动的落盘副本）。还没启动过就没有这个目录 —— 退到程序根目录，
    /// 而不是弹一句「目录不存在」把人堵死（与「打开配置」同一处理）。</summary>
    private void OnOpenLogsClick()
    {
        var dir = Path.Combine(_cfg.AppRoot, "logs");
        OpenFolder(Directory.Exists(dir) ? dir : _cfg.AppRoot);
    }

    /// <summary>把 UI 里当前这份日志存成 .txt。注意它是**界面缓冲**（封顶 2000 行、可能被「清空」过），
    /// 与 logs/ 下历次启动的完整落盘副本不是一回事 —— 要完整历史请走「日志目录」。</summary>
    private void OnExportClick(object? s, EventArgs e)
    {
        if (LogBox.TextLength == 0) { SetStatus("日志为空，无可导出"); return; }

        using var dlg = new SaveFileDialog
        {
            Title = "导出运行日志",
            Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            FileName = $"llm-launcher-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
            InitialDirectory = Directory.Exists(Path.Combine(_cfg.AppRoot, "logs"))
                ? Path.Combine(_cfg.AppRoot, "logs") : _cfg.AppRoot
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            File.WriteAllText(dlg.FileName, LogBox.Text, new UTF8Encoding(false));
            SetStatus("已导出日志：" + dlg.FileName);
        }
        catch (Exception ex) { SetStatus("导出失败：" + ex.Message, CErr); }
    }

    // ---------------- 打开参数文件 ----------------
    private void OnOpenParamClick(object? s, EventArgs e)
    {
        if (_selModel == null) { SetStatus("请先选择模型"); return; }

        // 配置类引擎（strata）：模型文件本身就是参数文件，直接开它 —— 没有「新建同名 .txt」这一说
        // （那个 .txt 对这个引擎毫无意义：引擎参数在 json 的 args 里，见 Engine.ModelIsConfigFile）。
        // 走系统默认程序（用户要求：没有关联就让它弹「你要如何打开这个文件？」自己选，不指定软件）。
        if (_selEngine is { ModelIsConfigFile: true })
        {
            OpenFile(_selModel.Path, "参数文件");
            return;
        }

        // ParamPath 仅在「同名 .txt 存在」时非空，见 ModelService
        if (!_selModel.HasParamFile)
        {
            var want = Path.ChangeExtension(_selModel.Path, ".txt");
            SetStatus("该模型没有同名参数文件", CWarn);
            // 光给出路径没用：用户得自己一层层点进去把它建出来。直接给「打开所在文件夹」这一条出路。
            if (MessageBox.Show(
                    $"模型「{_selModel.Display}」没有同名参数文件，启动时将使用引擎默认参数。\n\n" +
                    $"如需自定义参数，请在该目录下新建：\n{Path.GetFileName(want)}\n\n是否打开所在文件夹？",
                    "无参数文件", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                OpenFolder(Path.GetDirectoryName(_selModel.Path));
            return;
        }

        OpenFile(_selModel.ParamPath, "参数文件");
    }

    /// <summary>用系统默认程序打开一个文件；失败只提示不抛。<paramref name="what"/> 只用于状态栏措辞。
    /// 没有文件关联时由 Windows 自己弹「你要如何打开这个文件？」—— 选什么由用户定，这里不指定软件。</summary>
    private void OpenFile(string path, string what)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            SetStatus($"已打开{what}：" + Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            SetStatus($"打开{what}失败：" + ex.Message, CErr);
            MessageBox.Show(ex.Message, "打开失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>在资源管理器里定位一个文件或目录；路径为空或打不开都只是提示，不抛。</summary>
    private void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        { SetStatus("目录不存在：" + path, CWarn); return; }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
            SetStatus("已打开：" + path);
        }
        catch (Exception ex) { SetStatus("打开目录失败：" + ex.Message, CErr); }
    }

    /// <summary>打开 config.json 所在目录（并选中 config.json）。缺配置 / exe 找不到 / 要增删引擎时，
    /// 警告只给了路径，用户得自己一层层点进去 —— 这条是那些警告的常驻出路。</summary>
    private void OnOpenConfigClick()
    {
        // 一次 explorer 调用就够：/select 会把目录打开并把文件高亮（再调一次 OpenFolder 只会多弹一个窗）
        if (File.Exists(_cfg.ConfigPath))
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_cfg.ConfigPath}\"") { UseShellExecute = true });
                SetStatus("已定位 config.json：" + _cfg.ConfigPath);
                return;
            }
            catch { /* 落到 OpenFolder */ }
        }
        OpenFolder(_cfg.AppRoot);
    }

    // ---------------- 环境变量 ----------------
    private void OnEnvClick(object? s, EventArgs e)    {
        if (_selModel == null) { SetStatus("请先选择模型"); return; }

        var edited = EnvDialog.Edit(this, _selModel.Display, _cfg.GetModelEnv(_selModel.Path));
        if (edited == null) return;                      // 取消

        var warningCount = _cfg.Warnings.Count;
        if (_cfg.SaveModelEnv(_selModel.Path, edited))
        {
            SetStatus($"已保存「{_selModel.Display}」的环境变量（{edited.Count} 条）");
            UpdateParamCard();                           // 参数卡立即反映新配置
            var migration = _cfg.Warnings.Skip(warningCount)
                .LastOrDefault(w => w.Contains("runtime-overrides.json", StringComparison.Ordinal));
            if (migration != null)
                MessageBox.Show(this, migration, "环境变量已迁移", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        else
        {
            var why = _cfg.Warnings.Count > 0 ? _cfg.Warnings[^1] : "未知错误";
            SetStatus("保存失败：" + why, CErr);
            MessageBox.Show(why, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OnEngineExited(long runId, int code, bool userRequested) => Ui(() =>
    {
        if (runId != _benchRunGen) return;
        _benchSnapshot = null;   // 进程已退出：口径快照随之作废（下次启动重新定格）
        _runningModelDisplay = null;
        SetRunning();
        // 引擎被 taskkill 时退出代码同样是 1，所以「主动停止」不能靠代码判定 —— 否则每次按
        // 「停止」都以红点 + 失败文案收场（实测 logs/ 全部 10 个日志退出码都是 1）。
        // 只有引擎自己退出且非 0 才是真失败信号。
        var failed = !userRequested && code != 0;
        if (failed) SetDot(CErr);
        SetStatus(userRequested ? "已停止（用户请求）"
                : failed       ? $"引擎异常退出（代码 {code}），详见日志"
                               : "引擎已退出（代码 0）",
                  failed ? CErr : DimC);

        // 缩在托盘时引擎崩了原先完全无感（状态行在看不见的窗口里）。只报用户没主动停的那次：
        // 主动停止在 OnStopClick 已经报过，再报一条是重复。
        if (!userRequested && MainWindowOutOfSight)
            ShowBalloon(failed ? "引擎异常退出" : "引擎已退出",
                        failed ? $"退出代码 {code}，详见日志目录" : "退出代码 0",
                        failed ? ToolTipIcon.Error : ToolTipIcon.Info);
    });
}
