using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using TKCode.Arc;

namespace LlmLauncher.Views;

/// <summary>
/// 测试页：调参任务书（左选项栏 + 右 Markdown 预览）与能力题集（手风琴两列题卡）。
/// 只读页面，不新建 VM；引擎/模型/显存直接绑定主窗 DataContext，任务书模板与题集数据同源。
/// </summary>
public partial class TestPanel : UserControl
{
    // 任务书唯一模板源：引擎/模型/显存取 VM、目标/档名/次数/分钟/显存备选由选项填入，复制时无需手改。
    private const string PromptText = """
        你是本地推理引擎的调参助手。动手前先完整读一遍仓库里的 docs/plan/ai-tuning-protocol.md（AI 调参协议），按它的阶段 0..5 执行，不要跳步。

        ## 这次要调的
        - 引擎：【引擎名】
        - 模型文件：【模型文件名】
        - 可用显存：【显存 GB】GB（另留 1-2 GB 给系统与驱动）
        - 目标：【目标，例：标准测档 decode tok/s 提升 10%，质量不降】

        ## 硬约束
        1. 不改 config.json（唯一可写事实源，由程序与 UI 共同维护）。
        2. 不改任何原参数文件（.txt 只读）；新档另存为【模型名】.【档名】.txt（与模型同目录），并提醒用户在准备页点「重新导入 .txt」——运行时参数档只读 config.json，仅写 .txt 不会被自动加载。
        3. 单次试验只动一个变量；读数不稳（CV 超过 5%）先停下修环境，不要在噪声上搜参。
        4. 只停自己启动的引擎进程；结束前释放显存与临时文件。

        ## 预算
        - 最多加载【次数】次，总墙钟不超过【分钟】分钟。超预算立即停，不“再试最后一个”。

        ## 做法
        1. 先用 LlmLauncher.exe --bench --engine <名> --model <名> --dry-run 打印启动计划，核对显存预算：权重 + KV + 计算缓冲 + 系统预留。
        2. 基线：最小安全配置（ctx 取验收下限、batch/ubatch 最小、ngl 全量、KV f16、关投机）跑 3-5 次，报中位数与 CV；环境不稳先修环境。
        3. 单因子（OFAT）：顺序固定为 KV 类型 → flash-attn → ngl/offload → ctx → batch/ubatch → threads/NUMA → 投机解码 → mmap/mlock，一次只动一个，提升超过基线噪声才保留。
        4. 小矩阵：只留互相作用的 3-4 个轴，20-40 组，每组一次加载、一次测量，拒绝项一并记录。
        5. 扫描参数一律加 --no-history（不写 bench-history.csv）；每轮基准用 LlmLauncher.exe --bench 输出 --out JSON 报告，便于横向对比与复现。

        ## 产出
        - Pareto 表：配置 / ctx / decode / prefill / 峰值显存 / 质量 / 结论。
        - 推荐参数档（新文件）与 3 条复现命令（含版本与工作目录）。
        - 被否方案清单：试过且放弃的配置 + 一句原因。

        结论要能被别人复现；不要只回一句“这个配置更快”。
        """;
    // 目标选项值 → 写进任务书的完整描述。
    private static readonly Dictionary<string, string> GoalTexts = new()
    {
        ["decode10"] = "标准测档 decode tok/s 提升 10%，质量不降",
        ["stable"] = "连续加载稳定 5/5、CV ≤ 5%，不追求峰值速度",
        ["ctx"] = "在验收 ctx 下拉满可加载上下文，速度退化不超过 20%",
        ["quality"] = "质量题集全对，速度保持当前档位不回退",
    };

