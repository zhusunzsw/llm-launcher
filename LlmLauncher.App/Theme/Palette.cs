using TKCode.Arc.DesignTokens;

namespace LlmLauncher.Theme;

/// <summary>
/// Arc 操作台的语义色值 token：由 Program 注册，供界面通过 Arc 主题引用。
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
}
