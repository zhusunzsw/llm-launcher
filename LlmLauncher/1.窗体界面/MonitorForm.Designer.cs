#nullable enable

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LlmLauncher;

/// <summary>MonitorForm 的界面层：配色/字体常量、控件字段、瓷砖工厂（MakeTile）、
/// 嵌套自绘控件（TileBox / Bar）与 InitializeComponent。
/// 功能层（每秒刷新读数、实时解析、配色判据）全在 MonitorForm.cs —— 与 MainForm 同构。</summary>
partial class MonitorForm
{
    // 主题色（与 MainForm.Designer / BenchForm 一致）
    private static readonly Color FormBg  = Color.FromArgb(16, 19, 24);
    private static readonly Color Surface = Color.FromArgb(23, 27, 34);
    private static readonly Color Well    = Color.FromArgb(18, 21, 28);
    private static readonly Color BorderC = Color.FromArgb(42, 48, 59);
    private static readonly Color TextC   = Color.FromArgb(214, 219, 227);
    private static readonly Color DimC    = Color.FromArgb(139, 148, 163);
    private static readonly Color GreenC  = Color.FromArgb(63, 185, 80);
    private static readonly Color RedC    = Color.FromArgb(248, 81, 73);
    private static readonly Color CInfo   = Color.FromArgb(154, 164, 178);
    private static readonly Color CWarn   = Color.FromArgb(210, 153, 34);
    // 与 MainForm / BenchForm 同步的层级补充色（改主窗时一起改）
    private static readonly Color BodyC   = Color.FromArgb(163, 173, 187); // #a3adbb 正文
    private static readonly Color TrackC  = Color.FromArgb(35, 42, 53);    // #232a35 进度条轨道
    private static readonly Color BorderStrong = Color.FromArgb(58, 68, 83); // #3a4453 瓷砖描边

    private static readonly Font UiFont    = new("Microsoft YaHei UI", 9F);
    private static readonly Font BoldFont  = new("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
    private static readonly Font SmallFont = new("Microsoft YaHei UI", 8F);
    private static readonly Font ValueFont = new("Consolas", 15F, FontStyle.Bold);

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };

    private readonly TileBox[] _tiles = new TileBox[16];
    private Label _statusLbl = null!;   // 非 readonly：InitializeComponent 不是构造函数，不能赋只读字段
    private Label _subLbl = null!;
    // 右键菜单（置顶 / 重置位置）：监控窗是常驻面板，这两个开关比任何新瓷砖都值。
    // 行为接线在 MonitorForm.cs（本文件只管建控件）。
    private readonly ToolStripMenuItem _topItem = new("窗口置顶") { CheckOnClick = true };
    private readonly ToolStripMenuItem _resetItem = new("重置窗口位置");
    private readonly ToolStripMenuItem _peaksItem = new("峰值清零");

    /// <summary>默认窗口尺寸（ClientSize）。「重置窗口位置」回到这个大小，别和 InitializeComponent 里的字面量写两处。</summary>
    private static readonly Size DefaultClientSize = new(900, 760);

    // 瓷砖下标：Add() 与功能层的 SetValue/SetBar/SetNote 共用，必须是常量而非裸数字
    private const int T_STATE = 0,
                      T_CPU = 1, T_MEM = 2, T_GPUL = 3,
                      T_CPUT = 4, T_CPUP = 5, T_GPUT = 6,
                      T_VRAM = 7, T_GPUP = 8, T_DISK = 9,
                      T_TPS = 10, T_PREFILL = 11, T_DRAFT = 12,
                      T_CTX = 13, T_PCIE = 14, T_UP = 15;

    /// <summary>每块瓷砖一条 60 点历史（= 最近 60 秒），供 Bar 画迷你曲线。
    /// 由 UI 侧每秒自己攒，不读引擎自报的 history —— 那样只对 strata 家族有效，而 LHM 本来就在出数。</summary>
    private readonly History[] _hist = History.Make(16);

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        SuspendLayout();

