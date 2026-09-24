using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using LLM启动器.Core;
using LLM启动器.Data;

namespace LLM启动器;

public partial class MainForm : Form
{
    private const int MaxUiLogLines = 2000;

    private readonly ConfigService   _cfg    = new();     // 路径基准 = AppContext.BaseDirectory
    private readonly EngineService   _eng    = new();
    private readonly ModelService    _mod    = new();
    private readonly ParamService    _ps     = new();
    private readonly LauncherService _launch = new();

    private List<Engine> _engines = new();
    private List<Model>  _models  = new();
    private Engine? _selEngine;
    private Model?  _selModel;
    private Param?  _selParam;
    private System.Windows.Forms.Timer? _copyTimer;

    // 日志分级配色（对应原型 B 风格）
    private static readonly Color CInfo = Color.FromArgb(154, 164, 178);
    private static readonly Color CWarn = Color.FromArgb(210, 153, 34);
    private static readonly Color CErr  = Color.FromArgb(248, 81, 73);
    private static readonly Color COk   = Color.FromArgb(63, 185, 80);

    public MainForm()
    {
        InitializeComponent();

        Load        += (_, _) => RefreshAll();
        FormClosing += OnFormClosing;

        RefreshBtn.Click              += (_, _) => RefreshAll();
        EngineCb.SelectedIndexChanged += (_, _) => OnEngineChanged();
        ModelCb.SelectedIndexChanged  += (_, _) => OnModelChanged();
        StartBtn.Click                += OnStartClick;
        StopBtn.Click                 += OnStopClick;
        CopyBtn.Click                 += OnCopyClick;
        ClearLogBtn.Click             += OnClearLogClick;

        // 这两个事件在**后台线程**触发（见 §8），必须切回 UI 线程
        _launch.LogLine += OnLogLine;
        _launch.Exited  += OnEngineExited;

        SetRunning(false);
    }

    private void OnFormClosing(object? s, FormClosingEventArgs e)
    {
        if (!_launch.IsRunning) return;
        var r = MessageBox.Show("引擎仍在运行，退出将强制停止它。继续？", "确认退出",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r != DialogResult.Yes) { e.Cancel = true; return; }
        _launch.Stop();   // 不留孤儿进程（llama-server / ninfer-serve 会一直占显存）
    }

    // ---------------- 扫描 / 刷新 ----------------
    private void RefreshAll()
    {
        _cfg.Reload();   // 刷新 = 重读 config.json（§9.1），再重扫引擎目录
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
        SetStatus(warn.Count > 0 ? string.Join("；", warn) : $"已加载 {_engines.Count} 个引擎");

        SetRunning(_launch.IsRunning);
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

        SetRunning(_launch.IsRunning);
    }

    // ---------------- 选模型 → 读参数 ----------------
    private void OnModelChanged()
    {
        _selModel = ModelCb.SelectedIndex >= 0 ? _models[ModelCb.SelectedIndex] : null;
        _selParam = null;

        if (_selModel != null)
        {
            _selParam = _ps.Read(
                _selModel.ParamPath,          // 无同名 .txt 时为空 → 返回 HasFile = false
                _cfg.Current.ModelDir,
                _cfg.Current.TemplateDir,
                _selEngine!);                 // 契约：整个 Engine（用于剔除 exe 名与模型参数）
        }

        UpdateParamCard();
        SetRunning(_launch.IsRunning);
    }

    private void UpdateParamCard()
    {
        if (_selModel == null) { ParamBox.Clear(); return; }

        var sb = new StringBuilder();
        sb.AppendLine("模型: " + _selModel.Display);
        sb.AppendLine("文件: " + _selModel.Path);

        var hasFile = _selParam is { HasFile: true };

        if (hasFile)
        {
            sb.AppendLine("参数文件: " + _selParam.SourceFile);
            sb.AppendLine();
            sb.AppendLine(string.Join("\n", _selParam.Args));

            if (_selParam.Rewritten.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("已重写路径:");
                foreach (var r in _selParam.Rewritten) sb.AppendLine("  " + r);
            }
        }
        else
        {
            sb.AppendLine();
            sb.AppendLine("（无同名 .txt → 启动时使用引擎默认参数）");
            sb.AppendLine(string.Join(" ", _selEngine?.DefaultArgs ?? new List<string>()));
        }

        // 缺陷#4：Warnings 无条件渲染 — 读失败时 SourceFile 清空但 Warnings 有内容
        if (_selParam.Warnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("警告:");
            foreach (var w in _selParam.Warnings) sb.AppendLine("  " + w);
        }

        sb.AppendLine();
        sb.AppendLine("将执行: " + (_selEngine == null ? string.Empty : LauncherService.Preview(_selEngine, _selModel, _selParam)));
        ParamBox.Text = sb.ToString();
        ParamBox.SelectionStart = 0;
    }

