using System;

namespace LlmLauncher;

/// <summary>后台线程 → UI 线程的投递守卫（主窗 / 测速窗 / 监控窗共用）。
/// 三个窗体各抄一份同样的三行是历史巧合，语义完全一致：
/// 窗口已释放 → 静默丢弃（关窗后的回调必须成为 no-op，这是设计不是吞异常）；
/// 在 UI 线程上 → 直接执行（不排队，保证与同步调用点顺序一致）；
/// 其它线程 → BeginInvoke 投递（不阻塞后台线程，日志行高吞吐不能等 UI）。</summary>
internal static class UiThread
{
    internal static void Post(System.Windows.Forms.Control owner, Action action)
    {
        if (owner.IsDisposed || !owner.IsHandleCreated) return;
        if (owner.InvokeRequired)
        {
            try { owner.BeginInvoke(action); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }
        else action();
    }
}
