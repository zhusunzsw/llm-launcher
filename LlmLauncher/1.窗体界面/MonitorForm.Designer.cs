using System;
using System.Drawing;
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

    private readonly TileBox[] _tiles = new TileBox[12];
    private Label _statusLbl;   // 非 readonly：InitializeComponent 不是构造函数，不能赋只读字段
    private Label _subLbl;

    // 瓷砖下标：Add() 与功能层的 SetValue/SetBar/SetNote 共用，必须是常量而非裸数字
    private const int T_CPU = 0, T_MEM = 1, T_CPUT = 2, T_CPUP = 3, T_GPUL = 4,
                      T_VRAM = 5, T_GPUT = 6, T_GPUP = 7, T_TPS = 8, T_PREFILL = 9,
                      T_DRAFT = 10, T_UP = 11;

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
        // 12 块瓷砖排 6 行，每行得放得下「标题 18 + 数值 26 + 条 10 + 备注 14 + 间距」整摞
        // —— 见 MakeTile 的纵向重排：备注贴底、条在其上、数值在标题与条之间居中。
        // 行高不够时 bar.Top 被钳到 titleLbl.Bottom(=26)，条落进数值 Label 的矩形里（30..56）；
        // 数值 Label 是不透明底且 z 序在上，重绘时用父面板底色把条整个盖掉
        // —— 屏幕上一条都看不到。这就是「进度条没有了」：不是代码被删，是行高不够。
        // 阈值：条顶 = H-22(备注顶) -8(间距) -10(条高) = H-40，要求 ≥ 数值底 56 → 行高 H ≥ 96。
        // 旧默认 640×600 时实测行高只有 78（差 18px）—— d062d7c 改了纵向堆叠却没跟着抬高窗体。
        ClientSize = new Size(640, 740);   // 实测行高 ~101，条与数值间距舒适
        // 下限必须锁在放得下的高度，否则用户一缩窗口条又会消失。
        // 这是**窗口**尺寸（含标题栏与边框，比 ClientSize 高），留出 chrome 的余量而不是卡在 96 的临界值。
        MinimumSize = new Size(560, 778);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = FormBg,
            ColumnCount = 2, RowCount = 8,
            Padding = new Padding(16, 16, 16, 12),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        for (var i = 0; i < 6; i++) root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F / 6F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));   // 状态行
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 20F));   // 副标题行

        Add(root, "CPU 占用", T_CPU, 0, 0);
        Add(root, "内存", T_MEM, 1, 0);
        Add(root, "CPU 温度", T_CPUT, 0, 1);
        Add(root, "CPU 功耗", T_CPUP, 1, 1);
        Add(root, "GPU 利用率", T_GPUL, 0, 2);
        Add(root, "显存", T_VRAM, 1, 2);
        Add(root, "GPU 温度", T_GPUT, 0, 3);
        Add(root, "GPU 功耗", T_GPUP, 1, 3);
        Add(root, "实时生成速度", T_TPS, 0, 4);
        Add(root, "prefill 速度", T_PREFILL, 1, 4);
        Add(root, "draft 命中", T_DRAFT, 0, 5);
        Add(root, "模型存活时间", T_UP, 1, 5);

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
        root.SetColumnSpan(_statusLbl, 2);
        root.Controls.Add(_subLbl, 0, 7);
        root.SetColumnSpan(_subLbl, 2);

        Controls.Add(root);

        ResumeLayout(false);
    }

    private void Add(TableLayoutPanel root, string title, int index, int col, int row)
    {
        var tile = MakeTile(title);
        _tiles[index] = tile;
        root.Controls.Add(tile.Panel, col, row);
    }

    private static TileBox MakeTile(string title)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Margin = new Padding(0, 0, 12, 10) };
        p.Paint += (_, e) =>
        {
            // 描边用 BorderStrong：#2a303b 压在 Surface 上只有 1.38，瓷砖边界几乎看不见。
            // 深色界面靠「面」分层，没有边界时 12 块瓷砖会糊成一整片。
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
            Text = "—", AutoSize = false, ForeColor = TextC, Font = ValueFont,
            Location = new Point(12, 26), Height = 26,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            AutoEllipsis = true,
        };
        // 条高 6→10：15Bold 的大数字旁边 6px 细得读不出比例。
        var bar = new Bar { Location = new Point(12, 54), Height = 10 };
        var note = new Label
        {
            Text = string.Empty, AutoSize = false, ForeColor = DimC, Font = SmallFont,
            Location = new Point(12, 68), Height = 14, TextAlign = ContentAlignment.MiddleRight,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
        };
        p.Controls.Add(v);
        p.Controls.Add(bar);
        p.Controls.Add(note);

        // 值/条/备注宽度随瓷砖伸缩：瓷砖尺寸在布局前是 0，只能在 SizeChanged 里补。
        // 纵向也在这里重算：TableLayoutPanel 的 6 行是百分比，窗口一拉大每行都变高，
        // 而 y 是写死的 —— 多出来的高度全堆在瓷砖底部（截图里「瓷砖留白多、数值与条间距不匀」）。
        // 改成：备注与条贴着底边，数值在标题与条之间垂直居中，把余量吸收在数字上下而不是底部。
        p.SizeChanged += (_, _) =>
        {
            var w = Math.Max(10, p.Width - 24);
            v.Width = w;
            bar.Width = w;
            note.Width = w;

            const int noteH = 14, gap = 8;
            note.Top = Math.Max(titleLbl.Bottom, p.Height - noteH - 8);
            bar.Top  = Math.Max(titleLbl.Bottom, note.Top - gap - bar.Height);
            var top = titleLbl.Bottom + 4;
            v.Top = Math.Max(top, top + (bar.Top - top - v.Height) / 2);
        };
        return new TileBox(p, v, note, bar);
    }

    /// <summary>瓷砖 = 标题 + 数值 + 细进度条 + 右侧小字（余量/说明）。</summary>
    private sealed class TileBox(Panel panel, Label value, Label note, Bar bar)
    {
        public Panel Panel { get; } = panel;
        public Label Value { get; } = value;
        public Label Note { get; } = note;
        public Bar Bar { get; } = bar;
    }

    /// <summary>细进度条：Fraction=null（读不到）时只留槽底不画填充，避免把「没有数据」画成「0% 占用」。</summary>
    private sealed class Bar : Panel
    {
        private double? _fraction;
        private Color _fill = GreenC;

        public Bar()
        {
            // 轨道用 TrackC 而非 Well：#12151c 压在瓷砖底 Surface 上只有 1.06，空槽等于看不见。
            BackColor = TrackC;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                     | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void Set(double? fraction, Color fill)
        {
            _fraction = fraction;
            _fill = fill;
            // 没有比例的项（功耗/速度/存活时间没有天然上限）干脆不画条：
            // 留一根空槽会被读成「0%」，比不显示更误导。
            Visible = fraction != null;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(TrackC);
            if (_fraction is { } f)
            {
                var w = (int)Math.Round(Math.Clamp(f, 0.0, 1.0) * Width);
                if (w > 0)
                {
                    using var b = new SolidBrush(_fill);
                    e.Graphics.FillRectangle(b, 0, 0, w, Height);
                }
            }
        }
    }
}
