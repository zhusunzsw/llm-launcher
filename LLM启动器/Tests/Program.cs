using System;
using System.Text;
using Tests;

public static class Program
{
    public static int Main(string[] args)
    {
        // UTF-8 探针模式：向 stdout 输出固定中文串后退出，供 LauncherService 编码测试自启动。
        // 用 Contains 而非 args[0]：LauncherService 经 BuildArgs 启动时模型路径恒占首参，
        // 本 flag 来自 DefaultArgs 排在其后；探针必须对真实启动顺序不敏感。
        if (args.Contains("--probe-utf8"))
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.Write("加载模型: 大模型启动器/模型/models/Qwen3.8-27B 完成 ✓");
            return 0;
        }

        ConfigServiceTests.Register();
        EngineServiceTests.Register();
        ModelServiceTests.Register();
        ParamServiceTests.Register();
        LauncherServiceTests.Register();
        return TestRunner.RunAll();
    }
}
