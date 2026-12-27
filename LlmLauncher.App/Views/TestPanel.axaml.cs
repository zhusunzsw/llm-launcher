using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using TKCode.Arc;

namespace LlmLauncher.Views;

/// <summary>
/// 测试页：调参任务书与本地模型题集两个分区。只读页面，不新建 VM，
/// 引擎/模型/显存直接绑定主窗 DataContext；任务书模板 + 选项同源用于显示与复制。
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
        2. 不改任何原参数文件（.txt 只读）；新档另存为【模型名】.【档名】.txt，与模型同目录。
        3. 单次试验只动一个变量；读数不稳（CV 超过 5%）先停下修环境，不要在噪声上搜参。
        4. 只停自己启动的引擎进程；结束前释放显存与临时文件。

        ## 预算
        - 最多加载【次数】次，总墙钟不超过【分钟】分钟。超预算立即停，不“再试最后一个”。

        ## 做法
        1. 先用 --dry-run 打印启动计划，核对显存预算：权重 + KV + 计算缓冲 + 系统预留。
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

    // 选项默认值与 XAML 的 SelectedValues 对齐；ValueChanged 只由人点击触发，代码赋值不触发。
    private string _goal = "decode10";
    private string _tier = "tuned";
    private string _loads = "5";
    private string _minutes = "20";
    private string _vramOverride = "12";

    private string _promptText = string.Empty;

    public TestPanel()
    {
        InitializeComponent();
        CategoryAccordion.ItemsSource = LocalModelTestBank.Categories;
        RefreshPrompt();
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

    /// <summary>任一选项被点选：更新对应字段并重填任务书。</summary>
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

    /// <summary>用当前选择与选项填入所有占位符；显存无读数时用「显存备选」选项值。</summary>
    private void RefreshPrompt()
    {
        var engine = (DataContext as ViewModels.MainViewModel)?.CurrentEngineDisplay;
        var model = (DataContext as ViewModels.MainViewModel)?.SelectedModelFile;
        var vram = (DataContext as ViewModels.MainViewModel)?.VramText;
        _promptText = PromptText
            .Replace("【引擎名】", string.IsNullOrWhiteSpace(engine) ? "【引擎名】" : engine)
            .Replace("【模型文件名】", string.IsNullOrWhiteSpace(model) || model == "—" ? "【模型文件名】" : model)
            // VramText 形如 "12.3 / 24.00 GB 可用"（余量/需求）：只取第一个数当"可用显存"，
            // 避免把整句塞进 "【显存 GB】GB" 造成单位重复；没有读数时用「显存备选」选项值。
            .Replace("【显存 GB】", VramNumber(vram, _vramOverride))
            .Replace("【目标，例：标准测档 decode tok/s 提升 10%，质量不降】",
                     GoalTexts.TryGetValue(_goal, out var goal) ? goal : _goal)
            .Replace("【模型名】", string.IsNullOrWhiteSpace(model) || model == "—"
                         ? "【模型名】" : Path.GetFileNameWithoutExtension(model))
            .Replace("【档名】", _tier)
            .Replace("【次数】", _loads)
            .Replace("【分钟】", _minutes);
        PromptTextBlock.Text = _promptText;
    }

    /// <summary>从 VramText 取可用显存（GB）；无读数时用选项备选值。</summary>
    private static string VramNumber(string? vram, string fallback)
    {
        if (string.IsNullOrWhiteSpace(vram) || vram == "—") return fallback;
        var match = Regex.Match(vram, @"[0-9]+(?:\.[0-9]+)?");
        return match.Success ? match.Value : fallback;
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
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                Toast.Show(this, "复制失败：剪贴板不可用", ToastKind.Error);
                return;
            }

            await clipboard.SetTextAsync(_promptText);
            Toast.Show(this, "已复制任务书", ToastKind.Success);
        }
        catch (Exception ex)
        {
            Toast.Show(this, "复制失败：" + ex.Message, ToastKind.Error);
        }
    }

    /// <summary>复制单题题面；题面与标题来自当前 DataContext，避免另拼一份。</summary>
    private async void OnCopyQuestion(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: LocalModelTestQuestion question })
        {
            return;
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                Toast.Show(this, "复制失败：剪贴板不可用", ToastKind.Error);
                return;
            }

            // 检查点一并复制：实际流程是"复制题面→问模型→回界面核对"，带上检查点省去来回切换。
            await clipboard.SetTextAsync(question.Title + "\n\n" + question.Prompt + "\n\n" + question.CheckText);
            Toast.Show(this, "已复制：" + question.Title, ToastKind.Success);
        }
        catch (Exception ex)
        {
            Toast.Show(this, "复制失败：" + ex.Message, ToastKind.Error);
        }
    }
}
