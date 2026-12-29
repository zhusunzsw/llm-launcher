using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Avalonia;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Fonts;

namespace LlmLauncher;

static class Program
{
    /// <summary>单实例唤醒事件；由 Main 创建并持有到进程退出，App 的 watcher 线程在后台等它。</summary>
    internal static EventWaitHandle? ActivateEvent { get; private set; }

    [STAThread]
    static void Main(string[] args)
    {
        // 测试/隔离启动：`--state-root <目录>` 把 config.json、ui-state.json、日志等全部转到该目录。
        var stateRootError = ParseStateRoot(args, out var stateRoot, out var launchArgs);
        if (stateRootError is not null)
        {
            FailStartupArgument(stateRootError);
            return;
        }
        if (stateRoot is not null)
        {
            try
            {
                Core.StateDirectory.UseRoot(stateRoot);
            }
            catch (Exception ex)
            {
                FailStartupArgument("--state-root 无效：" + ex.Message);
                return;
            }
        }
        args = launchArgs;

        // 版本入口：`LlmLauncher.exe --version` 在 Avalonia 初始化前输出产品版本（含 git 短哈希）并退出 0。
        if (args.Length > 0 && (args[0] == "--version" || args[0] == "-v"))
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
            try { Console.OutputEncoding = Encoding.UTF8; } catch (Exception) { }
            Console.WriteLine("LlmLauncher " + ProductVersion());
            Environment.Exit(0);
            return;
        }

        // 解析器自检入口：`LlmLauncher.exe --selftest` 无界面跑一遍全部内部断言，
        // 在 Avalonia 初始化之前带退出码结束（不建窗口、不起 Dispatcher）。
        if (args.Length > 0 && args[0] == "--selftest")
        {
            Environment.Exit(RunSelfTest());
            return;
        }

