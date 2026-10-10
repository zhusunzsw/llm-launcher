using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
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
    private int _benchRunGen;                  // 引擎启动代数：每次成功 Start 自增
    private int _benchFormGen;                 // 现测速窗创建时的启动代数；不一致 = 窗内口径已过期，须重建

    /// <summary>测速口径 = **启动那一刻**的引擎/模型/host/port 快照（null = 启动时没解析出 host/port，无法测速）。
    /// 不能在点「测速」时现读 _selEngine/_selModel：运行期两个下拉不禁用，改选后新建测速窗会把 B 的模型名
    /// 写进连着的 A 进程的数据行，而端口相同时完全静默 —— 与「看到的 = 执行的」直接冲突。</summary>
    private (string Name, string Display, string ModelDisplay, string Host, int Port, string? ApiKey)? _benchSnapshot;

    /// <summary>正在运行的模型显示名（标题栏/托盘用）。与 _benchSnapshot 分开：后者在参数里没写
    /// --host/--port 时恒为 null（无法测速），但引擎照样在跑，标题不能因此不显示模型名。</summary>
    private string? _runningModelDisplay;

    private List<Engine> _engines = new();
    private List<Model>  _models  = new();
    private Engine? _selEngine;
    private Model?  _selModel;
    private Param?  _selParam;
    private readonly System.Windows.Forms.Timer _copyTimer = new() { Interval = 1200 };
    private int _logLineCount;                // LogBox 当前行数：RichTextBox 没有内建行数上限，只能自己记账
    private bool _stopping;                   // 「停止」重入保护（替代 StopBtn.Enabled=false，原因见 OnStopClick）

    // 配置/引擎类警告（缺 config.json、exe 找不到…）：常驻状态栏前缀 + ToolTip 全文。
    // 不能只写一次就走了 —— 后续任何 SetStatus 都会把它盖掉，用户再也看不到。
    private string _cfgWarnText = string.Empty;
    private int    _warnCount;

    // ---------------- 托盘（关闭可选「缩小到托盘」，引擎继续运行）----------------
    private NotifyIcon? _trayIcon;
    private ToolStripMenuItem? _trayToggle;   // 动态项：未运行「启动模型」/ 运行中「停止模型」
    private bool _trayExit;   // true = 从托盘菜单点「退出」，真退出；false = 普通关窗

    // 日志分级配色（对应原型 B 风格）
    private static readonly Color CInfo = Color.FromArgb(154, 164, 178);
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
        ModelCb.SelectedIndexChanged  += (_, _) => OnModelChanged();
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
        KeyDown                       += OnMainKeyDown;

        // 「已复制 ✓」1.2 秒后还原。Timer 只在这里建一次（字段初始化），
        // 点多少次都只是重新计时，不再每点一次就 new 一个把旧的丢掉。
        _copyTimer.Tick += (_, _) =>
        {
            _copyTimer.Stop();
            if (!IsDisposed) CopyBtn.Text = "复制";
        };

        // 这两个事件在**后台线程**触发（见 docs/modules/launch.md），必须切回 UI 线程
        _launch.LogLine += OnLogLine;
        _launch.Exited  += OnEngineExited;

        BenchBtn.Click += OnBenchClick;
        MonitorBtn.Click += OnMonitorClick;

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

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("打开日志目录", null, (_, _) => OnOpenLogsClick());
        menu.Items.Add("打开 config.json", null, (_, _) => OnOpenConfigClick());

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("显示主窗口", null, (_, _) => ShowFromTray());
        menu.Items.Add("退出",       null, (_, _) => ExitFromTray());

        _trayIcon = new NotifyIcon
        {
            Text   = BaseTitle,   // 运行后由 UpdateTitle() 追加模型名
            Icon   = Icon ?? SystemIcons.Application,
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
        if (!_trayExit && e.CloseReason == CloseReason.UserClosing)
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

        if (!_launch.IsRunning) return;
        var r2 = MessageBox.Show("引擎仍在运行，退出将强制停止它。继续？", "确认退出",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r2 != DialogResult.Yes) { e.Cancel = true; return; }
        _launch.Stop();   // 不留孤儿进程（llama-server / ninfer-serve 会一直占显存）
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
        ModelCb.Items.Clear();
        ModelCb.Enabled = false;
        _selEngine = null; _selModel = null; _selParam = null;
        ParamBox.Clear();

        var warn = new List<string>();
        warn.AddRange(_cfg.Warnings);      // 缺 config.json / 解析失败
        warn.AddRange(_eng.Warnings);      // exe 找不到 / 命中多个
        if (_engines.Count == 0) warn.Add("未检测到任何可用引擎，请检查 config.json 的「引擎」节点。");

        // 回填放在写状态**之前**：回填会经 OnEngineChanged / OnModelChanged 级联，而它们
        // 各自会写自己的状态文案；警告存成常驻字段（见 SetStatus），不会被后续文案盖掉。
        RestoreSelection(prevEngineName, prevModelPath);

        _warnCount    = warn.Count;
        _cfgWarnText  = string.Join("\n", warn);
        SetStatus($"已加载 {_engines.Count} 个引擎", warn.Count > 0 ? CWarn : CDim);

        SetRunning();
    }

    /// <summary>重扫后按名字回填原选择。逐级赋 SelectedIndex，让既有的
    /// OnEngineChanged / OnModelChanged 照常级联刷新模型列表与参数卡，不另写一份逻辑。</summary>
    private void RestoreSelection(string? engineName, string? modelPath)
    {
        if (engineName == null) return;

        var ei = _engines.FindIndex(e => e.Name == engineName);
        if (ei < 0) return;                     // 该引擎已从 config.json 拿掉 → 保持未选
        EngineCb.SelectedIndex = ei;            // → OnEngineChanged：填 _models 与 ModelCb

        if (modelPath == null) return;

        var mi = _models.FindIndex(m => m.Path == modelPath);
        if (mi < 0) return;                     // 模型文件已不在 → 停在引擎级
        ModelCb.SelectedIndex = mi;             // → OnModelChanged：读参数、刷参数卡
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

    // ---------------- 选引擎 → 刷模型 ----------------
    private void OnEngineChanged()
    {
        _selEngine = EngineCb.SelectedIndex >= 0 ? _engines[EngineCb.SelectedIndex] : null;
        _selModel = null; _selParam = null;

        ModelCb.Items.Clear();
        ParamBox.Clear();

        _models = _selEngine == null
            ? new List<Model>()
            : _mod.GetModels(_cfg.Current.ModelDir, _selEngine);   // 传整个 Engine，不硬编码格式

        foreach (var m in _models) ModelCb.Items.Add(m.Display);
        ModelCb.SelectedIndex = -1;
        ModelCb.Enabled = _models.Count > 0;

        if (_selEngine == null)       SetStatus("请选择引擎");
        else if (_models.Count == 0)  SetStatus($"「{_selEngine.Display}」下未找到 *.{_selEngine.ModelFormat} 模型");
        else                          SetStatus($"「{_selEngine.Display}」：{_models.Count} 个模型");

        SetRunning();
    }

    // ---------------- 选模型 → 读参数 ----------------
    private void OnModelChanged()
    {
        _selModel = ModelCb.SelectedIndex >= 0 ? _models[ModelCb.SelectedIndex] : null;

        if (_selModel != null)
        {
            // 惰性取一次文件元信息（单个文件，切换选择时一次 stat，不扫目录）
            try
            {
                var fi = new FileInfo(_selModel.Path);
                if (fi.Exists) { _selModel.SizeBytes = fi.Length; _selModel.Modified = fi.LastWriteTime; }
            }
            catch { /* 取不到就留空，参数卡少显示一行而已 */ }
        }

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

    /// <summary>重读当前选中模型的同名 .txt 并刷新参数卡。**唯一的读取入口**：
    /// 选中模型、启动前各调一次。参数文件在记事本里改完就点「启动」是最常见的用法，
    /// 若只在选中模型时读一次，改完不重选模型就会用**旧参数**启动 ——
    /// 而确认框显示的也是旧命令，「看到的 = 执行的」在那一刻不成立。</summary>
    private void ReloadParam()
    {
        _selParam = _selEngine != null && _selModel != null
            ? _ps.Read(
                _selModel.ParamPath,          // 无同名 .txt 时为空 → 返回 HasFile = false
                _cfg.Current.ModelDir,
                _cfg.Current.TemplateDir,
                _selEngine)                   // 契约：整个 Engine（用于剔除 exe 名与模型参数）
            : null;

        UpdateParamCard();
    }

    private void UpdateParamCard()
    {
        if (_selModel == null) { ParamBox.Clear(); return; }

        var sb = new StringBuilder();

        // 「将执行」是点「启动服务」前唯一必须核对的一行 —— 放首屏，
        // 否则会被下面的参数明细挤到 168px 框的可视区之外（实测只看得见 1/7 内容）。
        // 运行中改选后必须点明：这行描述的是**下次启动**，不是正在跑的那个（下拉运行期不禁用）。
        var stale = _launch.IsRunning && _benchSnapshot is { } snap && snap.ModelDisplay != _selModel.Display;
        sb.AppendLine("将执行" + (stale ? "（重启后生效，当前运行的是另一个模型）" : string.Empty) + ": "
                      + (_selEngine == null ? string.Empty : LauncherService.Preview(_selEngine, _selModel, _selParam)));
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
            sb.AppendLine("（无同名 .txt → 启动时使用引擎默认参数）");
            sb.AppendLine(string.Join(" ", _selEngine?.DefaultArgs ?? new List<string>()));
        }

        // 模型环境变量（config.json「模型」节点，「环境变量」按钮编辑）——
        // 与启动时注入 LauncherService 的是同一份（GetModelEnv），保证"看到的 = 执行的"。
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

        // 首行「将执行」加粗提亮：它是启动前唯一必须核对的一行，要与下面的元数据/参数明细
        // 拉开层次（原先同色同字重，视线落不到真正要执行的命令上）。WordWrap 下命令行会折行，
        // 但按逻辑换行符取首行即可，折行处仍属同一段。
        var firstLineEnd = ParamBox.Text.IndexOf('\n');
        if (firstLineEnd > 0)
        {
            ParamBox.Select(0, firstLineEnd);
            ParamBox.SelectionFont  = CmdLineFont;
            ParamBox.SelectionColor = TextC;
            ParamBox.Select(0, 0);           // 收起选区：只读框也会把选区画成高亮
        }
    }

    // ---------------- 启动 / 停止 ----------------
    private void OnStartClick(object? s, EventArgs e)
    {
        if (_selEngine == null || _selModel == null) { SetStatus("请先选择引擎和模型"); return; }

        // 启动前重读一次 .txt：用户常在记事本里改完参数直接点「启动」，不重选模型。
        // 不重读的话下面确认框显示的、以及真正执行的都还是改之前的旧参数。
        ReloadParam();

        // 确认框里显示的就是真正要执行的命令与注入的环境变量：与 docs/modules/launch.md 的
        // BuildArgs 及 Start 里的 psi.Environment 同源，不另写一份
        var args   = _selParam is { HasFile: true } ? _selParam.Args : _selEngine.DefaultArgs;
        var hp     = FindHostPort(args);
        int? portOverride = null;
        if (hp is { } hpv && !IsPortFree(hpv.Host, hpv.Port))
        {
            var busy = OccupierOf(hpv.Port);
            var free = FindFreePort(hpv.Host, hpv.Port);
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
                portOverride = chosen;
                hp = (hpv.Host, chosen);
                args = LauncherService.BuildArgs(_selEngine, _selModel, _selParam, chosen);
            }
        }

        var cmd = LauncherService.Preview(_selEngine, _selModel, _selParam, portOverride);
        var src = _selParam is { HasFile: true } ? _selParam.SourceFile : "无同名 .txt → 引擎默认参数";
        var env = _cfg.GetModelEnv(_selModel.Path);

        var envNote = new StringBuilder();
        if (env.Count > 0)
        {
            envNote.AppendLine("环境变量（调起前等效 set）:");
            foreach (var kv in env) envNote.AppendLine("  " + kv.Key + "=" + kv.Value);
            envNote.AppendLine();
        }

        var portNote = portOverride is { } po ? $"⚠ 已改用端口 {po}（原端口被占用）\n\n" : string.Empty;

        var ans = MessageBox.Show(
            $"即将执行：\n\n{cmd}\n\n{envNote}参数来源：{src}\n\n{portNote}确认启动？",
            "确认启动", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (ans != DialogResult.Yes) return;

        ClearLog();
        _logFile.Begin(_cfg.AppRoot, _selEngine.Display);   // 一次启动一个日志文件
        if (_logFile.Path.Length > 0) OnLogLine("[日志] 本次输出的磁盘副本：" + _logFile.Path);
        StatusDot.ForeColor = CWarn;   // 启动中 → 黄
        SetStatus("正在启动…", CWarn);

        if (_launch.Start(_selEngine, _selModel, _selParam, env, out var err, portOverride))
        {
            _benchRunGen++;   // 新一代运行：旧测速窗（若有）固化的 host/port/模型/KV 池作废

            // 测速口径定格在**启动这一瞬**：此后用户改下拉不再影响已跑起来的服务，
            // 测速窗与 CSV 记录的永远是真正被启动的那个组合。
            // ponytail: 只认参数里的 --host/--port；.txt 没写就退化成「不可测速」（引擎自身默认端口不猜）
            _benchSnapshot = hp == null ? null
                : (_selEngine.Name, _selEngine.Display, _selModel.Display, hp.Value.Host, hp.Value.Port,
                   FindApiKey(args));
            _runningModelDisplay = _selModel.Display;

            SetRunning();
            SetStatus("运行中", COk);

            // 主窗缩在托盘/最小化时，启动成功的唯一反馈就是这条气泡（确认框点完就没了）
            if (MainWindowOutOfSight) ShowBalloon("已启动", $"「{_selModel.Display}」正在加载…");

            // 进程活着 ≠ 服务可连（加载 27B 期间可达数十秒），而「测速」按钮只要进程活就可用
            if (hp != null) _ = ProbeReadyAsync(hp.Value.Host, hp.Value.Port, _benchRunGen);
        }
        else
        {
            SetRunning();
            StatusDot.ForeColor = CErr;    // 启动失败 → 红，不再回落成「已停止」的灰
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
            await Task.Run(() => _launch.Stop());

            SetRunning();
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

        // LogBox.Lines：把引擎启动期日志（含 capacity 行）的快照带过去——测速窗后开，
        // 实时行只能收到之后的，capacity 靠这份历史解析 KV 池容量
        _benchForm = new BenchForm(_launch, snap.Host, snap.Port, snap.Name, snap.Display,
            snap.ModelDisplay, _cfg.Current.Benchmark, _cfg.AppRoot, LogBox.Lines, snap.ApiKey);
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
        var fmt = _selEngine?.ModelFormat ?? string.Empty;
        _monitorForm = new MonitorForm(_launch, fmt, _selEngine?.Display ?? "未选择引擎", LogBox.Lines);
        _monitorForm.Show(this);
        SetStatus("性能面板已打开");
    }

    /// <summary>从最终参数列表解析 --host/--port；找不到返回 null。</summary>
    private static (string Host, int Port)? FindHostPort(IReadOnlyList<string> args)
    {
        string? host = null;
        var port = 0;
        for (var i = 0; i + 1 < args.Count; i++)
        {
            if (args[i] == "--host") host = args[i + 1];
            else if (args[i] == "--port" && int.TryParse(args[i + 1], out var p)) port = p;
        }
        return host != null && port > 0 ? (host, port) : null;
    }

    /// <summary>从最终参数列表解析 <c>--api-key</c>，供测速请求带 Authorization 头。
    /// 引擎允许重复该 flag（多个 key 累加）与逗号分隔多 key（KVMem README「API keys are additive」），
    /// 客户端任选其一即可 —— 取最后一次出现的第一个 key。
    /// ponytail: 不解析 <c>--api-key-file</c>（读文件取 key）；现网模型 txt 只用 --api-key，
    /// 真有人用文件写法时在此处补 File.ReadAllLines 取首个非注释行即可。</summary>
    private static string? FindApiKey(IReadOnlyList<string> args)
    {
        string? key = null;
        for (var i = 0; i + 1 < args.Count; i++)
            if (args[i] == "--api-key")
                key = args[i + 1].Split(',')[0].Trim();

        return string.IsNullOrEmpty(key) ? null : key;
    }

    /// <summary>端口能不能 bind —— 比「进程在不在」更早、更准的启动前信号。
    /// 只做一次 try-listen 再立刻释放，不干扰真正要 bind 的子进程（时序上先于 Start）。
    /// ExclusiveAddressUse 显式置 true 只是消歧义（实测 .NET 下两种设置都会在已占用端口上抛
    /// SocketException，不存在「占用却 bind 成功」的误报）。</summary>
    private static bool IsPortFree(string host, int port)
    {
        try
        {
            var addr = System.Net.IPAddress.TryParse(host, out var ip)
                ? ip
                : System.Net.IPAddress.Loopback;
            var l = new System.Net.Sockets.TcpListener(addr, port) { ExclusiveAddressUse = true };
            l.Start();
            l.Stop();
            return true;
        }
        catch { return false; }   // 占用 / 权限 / 地址不可用：一律按「不空闲」提示
    }

    /// <summary>在 <paramref name="host"/> 上找一个空闲端口：从 <paramref name="from"/>+1 起试到 +50。
    /// 找不到返回 null（提示里就不提替代端口，绝不编一个可能也不空闲的号）。</summary>
    private static int? FindFreePort(string host, int from)
    {
        for (var p = from + 1; p <= from + 50 && p <= 65535; p++)
            if (IsPortFree(host, p)) return p;
        return null;
    }

    /// <summary>占用端口的进程名 + PID，用于提示里说清「谁占着」。取不到返回 null（不猜）。
    /// 用系统自带 netstat，不引新依赖；失败一律静默降级成「只知道被占」。
    /// ponytail: 只解析 IPv4/TCP（netstat -p TCP）；IPv6-only 监听会解析不到 → 返回 null，
    /// 提示退化成「端口被占用」不说占用者，不影响换端口这个主要动作。</summary>
    private static string? OccupierOf(int port)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName               = Path.Combine(Environment.SystemDirectory, "netstat.exe"),
                UseShellExecute        = false,
                CreateNoWindow         = true,
                RedirectStandardOutput = true,
            };
            psi.ArgumentList.Add("-ano");
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add("TCP");
            using var np = System.Diagnostics.Process.Start(psi);
            if (np == null) return null;
            var outp = np.StandardOutput.ReadToEnd();   // netstat -ano 秒回，不必异步
            np.WaitForExit(3000);

            // 列：协议 本地地址 外部地址 状态 PID。**状态在第 4 列、PID 在第 5 列** ——
            // 不能拿行尾判状态（行尾是 PID）。状态名在中文 Windows 上仍是英文 LISTENING。
            var suffix = ":" + port;
            foreach (var line in outp.Split('\n'))
            {
                var cols = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (cols.Length < 5) continue;                        // 表头 / UDP / TIME_WAIT 行
                if (cols[3] != "LISTENING") continue;                 // 只看监听中的
                if (!cols[1].EndsWith(suffix, StringComparison.Ordinal)) continue;  // 避免 :80801 误配 :8080
                var pid = cols[^1];
                try
                {
                    using var op = System.Diagnostics.Process.GetProcessById(int.Parse(pid));
                    return $"{op.ProcessName} (PID {pid})";
                }
                catch { return $"PID {pid}"; }   // 拿不到名字（权限）也别丢 PID
            }
        }
        catch { }
        return null;
    }

    /// <summary>启动后等待服务真正可连：端口能连上即算就绪。**只更新状态行，不改变任何可用性判定**——
    /// 两个引擎的健康端点未实测，探活失败不能当成启动失败（进程可能只是还在加载权重）。
    /// 代数比对保证：期间又启动了一代 / 已停止时，这条晚到的结论直接丢弃。</summary>
    private async Task ProbeReadyAsync(string host, int port, int gen)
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
    private static readonly Color CDim = Color.FromArgb(139, 148, 163);

    /// <summary>按引擎的真实运行状态刷新按钮与状态灯。
    /// 不再接收调用方传入的 running：那个形参与 <c>_launch.IsRunning</c> 恒等
    /// （Start 返回 true 时 _proc 已置位），是死参数。</summary>
    private void SetRunning()
    {
        var busy = _launch.IsRunning;
        StartBtn.Enabled = !busy && _selEngine != null && _selModel != null;
        // 「停止」故意不置灰：禁用态文字不可读（见 OnStopClick），未运行时由 _stopping/IsRunning 守成 no-op。
        // 改用灰色文字表示「当前没有可停的服务」，读得出且不抢眼（#8b94a3 压在 #171b22 上 ≈5.6:1）。
        StopBtn.ForeColor = busy ? RedC : CDim;
        // 「测速」同理：服务未运行时灰字提示不可用（点下去会被 OnBenchClick 拦下）
        BenchBtn.ForeColor = busy ? TextC : CDim;
        StatusDot.ForeColor = busy ? COk : CDim;

        // 托盘动态项跟着走：文字说清点下去会发生什么，不可用时置灰（ToolStripMenuItem 的
        // 禁用态是灰字、读得出，不像 Flat 按钮那样近乎全黑 —— 所以这里可以放心 Enabled=false）
        if (_trayToggle != null)
        {
            _trayToggle.Text    = busy ? "停止模型" : "启动模型";
            _trayToggle.Enabled = busy || (_selEngine != null && _selModel != null);
        }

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

    /// <summary>状态文字默认灰（提示类文案）；强调型状态用带色重载——过渡黄、运行绿、失败红。
    /// 原先文字恒灰、只有圆点变色，运行中/启动失败都得靠圆点间接读。</summary>
    private void SetStatus(string text) => SetStatus(text, CDim);

    private void SetStatus(string text, Color color)
    {
        // 配置/引擎类警告常驻：RefreshAll 写下的警告原先会被后续 SetStatus（选引擎、启动中、运行中…）
        // 直接盖掉，界面上再也看不到。这里把它压成前缀徽标 + ToolTip 全文，状态色仍归调用方。
        var warn = _cfgWarnText.Length > 0;
        StatusLbl.Text = warn ? $"⚠ {_warnCount} 项配置警告 · {text}" : text;
        StatusLbl.ForeColor = color;
        StatusTip.SetToolTip(StatusLbl, warn ? _cfgWarnText + "\n\n当前状态：" + text : text);
    }

    /// <summary>把动作切回 UI 线程（事件来自后台线程）。</summary>
    private void Ui(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) BeginInvoke(action);
        else action();
    }

    // ---------------- 日志 / 退出（**后台线程 → Ui()**）----------------
    private void OnLogLine(string line)
    {
        // 落盘留在**调用线程**（LauncherService 的后台线程）做：UI 线程不必等磁盘。
        // LogFile 内部加锁，且 AutoFlush —— 引擎崩溃时不丢最后几行，正是最想看的那几行。
        _logFile.Write(line);
        Ui(() =>
        {
            // 按内容分级着色：错误红 / 警告黄 / 就绪绿，其余默认灰
            LogBox.SelectionStart = LogBox.TextLength;
            LogBox.SelectionColor = ClassifyLog(line);
            LogBox.AppendText(line + Environment.NewLine);
            _logLineCount++;

            // RichTextBox 没有内建行数上限（缺陷#7），这里按**行**裁切：一次删掉最旧的
            // LogTrimChunk 行，摊还到每行只承担 1/LogTrimChunk 次原生删除。旧实现是每来一行
            // 就取全文 Split + Join 重建（2000 行时每行约 200KB 字符串 → O(n²)），已废弃。
            if (_logLineCount >= MaxUiLogLines)
            {
                var keep = MaxUiLogLines - LogTrimChunk;
                var cut  = LogBox.GetFirstCharIndexFromLine(_logLineCount - keep);
                if (cut > 0)
                {
                    // ReadOnly 的 RichTextBox 会**吞掉** SelectedText = ""（实测：置空无效，
                    // 反而写入非空内容会生效），所以删除期间临时摘掉 ReadOnly，删完立刻恢复。
                    var readOnly = LogBox.ReadOnly;
                    LogBox.ReadOnly = false;
                    LogBox.Select(0, cut);              // 从行首起、含该行末尾换行符一起删
                    LogBox.SelectedText = string.Empty;
                    LogBox.ReadOnly = readOnly;
                    _logLineCount = keep;
                }
            }

            LogBox.SelectionStart = LogBox.TextLength;
            LogBox.ScrollToCaret();
        });
    }

    private static Color ClassifyLog(string line)
    {
        // llama.cpp 在时间戳后打**单个大写级别字母**：`E srv` / `W common` / `I cmn`。
        // 纯关键词表匹配不到它 —— 实测 2 条 `E srv` 错误、10 条 `W srv` 警告被着成了普通灰。
        // 判据收紧到「空格 + 单字母 + 空格 + 小写子系统名」，避免把正文里孤立的大写字母当级别。
        // 级别优先于关键词：显式标了 E 就是错误，哪怕正文没写 error。
        // 只扫行首 40 字符：级别标记总在时间戳之后，限定前缀可避免正文里的 "the E string" 被误判。
        var scanEnd = Math.Min(line.Length - 1, 40);
        for (var i = 1; i + 1 < scanEnd; i++)
        {
            if (line[i - 1] != ' ' || line[i + 1] != ' ') continue;
            var c = line[i];
            if (c != 'E' && c != 'W') continue;
            var j = i + 2;
            if (j >= line.Length || !char.IsLower(line[j])) continue;
            return c == 'E' ? CErr : CWarn;
        }

        if (line.Contains("错误") || line.Contains("失败") ||
            line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("exception", StringComparison.OrdinalIgnoreCase)) return CErr;
        if (line.Contains("警告") ||
            line.Contains("warn", StringComparison.OrdinalIgnoreCase)) return CWarn;
        // 必须带**前导空格**：`engine ready` / `weights ready` 才是就绪，
        // 而 `decode-ready` 是每 5 秒一次的心跳（实测 86 条 throughput 行里 56 条因此被着成绿）。
        if (line.Contains("就绪") || line.Contains("完成") ||
            line.Contains(" ready", StringComparison.OrdinalIgnoreCase)) return COk;
        return CInfo;
    }

    // ---------------- 复制命令 / 清空日志 ----------------
    private void OnCopyClick(object? s, EventArgs e)
    {
        if (_selEngine == null || _selModel == null) { SetStatus("未选择模型，无可复制的命令"); return; }

        ReloadParam();   // 与「启动」同源：复制的必须是将要执行的那条命令
        Clipboard.SetText(LauncherService.Preview(_selEngine, _selModel, _selParam));
        CopyBtn.Text = "已复制 ✓";

        _copyTimer.Stop();   // 重复点击 = 重新计时（Stop+Start 才会重置倒数）
        _copyTimer.Start();
    }

    /// <summary>清空日志。必须同时归零行计数，否则下一次裁切会按过期的行号算错位置。</summary>
    private void ClearLog()
    {
        LogBox.Clear();
        _logLineCount = 0;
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

        try
        {
            Process.Start(new ProcessStartInfo(_selModel.ParamPath) { UseShellExecute = true });
            SetStatus("已打开参数文件：" + Path.GetFileName(_selModel.ParamPath));
        }
        catch (Exception ex)
        {
            SetStatus("打开参数文件失败：" + ex.Message, CErr);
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

        if (_cfg.SaveModelEnv(_selModel.Path, edited))
        {
            SetStatus($"已保存「{_selModel.Display}」的环境变量（{edited.Count} 条）");
            UpdateParamCard();                           // 参数卡立即反映新配置
        }
        else
        {
            var why = _cfg.Warnings.Count > 0 ? _cfg.Warnings[^1] : "未知错误";
            SetStatus("保存失败：" + why, CErr);
            MessageBox.Show(why, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OnEngineExited(int code, bool userRequested) => Ui(() =>
    {
        _benchSnapshot = null;   // 进程已退出：口径快照随之作废（下次启动重新定格）
        _runningModelDisplay = null;
        SetRunning();
        // 引擎被 taskkill 时退出代码同样是 1，所以「主动停止」不能靠代码判定 —— 否则每次按
        // 「停止」都以红点 + 失败文案收场（实测 logs/ 全部 10 个日志退出码都是 1）。
        // 只有引擎自己退出且非 0 才是真失败信号。
        var failed = !userRequested && code != 0;
        if (failed) StatusDot.ForeColor = CErr;
        SetStatus(userRequested ? "已停止（用户请求）"
                : failed       ? $"引擎异常退出（代码 {code}），详见日志"
                               : "引擎已退出（代码 0）",
                  failed ? CErr : CDim);

        // 缩在托盘时引擎崩了原先完全无感（状态行在看不见的窗口里）。只报用户没主动停的那次：
        // 主动停止在 OnStopClick 已经报过，再报一条是重复。
        if (!userRequested && MainWindowOutOfSight)
            ShowBalloon(failed ? "引擎异常退出" : "引擎已退出",
                        failed ? $"退出代码 {code}，详见日志目录" : "退出代码 0",
                        failed ? ToolTipIcon.Error : ToolTipIcon.Info);
    });
}
