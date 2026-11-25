using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Threading;

namespace LlmLauncher.Services;

/// <summary>双通道通知：窗口可见直接弹 Notification；不可见入队并回显到状态栏旁的真实 TextBlock，
/// ShowFromTrayCore 恢复窗口时 flush。BenchForm.Notify 后续（AV-07）复用同一实例。</summary>
public interface INotificationService
{
    void Attach(Window window, TextBlock echo);
    void Show(string title, string message, NotificationType type = NotificationType.Information);
    void Flush();
}

public sealed class NotificationService : INotificationService
{
    private const int MaxPending = 30;
    private sealed record Pending(string Title, string Message, NotificationType Type);

    private readonly Queue<Pending> _pending = new();
    private readonly Queue<string> _echoLines = new();
    private Window? _window;
    private TextBlock? _echo;
    private WindowNotificationManager? _manager;

    public void Attach(Window window, TextBlock echo)
    {
        _window = window;
        _echo = echo;
        _manager ??= new WindowNotificationManager(window);
    }

    public void Show(string title, string message, NotificationType type = NotificationType.Information)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Show(title, message, type));
            return;
        }
        var w = _window;
        if (w is not null && w.IsVisible && w.WindowState != WindowState.Minimized)
        {
            Push(title, message, type);
            return;
        }
        // 窗口不可见：Notification 看不到，入队 + 回显（验收读真实控件文本）。
        _pending.Enqueue(new Pending(title, message, type));
        while (_pending.Count > MaxPending) _pending.Dequeue();
        if (_echo is not null)
        {
            _echoLines.Enqueue(title + "：" + message);
            while (_echoLines.Count > MaxPending) _echoLines.Dequeue();
            _echo.Text = string.Join("\n", _echoLines);
        }
    }

    public void Flush()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Flush);
            return;
        }
        while (_pending.Count > 0)
        {
            var p = _pending.Dequeue();
            Push(p.Title, p.Message, p.Type);
        }
    }

    private void Push(string title, string message, NotificationType type)
    {
        if (_manager is null) return;
        try
        {
            _manager.Show(new Notification(title, message, type, TimeSpan.FromSeconds(5)));
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }
}
