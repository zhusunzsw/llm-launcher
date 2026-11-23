using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LlmLauncher;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // 解析器自检入口：`LlmLauncher.exe --selftest` 无界面跑一遍 LiveGenParser 的格式断言
        // 并打印结果（评审票 T5：自检原先只藏在静态构造里，构建后没法主动验收）。
        // 放在所有窗口/主题初始化之前 —— 这条路径不建任何窗体，直接带退出码结束。
        if (args.Length > 0 && args[0] == "--selftest")
        {
            Environment.Exit(RunSelfTest());
            return;
        }

        // 高分屏（125% / 150% / 多显示器）下，若进程 DPI 不感知，
        // Windows 会把整窗按位图拉伸 → 界面发糊。
        // 声明 PerMonitorV2：WinForms 按当前显示器 DPI 原生渲染，并由 AutoScaleMode.Dpi 缩放布局。
        // 必须在创建任何窗口之前调用。
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        // 必须先于 SetColorMode —— 顺序反过来时，第二个实例会在这行抛
        // InvalidOperationException「SetCompatibleTextRenderingDefault 只能在创建第一个 IWin32Window 之前调用」
        // 而带非零退出码（0xE0434352）死掉。这是模板默认顺序，不要调换。
        Application.SetCompatibleTextRenderingDefault(false);
        // 深色主题：让「由系统绘制、WinForms 改不动」的那几处跟着走深色 ——
        // DropDownList 下拉框（不加这行恒为白底 #fdfdfd）、RichTextBox 滚动条（恒为浅灰 #f0f0f0）、
        // 窗口标题栏、MessageBox。不加的话这几块是界面上最亮的像素，像皮肤没加载完。
        // 必须在创建任何窗口/控件之前调用。
        // 副作用（实测）：开启后所有 FlatStyle 按钮的描边改由系统深色渲染接管，
        // 显式的 FlatAppearance.BorderColor 会被忽略（#2ea043→#9b9b9b、#96423a→#373737）；
        // BackColor / ForeColor 不受影响。换配色前先看这条注释。
        Application.SetColorMode(SystemColorMode.Dark);

        // ---------------- 单实例 ----------------
        // 没有这层保护时，两个实例能各自起一个引擎抢同一个 host:port（实测 37 毫秒即 bind 失败），
        // 也会并发写 bench-history.csv / ui-state.json / config.json.bak。
        // 名字按 exe 路径取哈希：**同一个 exe 只许跑一个**，而另建一份副本（各自一份 config.json、
        // 指向不同引擎/端口）互不影响。`Local\` 前缀 = 每个登录会话各一份。
        var id = InstanceId();

        // 事件必须先建：第二个实例要拿到它，才能叫醒第一个实例（见下）。
        // 两个都是本进程级句柄，Main 退出（= Application.Run 返回）时一并释放。
        using var activate = new EventWaitHandle(
            false, EventResetMode.AutoReset, @"Local\LlmLauncher.Activate." + id);
        using var mutex = new Mutex(
            true, @"Local\LlmLauncher.SingleInstance." + id, out var isFirst);

        if (!isFirst)
        {
            // 已经在跑了 —— 叫它把主窗显示出来（可能缩在托盘里），自己立刻退出。
            // **不弹「已有实例」提示**：双击图标想要的就是「把那个窗口拿出来」，弹框反而多一步。
            activate.Set();
            return;
        }

        var form = new MainForm();

        // AutoReset 事件会把一次 Set 闩住，所以「第二个实例先 Set、本线程后 WaitOne」也不会丢唤醒。
        // 后台线程：进程退出时不需要专门去停它。
        var listener = new Thread(() =>
        {
            while (true)
            {
                try { activate.WaitOne(); }
                catch (ObjectDisposedException) { return; }   // Main 已返回，进程正在退出
                if (form.IsDisposed) return;
                // 句柄还没建 = 本实例自己仍在启动中，主窗马上就会出现，这次唤醒丢掉即可。
                if (!form.IsHandleCreated) continue;
                try { form.BeginInvoke((MethodInvoker)form.ShowFromTray); }
                catch (ObjectDisposedException) { return; }   // 窗体正在销毁
                catch (InvalidOperationException) { }         // 句柄刚好没了，等下一次
            }
        })
        { IsBackground = true, Name = "单实例唤醒" };
        listener.Start();

        Application.Run(form);
    }

    /// <summary>
    /// 显式触发 <see cref="Core.LiveGenParser"/> 的静态构造（自检断言就在那里面，
    /// 见该文件「自检」段）。断言不过时静态构造抛 InvalidOperationException，
    /// 运行时包成 TypeInitializationException —— 这里剥出内层消息打印，退出码 1。
    /// </summary>
    private static int RunSelfTest()
    {
        // WinExe 默认不挂控制台；挂回调用方的控制台，输出才能被脚本/终端看到。
        AttachConsole(ATTACH_PARENT_PROCESS);
        try
        {
            RuntimeHelpers.RunClassConstructor(typeof(Core.LiveGenParser).TypeHandle);
            Core.LaunchPlanBuilder.RunSelfTest();
            Core.ConfigService.RunSelfTest();
            Core.CatalogService.RunSelfTest();
            Core.ParamService.RunSelfTest();
            Data.EngineCapabilities.RunSelfTest();
            Core.BenchmarkService.RunSelfTest();
            Core.BenchmarkRunner.RunSelfTest();
            Core.EngineOutputHub.RunSelfTest();
            Core.LauncherService.RunSelfTest();
            Console.WriteLine("selftest OK: LiveGenParser、能力声明、配置状态、目录快照、参数诊断、LaunchPlan、输出 Hub 与运行会话断言全部通过");
            return 0;
        }
        catch (TypeInitializationException e)
        {
            Console.WriteLine(e.InnerException?.Message ?? e.Message);
            return 1;
        }
        catch (Exception e)
        {
            Console.WriteLine(e.Message);
            return 1;
        }
    }

    private const int ATTACH_PARENT_PROCESS = -1;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    /// <summary>
    /// 按 exe 路径算一个稳定的短 id —— 「同一个程序」共用一个实例槽位，
    /// 仓库里另建一份副本（各自的 config.json）则各跑各的。
    /// </summary>
    private static string InstanceId()
    {
        var path = (Environment.ProcessPath ?? Application.ExecutablePath).ToLowerInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..16];
    }
}
