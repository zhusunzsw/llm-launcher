using System.Runtime.CompilerServices;

// 核心文件按原样搬入，保留 internal 成员与 internal 自检入口；实际调用方在别的程序集。
// LlmLauncher = 过渡期 WinForms exe（--selftest 入口暂由它承载）；
// LlmLauncher.App = AV-02 起的 Avalonia 新 UI。
[assembly: InternalsVisibleTo("LlmLauncher")]
[assembly: InternalsVisibleTo("LlmLauncher.App")]
