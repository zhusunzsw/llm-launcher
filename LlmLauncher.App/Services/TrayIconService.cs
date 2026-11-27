using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace LlmLauncher.Services;

/// <summary>托盘四态；对应 AV-02 打包的 tray-idle/run/warn/error.ico。</summary>
public enum TrayState { Idle, Running, Warning, Error }

public interface ITrayIconService
{
    void Attach(
        Application app,
        Action onActivate,
        Action onOpenMonitor,
        Action onToggleModel);

    void SetTrayState(TrayState state, string? runningModel = null);

    void SetCommandState(bool canStart, bool canStop);
}

public sealed class TrayIconService : ITrayIconService
{
    private const string BaseTitle = "本地大模型启动器";
    private readonly Dictionary<TrayState, WindowIcon> _icons = new();
    private TrayIcon? _tray;
    private NativeMenuItem? _toggleItem;
    private bool _canStart;
    private bool _canStop;

    public void Attach(
        Application app,
        Action onActivate,
        Action onOpenMonitor,
        Action onToggleModel)
    {
        if (_tray is not null) return;
        foreach (var state in Enum.GetValues<TrayState>())
        {
            var name = state switch
            {
                TrayState.Idle => "tray-idle",
                TrayState.Running => "tray-run",
                TrayState.Warning => "tray-warn",
                _ => "tray-error",
            };
            var uri = new Uri($"avares://LlmLauncher/Assets/Icons/{name}.ico");
            _icons[state] = new WindowIcon(AssetLoader.Open(uri));
        }
        _tray = TrayIcon.GetIcons(app)?.FirstOrDefault();
        if (_tray is not null)
        {
            _tray.Icon = _icons[TrayState.Idle];
            _tray.ToolTipText = BaseTitle;
            _tray.Clicked += (_, _) => onActivate();

            var monitorItem = new NativeMenuItem { Header = "打开性能监控" };
            monitorItem.Click += (_, _) => onOpenMonitor();
            _toggleItem = new NativeMenuItem { Header = "启动模型" };
            _toggleItem.Click += (_, _) => onToggleModel();

            var menu = _tray.Menu ?? new NativeMenu();
            _tray.Menu = menu;
            var insertAt = Math.Max(0, menu.Items.Count - 1);
            menu.Items.Insert(insertAt, monitorItem);
            menu.Items.Insert(insertAt + 1, _toggleItem);
            ApplyCommandState();
        }
    }

    public void SetTrayState(TrayState state, string? runningModel = null)
    {
        if (_tray is null) return;
        _tray.Icon = _icons.TryGetValue(state, out var icon) ? icon : _icons[TrayState.Idle];
        _tray.ToolTipText = string.IsNullOrEmpty(runningModel)
            ? BaseTitle
            : BaseTitle + " — " + runningModel;
    }

    public void SetCommandState(bool canStart, bool canStop)
    {
        _canStart = canStart;
        _canStop = canStop;
        ApplyCommandState();
    }

    private void ApplyCommandState()
    {
        if (_toggleItem is null) return;
        _toggleItem.Header = _canStop ? "停止模型" : "启动模型";
        _toggleItem.IsEnabled = _canStart || _canStop;
    }
}