    // ---------------- 启动 / 停止 ----------------
    private void OnStartClick(object? s, EventArgs e)
    {
        if (_selEngine == null || _selModel == null) { SetStatus("请先选择引擎和模型"); return; }

        // 确认框里显示的就是真正要执行的命令：与 §8 的 BuildArgs 同源，不另写一份
        var cmd = LauncherService.Preview(_selEngine, _selModel, _selParam);
        var src = _selParam is { HasFile: true } ? _selParam.SourceFile : "无同名 .txt → 引擎默认参数";

        var ans = MessageBox.Show(
            $"即将执行：\n\n{cmd}\n\n参数来源：{src}\n\n确认启动？",
            "确认启动", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (ans != DialogResult.Yes) return;

        LogBox.Clear();
        StatusDot.ForeColor = CWarn;   // 启动中 → 黄
        SetStatus("正在启动…");

        if (_launch.Start(_selEngine, _selModel, _selParam, out var err))
        {
            SetRunning(true);
            SetStatus("运行中");
        }
        else
        {
            SetRunning(false);
            SetStatus("启动失败：" + err);
            MessageBox.Show(err, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void OnStopClick(object? s, EventArgs e)
    {
        StopBtn.Enabled = false;          // 防连点
        SetStatus("正在停止…");

        // Stop() 里等 taskkill 最多 5 秒 → 放后台，别冻住 UI
        await Task.Run(() => _launch.Stop());

        SetRunning(false);
        SetStatus("已停止");
    }

    // ---------------- 全局状态 ----------------
    private static readonly Color CDim = Color.FromArgb(139, 148, 163);

    private void SetRunning(bool running)
    {
        var busy = running || _launch.IsRunning;
        StartBtn.Enabled = !busy && _selEngine != null && _selModel != null;
        StopBtn.Enabled  = busy;
        StatusDot.ForeColor = busy ? COk : CDim;
    }

    private void SetStatus(string text) => StatusLbl.Text = text;

    /// <summary>把动作切回 UI 线程（事件来自后台线程）。</summary>
    private void Ui(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) BeginInvoke(action);
        else action();
    }

    // ---------------- 日志 / 退出（**后台线程 → Ui()**）----------------
    private void OnLogLine(string line) => Ui(() =>
    {
        // 按内容分级着色：错误红 / 警告黄 / 就绪绿，其余默认灰
        LogBox.SelectionStart = LogBox.TextLength;
        LogBox.SelectionColor = ClassifyLog(line);
        LogBox.AppendText(line + Environment.NewLine);
        // 缺陷#7：RichTextBox 无内建行数上限，超过 2000 行裁掉最旧部分
        var t = LogBox.Text;
        if (t.Length > 0)
        {
            var lines = t.Split(Environment.NewLine);
            if (lines.Length > MaxUiLogLines)
            {
                LogBox.Text = string.Join(Environment.NewLine, lines.Skip(lines.Length - MaxUiLogLines));
            }
        }
        LogBox.SelectionStart = LogBox.TextLength;
        LogBox.ScrollToCaret();
    });

    private static Color ClassifyLog(string line)
    {
        if (line.Contains("错误") || line.Contains("失败") ||
            line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("exception", StringComparison.OrdinalIgnoreCase)) return CErr;
        if (line.Contains("警告") ||
            line.Contains("warn", StringComparison.OrdinalIgnoreCase)) return CWarn;
        if (line.Contains("就绪") || line.Contains("完成") ||
            line.Contains("ready", StringComparison.OrdinalIgnoreCase)) return COk;
        return CInfo;
    }

    // ---------------- 复制命令 / 清空日志 ----------------
    private void OnCopyClick(object? s, EventArgs e)
    {
        if (_selEngine == null || _selModel == null) { SetStatus("未选择模型，无可复制的命令"); return; }

        Clipboard.SetText(LauncherService.Preview(_selEngine, _selModel, _selParam));
        CopyBtn.Text = "已复制 ✓";

        _copyTimer?.Stop();
        _copyTimer = new System.Windows.Forms.Timer { Interval = 1200 };
        _copyTimer.Tick += (_, _) => { _copyTimer.Stop(); if (!IsDisposed) CopyBtn.Text = "复制"; };
        _copyTimer.Start();
    }

    private void OnClearLogClick(object? s, EventArgs e) => LogBox.Clear();

    private void OnEngineExited(int code) => Ui(() =>
    {
        SetRunning(false);
        SetStatus(code == 0 ? "引擎已退出（代码 0）" : $"引擎已退出（代码 {code}），详见日志");
    });
}