        // ── 窗体 ──（Text 随注入的引擎变，放在功能层构造里设）
        StartPosition = FormStartPosition.CenterParent;
        Font = UiFont;
        BackColor = FormBg;
        ForeColor = TextC;
        // 瓷砖纵向排布（见 MakeTile 的 Layout）：
        // 「标题 18 + 间距 2 + 数值 26 + 间距 8 + 曲线 + 底边距 10」，曲线拿剩余全部高度。
        // 备注与大字数同一行，所以不再参与纵向分配，行高下限从 100 降到 ~82（曲线至少 10px）。
        // 曾经踩过：曲线顶写死、备注钉在底行时，行高不够会让曲线落进数值 Label 的矩形里；
        // 数值 Label 是不透明底且 z 序在上，重绘时用父面板底色把曲线整个盖掉 —— 屏幕上一条都看不到。
        ClientSize = DefaultClientSize;   // 900×760：实测行高 ~117 → 曲线高约 46px，够画出一段趋势
        // 下限锁在放得下的尺寸，否则用户一缩窗口曲线又会消失；留出标题栏/边框的余量而不是卡在临界值。
        MinimumSize = new Size(760, 798);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = FormBg,
            ColumnCount = 3, RowCount = 8,
            Padding = new Padding(16, 16, 16, 12),
        };
        for (var i = 0; i < 3; i++) root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 88F));   // 模型状态（跨三列）
        for (var i = 0; i < 5; i++) root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F / 5F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));   // 状态行
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 20F));   // 副标题行

        Add(root, "模型状态", T_STATE, 0, 0, 3);

        Add(root, "CPU 占用", T_CPU, 0, 1);
        Add(root, "CPU 温度", T_CPUT, 1, 1);
        Add(root, "CPU 功耗", T_CPUP, 2, 1);

        Add(root, "GPU 利用率", T_GPUL, 0, 2);
        Add(root, "GPU 温度", T_GPUT, 1, 2);
        Add(root, "GPU 功耗", T_GPUP, 2, 2);

        Add(root, "显存", T_VRAM, 0, 3);
        Add(root, "内存", T_MEM, 1, 3);
        Add(root, "磁盘", T_DISK, 2, 3);

        Add(root, "实时生成速度", T_TPS, 0, 4);
        Add(root, "prefill 速度", T_PREFILL, 1, 4);
        Add(root, "PCIe", T_PCIE, 2, 4);

        // 第 5 行：draft 命中 / 上下文填充 / 模型存活时间
        Add(root, "draft 命中", T_DRAFT, 0, 5);
        Add(root, "上下文填充", T_CTX, 1, 5);
        Add(root, "模型存活时间", T_UP, 2, 5);

        // 缩放时 Windows 只把「新露出来」的窄带标记为待重绘，瓷砖挪走后留下的旧描边没人擦 ——
        // 屏幕上就是一片梳齿状竖条，**松手静置也不消**（真实屏幕抓图看得见，PrintWindow 抓不到，
        // 它会逼窗口重画）。每次布局完把整棵子树全量失效，让 16 块瓷砖各擦各的。
        root.Resize += (_, _) => root.Invalidate(true);

        _statusLbl = new Label
        {
            Dock = DockStyle.Fill, ForeColor = DimC, Font = SmallFont,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
        };
        _subLbl = new Label
        {
            Dock = DockStyle.Fill, ForeColor = DimC, Font = SmallFont,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
        };
        root.Controls.Add(_statusLbl, 0, 6);
        root.SetColumnSpan(_statusLbl, 3);
        root.Controls.Add(_subLbl, 0, 7);
        root.SetColumnSpan(_subLbl, 3);

        Controls.Add(root);

        // 置顶 / 重置位置放右键菜单：面板上再加一排按钮会挤掉曲线高度，而这两个开关一辈子点不了几次。
        ContextMenuStrip = new ContextMenuStrip { Font = UiFont };
        ContextMenuStrip.Items.Add(_topItem);
        ContextMenuStrip.Items.Add(_resetItem);
        ContextMenuStrip.Items.Add(_peaksItem);

        ResumeLayout(false);
    }

    private void Add(TableLayoutPanel root, string title, int index, int col, int row, int span = 1)    {
        var tile = MakeTile(title);
        _tiles[index] = tile;
        root.Controls.Add(tile.Panel, col, row);
        if (span > 1) root.SetColumnSpan(tile.Panel, span);
    }

    private static TileBox MakeTile(string title)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Margin = new Padding(0, 0, 12, 10) };
        p.Paint += (_, e) =>
        {
            // 描边用 BorderStrong：#2a303b 压在 Surface 上只有 1.38，瓷砖边界几乎看不见。
            // 深色界面靠「面」分层，没有边界时 16 块瓷砖会糊成一整片。
            using var pen = new Pen(BorderStrong);
            e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
        };
        var titleLbl = new Label
        {
            Text = title, AutoSize = true, ForeColor = DimC, Font = BoldFont, Location = new Point(12, 8),
        };
        p.Controls.Add(titleLbl);

        var v = new Label
        {
            // 不用 AutoSize：它的宽度要等 TextChanged 走完才落定，备注在那之前读到的是旧宽度
            // （实测「—」→「99.0 %」时备注停在 22px 处，跟大字叠成「99.0 % %」）。
            // 自己量文字宽度，量完立刻定位备注，不依赖 TextChanged/Layout 的先后。
            Text = "—", AutoSize = false, ForeColor = TextC, Font = ValueFont,
            Location = new Point(12, 28), Height = 26,
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
        };
        // 备注紧跟在大字右边同一行（照 strata 的摆法：限定词跟着读数走，不占一整行）。
        var note = new Label
        {
            Text = string.Empty, AutoSize = false, ForeColor = DimC, Font = SmallFont,
            Height = 14, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
        };
        var bar = new Bar { Location = new Point(12, 62) };
        p.Controls.Add(v);
        p.Controls.Add(bar);
        p.Controls.Add(note);

        // 值/备注/条随瓷砖伸缩：瓷砖尺寸在布局前是 0，只能在 SizeChanged 里补。
        // 大字与备注占同一行，**下沿整块留给曲线**（先前的备注钉在底行，行高再高曲线也只有 20px）。
        void Layout()
        {
            var w = Math.Max(10, p.Width - 24);
            v.Width = Math.Min(TextRenderer.MeasureText(v.Text, v.Font).Width + 2, Math.Max(10, w - 40));
            note.Left = v.Left + v.Width + 8;
            note.Width = Math.Max(10, p.Width - 12 - note.Left);
            note.Top = v.Top + (v.Height - note.Height) / 2;

            bar.Left = 12;
            bar.Width = w;
            bar.Top = v.Bottom + 8;
            bar.Height = Math.Max(10, p.Height - bar.Top - 10);
        }

        p.SizeChanged += (_, _) => Layout();
        return new TileBox(p, v, note, bar, Layout);
    }

    /// <summary>瓷砖 = 标题 + 数值 + 细进度条/迷你曲线 + 同行右侧小字（余量/说明）。</summary>
    private sealed class TileBox(Panel panel, Label value, Label note, Bar bar, Action reorder)
    {
        public Panel Panel { get; } = panel;
        public Label Value { get; } = value;
        public Label Note { get; } = note;
        public Bar Bar { get; } = bar;

        /// <summary>数值文字变了之后重排一次：大字宽度是自己量的，必须量完再定位备注。</summary>
        public Action Reorder { get; } = reorder;
    }

    /// <summary>细进度条 + 迷你曲线：Fraction 画填充比例，Series 画 60 点历史折线。
    /// 两者都可为 null —— 读不到就留空槽，绝不把「没有数据」画成「0% 占用」。</summary>
    private sealed class Bar : Panel
    {
        private double? _fraction;
        private Color _fill = GreenC;
        private double?[]? _series;

        public Bar()
        {
            // 轨道用 TrackC 而非 Well：#12151c 压在瓷砖底 Surface 上只有 1.06，空槽等于看不见。
            BackColor = TrackC;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                     | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void Set(double? fraction, Color fill, double?[]? series = null)
        {
            _fraction = fraction;
            _fill = fill;
            _series = series;
            // 有曲线就显示；只有比例时按老规矩（功耗/速度/存活时间没有天然上限，不画条，
            // 留一根空槽会被读成「0%」，比不显示更误导）。
            Visible = fraction != null || series != null;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(TrackC);

            // 有曲线时填充压暗，让折线浮在上面而不是糊成一团。
            if (_fraction is { } f)
            {
                var w = (int)Math.Round(Math.Clamp(f, 0.0, 1.0) * Width);
                if (w > 0)
                {
                    using var b = new SolidBrush(_series != null ? Color.FromArgb(70, _fill) : _fill);
                    e.Graphics.FillRectangle(b, 0, 0, w, Height);
                }
            }

            if (_series is not { Length: >= 2 } s) return;

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(_fill, 1.4f);
            PointF? prev = null;
            var last = s.Length - 1;
            var span = Math.Max(1, Width - 1);
            for (var i = 0; i <= last; i++)
            {
                if (s[i] is not { } v) { prev = null; continue; }   // null = 那一秒没读数，断开而不是拉到 0
                var pt = new PointF(i * span / (float)last, (float)((Height - 1) - Math.Clamp(v, 0.0, 1.0) * (Height - 3) - 1));
                if (prev is { } p0) e.Graphics.DrawLine(pen, p0, pt);
                prev = pt;
            }
        }
    }

    /// <summary>60 点环形历史。归一化到 0..1 再交给 Bar；显式 max 给出可比刻度（百分比恒 100、
    /// 显存用总量、功耗用上限），不给则按窗口内最大值自适应（tok/s 这类没有绝对上限的量）。</summary>
    private sealed class History
    {
        private readonly double?[] _buf;
        private int _next;
        private int _count;

        private History(int capacity)
        {
            _buf = new double?[capacity];
        }

        public static History[] Make(int n)
        {
            var arr = new History[n];
            for (var i = 0; i < n; i++) arr[i] = new History(60);
            return arr;
        }

        public void Push(double? value)
        {
            _buf[_next] = value;
            _next = (_next + 1) % _buf.Length;
            if (_count < _buf.Length) _count++;
        }

        public void Clear()
        {
            Array.Clear(_buf, 0, _buf.Length);
            _next = 0;
            _count = 0;
        }

        /// <summary>按时间顺序导出归一化后的 60 点；不足 2 个有效点返回 null（画不出线就不是曲线）。</summary>
        public double?[]? Series(double? max)
        {
            if (_count < 2) return null;

            var raw = new double?[_count];
            var start = (_next - _count + _buf.Length) % _buf.Length;
            var valid = 0;
            var peak = 0.0;
            for (var i = 0; i < _count; i++)
            {
                var v = _buf[(start + i) % _buf.Length];
                raw[i] = v;
                if (v is { } d) { valid++; if (d > peak) peak = d; }
            }
            if (valid < 2) return null;

            // 刻度：显式上限优先；否则窗口峰值；全 0 时用 1 兜底，免得除零把整条线拉成 NaN。
            var scale = max is { } m && m > 0 ? m : peak > 0 ? peak : 1.0;
            var outp = new double?[_count];
            for (var i = 0; i < _count; i++)
                outp[i] = raw[i] is { } d2 ? d2 / scale : null;
            return outp;
        }
    }
}
