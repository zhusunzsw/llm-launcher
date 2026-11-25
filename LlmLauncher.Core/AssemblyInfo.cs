using System.Runtime.CompilerServices;

// 核心文件保留 internal 成员与 internal 自检入口；Avalonia App 的程序集名是 LlmLauncher。
[assembly: InternalsVisibleTo("LlmLauncher")]