    private static readonly Regex OrderedItemRegex = new(@"^(\d+)\.\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex InlineTokenRegex = new(@"(\u0060[^\u0060]+\u0060|【[^】]+】)", RegexOptions.Compiled);

    // 选项默认值与 XAML 的 SelectedValues 对齐；ValueChanged 只由人点击触发，代码赋值不触发。
    private string _goal = "decode10";
    private string _tier = "tuned";
    private string _loads = "5";
    private string _minutes = "20";
    private string _vramOverride = "12";

    private string _promptText = string.Empty;
    private bool _canCopyPrompt;

    public TestPanel()
    {
        InitializeComponent();
        CategoryAccordion.ItemsSource = LocalModelTestBank.Categories;
        SizeChanged += OnTestSizeChanged;
        RefreshPrompt();
    }

    private bool? _narrow;

    /// <summary>窄窗（&lt;980）：选项区与预览上下堆叠单列，对齐 Narrow 画布 STATE 04。</summary>
    private void OnTestSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0) return;
        var narrow = e.NewSize.Width < 980;
        if (_narrow == narrow) return;
        _narrow = narrow;
        if (narrow)
        {
            PromptLayout.ColumnDefinitions = new ColumnDefinitions("*");
            PromptLayout.RowDefinitions = new RowDefinitions("Auto,Auto");
            PromptLayout.ColumnSpacing = 0;
            PromptLayout.RowSpacing = 12;
            Grid.SetColumn(PromptOptionsCard, 0);
            Grid.SetRow(PromptOptionsCard, 0);
            Grid.SetColumn(PromptPreviewCard, 0);
            Grid.SetRow(PromptPreviewCard, 1);
        }
        else
        {
            PromptLayout.ColumnDefinitions = new ColumnDefinitions("310,*");
            PromptLayout.RowDefinitions = new RowDefinitions("*");
            PromptLayout.ColumnSpacing = 16;
            PromptLayout.RowSpacing = 0;
            Grid.SetColumn(PromptOptionsCard, 0);
            Grid.SetRow(PromptOptionsCard, 0);
            Grid.SetColumn(PromptPreviewCard, 1);
            Grid.SetRow(PromptPreviewCard, 0);
        }
    }

    /// <summary>DataContext 由 MainView.Initialize 稍后注入，订阅属性变化以便选择变更时刷新任务书。</summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is INotifyPropertyChanged old) old.PropertyChanged -= OnVmPropertyChanged;
        if (DataContext is INotifyPropertyChanged vm) vm.PropertyChanged += OnVmPropertyChanged;
        RefreshPrompt();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ViewModels.MainViewModel.CurrentEngineDisplay)
            or nameof(ViewModels.MainViewModel.SelectedModelFile)
            or nameof(ViewModels.MainViewModel.VramText))
        {
            RefreshPrompt();
        }
    }

    /// <summary>任一选项被点选：更新对应字段并重填任务书与预览。</summary>
    private void OnOptionChanged(object? sender, ToggleGroupValueChangedEventArgs e)
    {
        if (e.Value is not string value) return;
        if (ReferenceEquals(sender, GoalGroup)) _goal = value;
        else if (ReferenceEquals(sender, TierGroup)) _tier = value;
        else if (ReferenceEquals(sender, LoadsGroup)) _loads = value;
        else if (ReferenceEquals(sender, MinutesGroup)) _minutes = value;
        else if (ReferenceEquals(sender, VramGroup)) _vramOverride = value;
        RefreshPrompt();
    }

    /// <summary>
    /// 用当前选择与选项填入任务书占位符：引擎/模型未选时保留占位符；显存无读数时用「显存备选」选项值。
    /// 预览（Markdown 排版）与复制共用同一份 <see cref="_promptText"/>。
    /// </summary>
    private void RefreshPrompt()
    {
        var vm = DataContext as ViewModels.MainViewModel;
        var engine = vm?.CurrentEngineDisplay;
        var model = vm?.SelectedModelFile;
        var vram = vm?.VramText;

        var hasEngine = !string.IsNullOrWhiteSpace(engine) && engine != "未选择" && engine != "—";
        var hasModel = !string.IsNullOrWhiteSpace(model) && model != "—";
        _canCopyPrompt = hasEngine && hasModel;

        _promptText = PromptText
            .Replace("【引擎名】", hasEngine ? engine : "【引擎名】")
            .Replace("【模型文件名】", hasModel ? model : "【模型文件名】")
            // VramText 形如 "12.3 / 24.00 GB 可用"（余量/需求）：只取第一个数当"可用显存"，
            // 避免把整句塞进 "【显存 GB】GB" 造成单位重复；没有读数时用「显存备选」选项值。
            .Replace("【显存 GB】", VramNumber(vram, _vramOverride))
            .Replace("【目标，例：标准测档 decode tok/s 提升 10%，质量不降】",
                     GoalTexts.TryGetValue(_goal, out var goal) ? goal : _goal)
            .Replace("【模型名】", hasModel ? Path.GetFileNameWithoutExtension(model) : "【模型名】")
            .Replace("【档名】", _tier)
            .Replace("【次数】", _loads)
            .Replace("【分钟】", _minutes);

        RenderPromptPreview(_promptText);

        CopyPromptButton.IsEnabled = _canCopyPrompt;
        CopyDisabledAlert.IsOpen = !_canCopyPrompt;
        CopyDisabledAlert.Content = !hasEngine && !hasModel
            ? "未选择引擎和模型，暂不能复制任务书。请先在「准备」页选择推理引擎与模型。"
            : !hasEngine
                ? "未选择推理引擎，暂不能复制任务书。请先在「准备」页选择推理引擎。"
                : "未选择模型，暂不能复制任务书。请先在「准备」页选择一个匹配模型。";

        var vramReading = !string.IsNullOrWhiteSpace(vram) && vram != "—";
        VramNoteText.Text = vramReading
            ? "读数 " + VramNumber(vram, _vramOverride) + " GB（优先）"
            : "无读数 · 用备选值 " + _vramOverride + " GB";
    }

    /// <summary>从 VramText 取可用显存（GB）；无读数时用选项备选值。</summary>
    private static string VramNumber(string? vram, string fallback)
    {
        if (string.IsNullOrWhiteSpace(vram) || vram == "—") return fallback;
        var match = Regex.Match(vram, @"[0-9]+(?:\.[0-9]+)?");
        return match.Success ? match.Value : fallback;
    }

    /// <summary>把填充后的 PromptText 渲染成只读可复制的 Markdown 预览：## 标题、- 列表、有序列表、行内 code 与占位符高亮。</summary>
    private void RenderPromptPreview(string markdown)
    {
        PromptPreview.Children.Clear();
        foreach (var rawLine in markdown.Split('\n'))
        {
            var line = rawLine.TrimEnd();
            if (line.Length == 0) continue;

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var heading = CreateSelectable("md md-h");
                heading.Inlines!.Add(new Run(line[3..].Trim()));
                PromptPreview.Children.Add(heading);
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                var item = CreateSelectable("md md-item");
                AppendInlineRuns(item, line[2..], "• ");
                PromptPreview.Children.Add(item);
                continue;
            }

            var ordered = OrderedItemRegex.Match(line);
            if (ordered.Success)
            {
                var item = CreateSelectable("md md-item");
                AppendInlineRuns(item, ordered.Groups[2].Value, ordered.Groups[1].Value + ". ");
                PromptPreview.Children.Add(item);
                continue;
            }

            var paragraph = CreateSelectable("md");
            AppendInlineRuns(paragraph, line, null);
            PromptPreview.Children.Add(paragraph);
        }
    }

    private static SelectableTextBlock CreateSelectable(string classes)
    {
        var block = new SelectableTextBlock { Inlines = new InlineCollection() };
        foreach (var cls in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            block.Classes.Add(cls);
        return block;
    }

    private static void AppendInlineRuns(SelectableTextBlock block, string text, string? prefix)
    {
        if (prefix is not null) block.Inlines!.Add(new Run(prefix));
        var pos = 0;
        foreach (Match match in InlineTokenRegex.Matches(text))
        {
            if (match.Index > pos) block.Inlines!.Add(new Run(text[pos..match.Index]));
            var token = match.Value;
            if (token.Length >= 2 && token.StartsWith((char)96) && token.EndsWith((char)96))
            {
                var code = new Run(token[1..^1]);
                code.Classes.Add("md-code");
                block.Inlines!.Add(code);
            }
            else if (token.Length >= 2 && token.StartsWith('【') && token.EndsWith('】'))
            {
                var ph = new Run(token);
                ph.Classes.Add("md-ph");
                block.Inlines!.Add(ph);
            }
            else
            {
                block.Inlines!.Add(new Run(token));
            }
            pos = match.Index + token.Length;
        }
        if (pos < text.Length) block.Inlines!.Add(new Run(text[pos..]));
    }

    /// <summary>切换任务书与题集；两个分区各自滚动，切换不重置对方的滚动位置。</summary>
    private void OnSectionChanged(object? sender, ToggleGroupValueChangedEventArgs e)
    {
        var showTests = string.Equals(e.Value as string, "tests", StringComparison.Ordinal);
        PromptScroll.IsVisible = !showTests;
        TestScroll.IsVisible = showTests;
    }

    private void OnCollapseCategories(object? sender, RoutedEventArgs e)
    {
        CategoryAccordion.CollapseAll();
    }

    /// <summary>复制任务书：显示与复制共用同一份填充后的 <see cref="_promptText"/>，失败只提示不抛出。</summary>
    private async void OnCopyPrompt(object? sender, RoutedEventArgs e)
    {
        if (!_canCopyPrompt)
        {
            Toast.Show(this, "请先选择引擎与模型", ToastKind.Warning);
            return;
        }
        await CopyTextAsync(_promptText, "已复制任务书", null);
    }

    /// <summary>复制纯题面：标题 + 空行 + 题面（不含检查点与依据）。</summary>
    private async void OnCopyQuestion(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: LocalModelTestQuestion question }) return;
        await CopyTextAsync(question.Title + "\n\n" + question.Prompt, "已复制题面", question.Title);
    }

    /// <summary>复制题面 + 检查点：标题 + 空行 + 题面 + 空行 + 检查点（不含依据）。</summary>
    private async void OnCopyQuestionWithCheck(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: LocalModelTestQuestion question }) return;
        await CopyTextAsync(question.Title + "\n\n" + question.Prompt + "\n\n" + question.CheckText,
            "已复制题面+检查点", question.Title);
    }

    /// <summary>复制本类：与增强逐题同源（标题 + 空行 + 题面 + 空行 + 检查点），题间空行分隔，不含依据；e.Handled 防冒泡折叠。</summary>
    private async void OnCopyCategory(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Control { DataContext: LocalModelTestCategory category }) return;
        if (category.Questions.Count == 0)
        {
            Toast.Show(this, "该分类暂无题目", ToastKind.Warning);
            return;
        }
        var text = string.Join("\n\n", category.Questions.Select(q =>
            q.Title + "\n\n" + q.Prompt + "\n\n" + q.CheckText));
        await CopyTextAsync(text, "已复制本类题面", category.Name);
    }

    private async Task CopyTextAsync(string text, string successTitle, string? description)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                Toast.Show(this, "复制失败：剪贴板不可用", ToastKind.Error);
                return;
            }

            await clipboard.SetTextAsync(text);
            if (string.IsNullOrEmpty(description))
                Toast.Show(this, successTitle, ToastKind.Success);
            else
                Toast.Show(this, successTitle, ToastKind.Success, description);
        }
        catch (Exception ex)
        {
            Toast.Show(this, "复制失败：" + ex.Message, ToastKind.Error);
        }
    }
}
