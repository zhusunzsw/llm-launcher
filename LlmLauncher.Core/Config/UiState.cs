using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LlmLauncher.Core;

/// <summary>跨重启记住上次的引擎 / 模型选择。
/// 单独一个文件、不并入 config.json：config.json 是只读手写配置，
/// 这是「界面状态」（程序自己写、丢了也无害）。运行覆盖另有 runtime-overrides.json。</summary>
public sealed class UiState
{
    [JsonPropertyName("引擎")] public string Engine { get; set; } = string.Empty;

    /// <summary>相对 模型目录 的键（<see cref="ConfigService.ModelKey"/>），换模型根目录也不失效。</summary>
    [JsonPropertyName("模型")] public string Model { get; set; } = string.Empty;

    /// <summary>主窗上次的位置与大小（物理像素）；null = 没存过（按 XAML 默认尺寸居中显示）。
    /// 还原前由窗口自己做屏幕相交校验，屏外一律忽略——见 LlmLauncher.App/Services/WindowGeometry.cs。</summary>
    [JsonPropertyName("主窗")] public Rect? MainWindow { get; set; }

    /// <summary>监控窗上次的位置与大小；null = 没开过（按居中显示）。</summary>
    [JsonPropertyName("监控窗")] public Rect? MonitorWindow { get; set; }

    /// <summary>监控窗是否置顶（常驻看的时候开）。</summary>
    [JsonPropertyName("监控窗置顶")] public bool MonitorTopMost { get; set; }

    /// <summary>Arc 动效级别（Off / Reduced / Full）；读取时无法解析一律回落 Full。
    /// Arc 不读系统偏好，必须自己持久化。字符串而非枚举：解析失败不阻断启动。</summary>
    [JsonPropertyName("动效级别")] public string MotionLevel { get; set; } = "Full";

    /// <summary>电费口径：每千瓦时单价（0 = 不算钱、界面不显示金额）与币种（3 字母，空 = 跟随系统区域）。
    /// 不是机器配置（config.json 只读），跟「动效级别」一样是用户偏好，丢了无害。</summary>
    [JsonPropertyName("电费")] public ElectricityRate Electricity { get; set; } = new();

    /// <summary>上次会话结束时的电量读数：跨重启保留，监控页显示为「上次会话」；新会话开始即清零。</summary>

    /// <summary>最近用过的「引擎 + 模型 + 参数档」组合，最近一次在最前，最多 5 条。
    /// 只是快捷入口：某条用不了（引擎从 config 拿掉、模型文件删了）就在菜单里置灰，不清理不报错。</summary>
    [JsonPropertyName("最近使用")] public List<Recent> Recents { get; set; } = new();

    /// <summary>用户主动固定的组合，只保存选择引用和用途备注，不保存参数或环境变量副本。</summary>
    [JsonPropertyName("常用组合")] public List<Favorite> Favorites { get; set; } = new();

    public sealed class Favorite
    {
        [JsonPropertyName("名称")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("备注")] public string Note { get; set; } = string.Empty;
        [JsonPropertyName("引擎")] public string Engine { get; set; } = string.Empty;
        [JsonPropertyName("模型")] public string Model { get; set; } = string.Empty;
        /// <summary>空串表示默认档；具名档必须仍存在，不能回落到另一个档。</summary>
        [JsonPropertyName("档")] public string Preset { get; set; } = string.Empty;
    }

    public sealed class ElectricityRate
    {
        /// <summary>元/度（或其币种下的等价值）。0 或负数一律当「不算」，不显示费用。</summary>
        [JsonPropertyName("单价")] public double PricePerKwh { get; set; }

        /// <summary>ISO 4217 三字母代码；空 = 用当前区域设置里的货币符号。</summary>
        [JsonPropertyName("币种")] public string Currency { get; set; } = string.Empty;
    }

    public sealed class EnergyUsage
    {
        [JsonPropertyName("显卡Wh")] public double GpuWh { get; set; }
        [JsonPropertyName("CPUWh")] public double CpuWh { get; set; }
        [JsonPropertyName("覆盖秒")] public double CoveredSeconds { get; set; }
        [JsonPropertyName("断档")] public int Gaps { get; set; }
        [JsonPropertyName("时间")] public DateTime At { get; set; }
    }

