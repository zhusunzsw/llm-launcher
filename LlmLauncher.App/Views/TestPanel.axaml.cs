using System;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using TKCode.Arc;

namespace LlmLauncher.Views;

/// <summary>
/// 测试页：调参任务书与本地模型题集两个分区。只读页面，不新建 VM，
/// 引擎/模型直接绑定主窗 DataContext；任务书常量同源用于显示与复制。
/// </summary>
public partial class TestPanel : UserControl
{
    private const string PromptText = """
        你是本地推理引擎的调参助手。动手前先完整读一遍仓库里的 docs/plan/ai-tuning-protocol.md（AI 调参协议），按它的阶段 0..5 执行，不要跳步。

        ## 这次要调的
        - 引擎：【引擎名】
        - 模型文件：【模型文件名】
        - 可用显存：【显存 GB】GB（另留 1-2 GB 给系统与驱动）
        - 目标：【目标，例：标准测档 decode tok/s 提升 10%，质量不降】

        ## 硬约束
        1. 不改 config.json（程序对它只读）。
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

    public TestPanel()
    {
        InitializeComponent();
        PromptTextBlock.Text = PromptText;
        CategoryAccordion.ItemsSource = LocalModelTestBank.Categories;
    }

    /// <summary>切换任务书与题集；两个分区各自滚动，切换不重置对方的滚动位置。</summary>
    private void OnSectionChanged(object? sender, ToggleGroupValueChangedEventArgs e)
    {
        var showTests = false;
        foreach (var value in e.Values)
        {
            if (string.Equals(value as string, "tests", StringComparison.Ordinal))
            {
                showTests = true;
                break;
            }
        }

        PromptScroll.IsVisible = !showTests;
        TestScroll.IsVisible = showTests;
    }

    private void OnCollapseCategories(object? sender, RoutedEventArgs e)
    {
        CategoryAccordion.CollapseAll();
    }

    /// <summary>复制任务书：显示与复制共用 <see cref="PromptText"/>，失败只提示不抛出。</summary>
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

            await clipboard.SetTextAsync(PromptText);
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

            await clipboard.SetTextAsync(question.Title + "\n\n" + question.Prompt);
            Toast.Show(this, "已复制：" + question.Title, ToastKind.Success);
        }
        catch (Exception ex)
        {
            Toast.Show(this, "复制失败：" + ex.Message, ToastKind.Error);
        }
    }
}
