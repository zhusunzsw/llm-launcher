using Avalonia.Media;
using TKCode.Arc.DesignTokens;

namespace LlmLauncher.Theme;

/// <summary>
/// Arc 操作台的唯一色值入口：Program 用它注册语义 token，VM 要画一两个笔画时也从这里取，
/// 不再各自抄一份 RGB（监控页曾因此长出一套 GitHub 调色板）。
/// </summary>
internal static class Palette
{
    public static readonly (string Name, string Hex)[] Tokens =
    {
        (nameof(ArcDesignTokenKind.Background), "#0b0e12"),
        (nameof(ArcDesignTokenKind.Surface), "#151a20"),
        (nameof(ArcDesignTokenKind.SurfaceRaised), "#1a2028"),
        (nameof(ArcDesignTokenKind.SurfaceMuted), "#11161c"),
        (nameof(ArcDesignTokenKind.BorderSubtle), "#202730"),
        (nameof(ArcDesignTokenKind.Border), "#29313b"),
        (nameof(ArcDesignTokenKind.BorderStrong), "#3a4654"),
        (nameof(ArcDesignTokenKind.Foreground), "#e7ebf0"),
        (nameof(ArcDesignTokenKind.TextSecondary), "#a3adba"),
        (nameof(ArcDesignTokenKind.TextMuted), "#768191"),
        (nameof(ArcDesignTokenKind.Accent), "#4ed18a"),
        (nameof(ArcDesignTokenKind.AccentStrong), "#72e6a4"),
        (nameof(ArcDesignTokenKind.AccentSubtle), "#193427"),
        (nameof(ArcDesignTokenKind.AccentForeground), "#07120c"),
        (nameof(ArcDesignTokenKind.Success), "#4ed18a"),
        (nameof(ArcDesignTokenKind.SuccessSubtle), "#183125"),
        (nameof(ArcDesignTokenKind.Warning), "#e8b04a"),
        (nameof(ArcDesignTokenKind.WarningSubtle), "#322a1b"),
        (nameof(ArcDesignTokenKind.Danger), "#ef7c74"),
        (nameof(ArcDesignTokenKind.DangerSubtle), "#352423"),
        (nameof(ArcDesignTokenKind.Series1), "#4ed18a"),
        (nameof(ArcDesignTokenKind.Series2), "#74a9ff"),
        (nameof(ArcDesignTokenKind.ControlTrack), "#232a35"),
    };

    public static readonly Color Background = Color.Parse("#0b0e12");
    public static readonly Color Surface = Color.Parse("#151a20");
    public static readonly Color SurfaceRaised = Color.Parse("#1a2028");
    public static readonly Color SurfaceMuted = Color.Parse("#11161c");
    public static readonly Color BorderSubtle = Color.Parse("#202730");
    public static readonly Color Border = Color.Parse("#29313b");
    public static readonly Color BorderStrong = Color.Parse("#3a4654");
    public static readonly Color Foreground = Color.Parse("#e7ebf0");
    public static readonly Color TextSecondary = Color.Parse("#a3adba");
    public static readonly Color TextMuted = Color.Parse("#768191");
    public static readonly Color Accent = Color.Parse("#4ed18a");
    public static readonly Color AccentStrong = Color.Parse("#72e6a4");
    public static readonly Color AccentSubtle = Color.Parse("#193427");
    public static readonly Color AccentForeground = Color.Parse("#07120c");
    public static readonly Color Success = Color.Parse("#4ed18a");
    public static readonly Color SuccessSubtle = Color.Parse("#183125");
    public static readonly Color Warning = Color.Parse("#e8b04a");
    public static readonly Color WarningSubtle = Color.Parse("#322a1b");
    public static readonly Color Danger = Color.Parse("#ef7c74");
    public static readonly Color DangerSubtle = Color.Parse("#352423");
    public static readonly Color Series1 = Color.Parse("#4ed18a");
    public static readonly Color Series2 = Color.Parse("#74a9ff");
    public static readonly Color ControlTrack = Color.Parse("#232a35");
}