    public sealed class Recent
    {
        [JsonPropertyName("引擎")] public string Engine { get; set; } = string.Empty;
        /// <summary>同 <see cref="UiState.Model"/>：相对模型目录的键。</summary>
        [JsonPropertyName("模型")] public string Model { get; set; } = string.Empty;
        /// <summary>参数档名（空串 = 默认档）。档文件后来被删了也不影响这条记录，只是回落到默认。</summary>
        [JsonPropertyName("档")] public string Preset { get; set; } = string.Empty;
    }

    /// <summary>窗口矩形。存像素而非比例：换分辨率后由窗口自己判「还在不在屏幕上」再决定是否沿用。</summary>
    public sealed class Rect
    {
        [JsonPropertyName("x")] public int X { get; set; }
        [JsonPropertyName("y")] public int Y { get; set; }
        [JsonPropertyName("w")] public int Width { get; set; }
        [JsonPropertyName("h")] public int Height { get; set; }
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // 路径里的中文不转义成 \uXXXX
    };

    /// <summary>读不到 / 解析失败 → 全空（等于没有记忆），不抛异常、不阻断启动。</summary>
    public static UiState Load(string appRoot)
    {
        try
        {
            var path = Path.Combine(appRoot, "ui-state.json");
            if (!File.Exists(path)) return new UiState();
            var state = JsonSerializer.Deserialize<UiState>(File.ReadAllText(path)) ?? new UiState();
            state.Favorites ??= new List<Favorite>();
            state.Favorites.RemoveAll(f => f is null);
            return state;
        }
        catch { return new UiState(); }
    }

    /// <summary>写失败静默：这只是「记得上次选什么」，不值得让界面报错。</summary>
    public void Save(string appRoot)
    {
        try { File.WriteAllText(Path.Combine(appRoot, "ui-state.json"), JsonSerializer.Serialize(this, Options)); }
        catch { }
    }

    /// <summary>IR-11：序列化往返 + 中文不转义 + 坏文件回落空状态。</summary>
    public static void RunSelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "llm-launcher-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var state = new UiState
            {
                Engine = "引擎甲",
                Model = "模型/乙.gguf",
                MonitorTopMost = true,
                MotionLevel = "Reduced",
                MainWindow = new Rect { X = 1, Y = 2, Width = 800, Height = 600 },
            };
            state.Electricity.PricePerKwh = 0.55;
            state.Electricity.Currency = "CNY";

            state.Recents.Add(new Recent { Engine = "e", Model = "m", Preset = "档一" });
            state.Favorites.Add(new Favorite
            {
                Name = "日常代码", Note = "长文稳定", Engine = "e", Model = "模型/乙.gguf", Preset = "档一",
            });
            state.Save(root);

            var loaded = Load(root);
            Check(loaded.Engine == state.Engine && loaded.Model == state.Model, "ui state round trip");
            Check(loaded.MonitorTopMost, "ui state bool");
            Check(loaded.MainWindow is { Width: 800, Height: 600 }, "ui state rect");
            Check(loaded.Electricity.PricePerKwh == 0.55 && loaded.Electricity.Currency == "CNY", "ui state electricity");

            Check(loaded.Recents.Count == 1 && loaded.Recents[0].Preset == "档一", "ui state recents");
            Check(loaded.Favorites.Count == 1 && loaded.Favorites[0].Name == "日常代码" &&
                  loaded.Favorites[0].Note == "长文稳定" && loaded.Favorites[0].Preset == "档一",
                "ui state favorites round trip");
            Check(File.ReadAllText(Path.Combine(root, "ui-state.json")).Contains("引擎"), "ui state keeps unicode");

            File.WriteAllText(Path.Combine(root, "ui-state.json"), "{\"引擎\":\"legacy\"}");
            Check(Load(root).Favorites.Count == 0, "legacy ui state has empty favorites");
            File.WriteAllText(Path.Combine(root, "ui-state.json"), "{\"常用组合\":null}");
            Check(Load(root).Favorites.Count == 0, "null favorites are normalized");
            FavoriteSelection.RunSelfTest();

            File.WriteAllText(Path.Combine(root, "ui-state.json"), "{ not json");
            Check(Load(root).Engine == string.Empty, "ui state corrupt falls back empty");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("selftest: " + name);
    }
}