        // 无界面测速入口：LlmLauncher.exe --bench ...，同样在 Avalonia 初始化与单实例锁之前，
        // 带退出码结束；WinExe 默认不挂控制台，先挂回调用方控制台（与 --selftest 同一路径）。
        if (args.Length > 0 && args[0] == "--bench")
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
            try { Console.OutputEncoding = Encoding.UTF8; } catch (Exception) { }
            Environment.Exit(Core.BenchCli.Run(args[1..], Console.Out, Console.Error));
            return;
        }

        // 单实例：按 exe 路径算 id —— 同一个 exe 只许跑一个，另建副本互不影响。
        // Mutex / EventWaitHandle 必须活到 lifetime 结束，所以用 using var 包住 Main 整体。
        var id = InstanceId();

        // 事件必须先建：第二个实例要拿到它，才能叫醒第一个实例。
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, id + ".Activate");
        using var mutex = new Mutex(true, id + ".SingleInstance", out var isFirst);
        ActivateEvent = activate;

        if (!isFirst)
        {
            // 已在运行：叫它把主窗显示出来，自己静默退出（不弹提示）。
            activate.Set();
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>取出 --state-root 及其目录参数；其余参数原样交给后续入口/Avalonia。</summary>
    private static string? ParseStateRoot(string[] args, out string? stateRoot, out string[] remaining)
    {
        stateRoot = null;
        remaining = args;
        var kept = new List<string>(args.Length);
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] != "--state-root")
            {
                kept.Add(args[i]);
                continue;
            }

            if (stateRoot is not null) return "--state-root 只能指定一次。";
            if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                return "--state-root 需要一个目录路径。";
            stateRoot = args[++i];
        }

        remaining = kept.ToArray();
        return null;
    }

    private static void FailStartupArgument(string message)
    {
        AttachConsole(ATTACH_PARENT_PROCESS);
        try { Console.OutputEncoding = Encoding.UTF8; } catch (Exception) { }
        Console.Error.WriteLine(message);
        Environment.Exit(2);
    }

    /// <summary>Arc token 注册：Arc 语义色在 Theme/Palette.cs，补充的控件/字号/间距/圆角资源在 Styles/CalmTokens.axaml。</summary>
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
                     .UseWin32()
                     .UseSkia()
                     .UseHarfBuzz()
                     .WithInterFont()
                     .WithArcFonts()
                     .UseArc(a => a.UseArcControls()
                                   .WithTheme(t =>
                                   {
                                       t.Appearance(ArcAppearance.Dark).Accent(ArcAccentPreset.Green);
                                       foreach (var (name, hex) in LlmLauncher.Theme.Palette.Tokens) t.Token(name, hex);
                                   }));

    /// <summary>
    /// 显式触发 <see cref="Core.LiveGenParser"/> 的静态构造（自检断言就在那里面），
    /// 并依次跑 Core 各模块的自检。失败时输出当前模块名和完整异常到 stderr。
    /// </summary>
    private static int RunSelfTest()
    {
        // WinExe 默认不挂控制台；挂回调用方的控制台，输出才能被脚本/终端看到。
        AttachConsole(ATTACH_PARENT_PROCESS);
        var stage = "startup";
        try
        {
            RunSelfTestStage(ref stage, "LiveGenParser", () => RuntimeHelpers.RunClassConstructor(typeof(Core.LiveGenParser).TypeHandle));
            RunSelfTestStage(ref stage, "LaunchPlanBuilder", Core.LaunchPlanBuilder.RunSelfTest);
            RunSelfTestStage(ref stage, "ReadyProbe", Core.ReadyProbe.RunSelfTest);
            RunSelfTestStage(ref stage, "ClientConnectionCheck", Core.ClientConnectionCheck.RunSelfTest);
            RunSelfTestStage(ref stage, "ConfigService", Core.ConfigService.RunSelfTest);
            RunSelfTestStage(ref stage, "UiState", Core.UiState.RunSelfTest);
            RunSelfTestStage(ref stage, "CatalogService", Core.CatalogService.RunSelfTest);
            RunSelfTestStage(ref stage, "CatalogDirectoryWalker", Core.CatalogDirectoryWalker.RunSelfTest);
            RunSelfTestStage(ref stage, "ParamService", Core.ParamService.RunSelfTest);
            RunSelfTestStage(ref stage, "ParamImportService", Core.ParamImportService.RunSelfTest);
            RunSelfTestStage(ref stage, "ParamSelectionReader", Core.ParamSelectionReader.RunSelfTest);
            RunSelfTestStage(ref stage, "LogFile", Core.LogFile.RunSelfTest);
            RunSelfTestStage(ref stage, "SoftwareLog", Core.SoftwareLog.RunSelfTest);
            RunSelfTestStage(ref stage, "EngineCapabilities", Data.EngineCapabilities.RunSelfTest);
            RunSelfTestStage(ref stage, "BenchmarkService", Core.BenchmarkService.RunSelfTest);
            RunSelfTestStage(ref stage, "BenchmarkRunner", Core.BenchmarkRunner.RunSelfTest);
            RunSelfTestStage(ref stage, "EngineOutputHub", Core.EngineOutputHub.RunSelfTest);
            RunSelfTestStage(ref stage, "LogFeed", Core.LogFeed.RunSelfTest);
            RunSelfTestStage(ref stage, "LauncherService", Core.LauncherService.RunSelfTest);
            RunSelfTestStage(ref stage, "BenchCli", Core.BenchCli.RunSelfTest);
            RunSelfTestStage(ref stage, "DiagnosticsPackage", Core.DiagnosticsPackage.RunSelfTest);
            RunSelfTestStage(ref stage, "ModelImportService", Core.ModelImportService.RunSelfTest);
            RunSelfTestStage(ref stage, "SystemSampler", Core.SystemSampler.RunSelfTest);
            RunSelfTestStage(ref stage, "MonitorViewModel", ViewModels.MonitorViewModel.RunSelfTest);
            RunSelfTestStage(ref stage, "BenchViewModel", ViewModels.BenchViewModel.RunSelfTest);
            RunSelfTestStage(ref stage, "CrashLog", Services.CrashLog.RunSelfTest);
            Console.WriteLine("selftest OK: LiveGenParser、能力声明、配置状态、目录快照、参数诊断、LaunchPlan、就绪探测、测速统计与历史 CSV、界面状态、引擎/软件/崩溃日志、输出 Hub、运行会话与无界面测速参数断言全部通过");
            return 0;
        }
        catch (Exception e)
        {
            var failure = e;
            while (failure is TypeInitializationException tie && tie.InnerException is not null)
                failure = tie.InnerException;
            Console.Error.WriteLine($"SELFTEST FAIL [{stage}]: {failure.GetType().Name}: {failure.Message}");
            Console.Error.WriteLine(failure.ToString());
            return 1;
        }
    }

    private static void RunSelfTestStage(ref string stage, string name, Action action)
    {
        stage = name;
        action();
    }

    /// <summary>产品版本：优先 InformationalVersion（含 +git 短哈希），回退程序集版本。</summary>
    private static string ProductVersion()
    {
        var info = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return string.IsNullOrWhiteSpace(info)
            ? typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"
            : info;
    }

    private const int ATTACH_PARENT_PROCESS = -1;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    /// <summary>
    /// 按 exe 路径算一个稳定的短 id —— 「同一个程序」共用一个实例槽位，
    /// 仓库里另建一份副本（各自的 config.json）则各跑各的。`Local\` 前缀 = 每个登录会话各一份。
    /// </summary>
    private static string InstanceId()
    {
        var path = (Environment.ProcessPath ??
                    System.IO.Path.Combine(AppContext.BaseDirectory, "LlmLauncher.exe")).ToLowerInvariant();
        return @"Local\LlmLauncher." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..16];
    }
}
