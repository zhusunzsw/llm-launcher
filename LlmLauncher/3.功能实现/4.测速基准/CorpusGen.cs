using System;
using System.Text;

namespace LlmLauncher.Core;

/// <summary>测速语料种类。三语料对照才能说清投机解码的真实收益（外部白皮书 §6.2，未入库：
/// 数数字（可预测）draft 12 → 600 tok/s，随机四位数（不可预测）→ 184 tok/s，散文居中）。</summary>
public enum BenchCorpus { Counting, RandomDigits, Prose, Custom }

/// <summary>语料生成器。token 数按白皮书口径标定（数数字 1..300 ≈ 1,100 token ⇒ ≈3.7 token/个；
/// 随机四位数 ≈3 token/个）；估算只用于凑目标长度，真实题面 token 数以引擎自报为准。</summary>
public static class CorpusGen
{
    /// <summary>数数字指令必须带**终点**（数到 n+10000 为止）：无界的「接着往下数」会被部分模型
    /// （实测 Swift-RCO IQ3_S，贪心解码）理解成一问一答——输出「301」就 EOS（finish=stop token，
    /// 4/1000 未跑满，decode 读数全废）；带终点后同模型同参数跑满 200/200（finish=length）。
    /// 终点取 n+10000：任何 max_tokens（≤1000 出 ≈ 265 个数）都到不了，稳稳触发 length 截断。</summary>
    public static string CountInstruction(int lastNumber) =>
        $"接着往下数，一直数到 {lastNumber + 10_000} 为止，用空格分隔，只输出数字。";

    public const string RandomInstruction = "把上面的数字按原顺序重新输出，用空格分隔，只输出数字。";
    public const string ProsePrompt =
        "请详细解释大语言模型推理过程中 prefill 阶段与 decode 阶段的计算特征差异，包括两者在内存访问模式、"
        + "算术强度、批处理策略上的不同，以及针对 GPU 和 CPU 各自的常见优化手段。";

    /// <summary>数数字语料：1 2 3 … N + 带终点的续数指令（N 按目标 token 数标定）。</summary>
    public static string Counting(int targetTokens)
    {
        var n = Math.Max(8, (int)(targetTokens / 3.78));
        var sb = new StringBuilder(n * 5);
        for (var i = 1; i <= n; i++) sb.Append(i).Append(' ');
        sb.Append('\n').Append(CountInstruction(n));
        return sb.ToString();
    }

    /// <summary>随机四位数语料（不可预测输出 ⇒ 投机头最差情形）。</summary>
    public static string RandomFour(int targetTokens, int seed) => RandomFourList(targetTokens, seed).Prompt;

    /// <summary>同上，但返回原始数字列表（复用测试要对「第 N 个数字」打分）。</summary>
    public static (string Prompt, int[] Numbers) RandomFourList(int targetTokens, int seed)
    {
        var n = Math.Max(8, targetTokens / 3);
        var rng = new Random(seed);
        var nums = new int[n];
        var sb = new StringBuilder(n * 6);
        for (var i = 0; i < n; i++)
        {
            nums[i] = rng.Next(1000, 10000);
            sb.Append(nums[i]).Append(' ');
        }
        sb.Append('\n').Append(RandomInstruction);
        return (sb.ToString(), nums);
    }

    public static string Display(BenchCorpus c) => c switch
    {
        BenchCorpus.Counting    => "数数字",
        BenchCorpus.RandomDigits => "随机四位数",
        BenchCorpus.Prose       => "散文",
        _                       => "自定义",
    };
}
