using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using LlmLauncher.Core;

namespace LlmLauncher.Services;

/// <summary>窗口几何 ↔ UiState.Rect（物理像素）。AV-08 监控窗复用同一 helper。</summary>
public static class WindowGeometry
{
    private const int MinVisible = 64;

    /// <summary>取当前正常态几何；最小化/最大化时调用方传 last-normal。</summary>
    public static UiState.Rect Capture(Window window)
    {
        var scaling = window.RenderScaling > 0 ? window.RenderScaling : 1;
        return new UiState.Rect
        {
            X = window.Position.X,
            Y = window.Position.Y,
            Width = (int)Math.Round(window.Width * scaling),
            Height = (int)Math.Round(window.Height * scaling),
        };
    }

    /// <summary>还原几何：任一屏幕 WorkingArea 与该矩形无交集即忽略（屏外回退）。返回是否成功。</summary>
    public static bool Restore(Window window, UiState.Rect? rect)
    {
        if (rect is null || rect.Width <= 0 || rect.Height <= 0) return false;
        var screens = window.Screens?.All ?? Array.Empty<Screen>();
        Screen? hit = null;
        foreach (var screen in screens)
        {
            if (Intersects(rect, screen.WorkingArea)) { hit = screen; break; }
        }
        if (hit is null) return false;

        var scaling = hit.Scaling > 0 ? hit.Scaling : (window.RenderScaling > 0 ? window.RenderScaling : 1);
        window.Position = new PixelPoint(rect.X, rect.Y);
        window.Width = Math.Max(window.MinWidth, rect.Width / scaling);
        window.Height = Math.Max(window.MinHeight, rect.Height / scaling);
        return true;
    }

    /// <summary>供 AV-08 复用：矩形是否至少有一块落在某块可用工作区内。</summary>
    public static bool IsOnScreen(UiState.Rect? rect, Window window)
    {
        if (rect is null) return false;
        foreach (var screen in window.Screens?.All ?? Array.Empty<Screen>())
            if (Intersects(rect, screen.WorkingArea)) return true;
        return false;
    }

    private static bool Intersects(UiState.Rect r, PixelRect area)
        => r.X < area.Right - MinVisible && r.X + r.Width > area.X + MinVisible &&
           r.Y < area.Bottom - MinVisible && r.Y + r.Height > area.Y + MinVisible;
}
