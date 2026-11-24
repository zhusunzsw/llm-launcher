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
    void Attach(Application app, Action onActivate);
    void SetTrayState(TrayState state, string? runningModel = null);
}

public sealed class TrayIconService : ITrayIconService
{
    private const string BaseTitle = "本地大模型启动器";
    private readonly Dictionary<TrayState, WindowIcon> _icons = new();
    private TrayIcon? _tray;

    public void Attach(Application app, Action onActivate)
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
}
