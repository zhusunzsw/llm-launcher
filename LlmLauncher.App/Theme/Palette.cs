using System;
using System.Globalization;
using Avalonia.Media;
using TKCode.Arc.DesignTokens;

namespace LlmLauncher.Theme;

/// <summary>
/// Calm Console REV 1.1 的 Arc 语义色 token：由 Program 注册，供界面与共享样式引用。
/// 与 Styles/CalmTokens.axaml 共用同一组设计值；两处不能各自漂移。
/// </summary>
internal static class Palette
{
    public static readonly (string Name, string Hex)[] Tokens =
    {
        (nameof(ArcDesignTokenKind.Background), "#0B1118"),
        (nameof(ArcDesignTokenKind.Surface), "#101821"),
        (nameof(ArcDesignTokenKind.SurfaceRaised), "#15202B"),
        (nameof(ArcDesignTokenKind.SurfaceMuted), "#0A1118"),
        (nameof(ArcDesignTokenKind.BorderSubtle), "#182431"),
        (nameof(ArcDesignTokenKind.Border), "#243445"),
        (nameof(ArcDesignTokenKind.BorderStrong), "#5A748E"),
        (nameof(ArcDesignTokenKind.Foreground), "#EDF4FA"),
        (nameof(ArcDesignTokenKind.TextSecondary), "#B9C8D8"),
        (nameof(ArcDesignTokenKind.TextMuted), "#8296AB"),
        (nameof(ArcDesignTokenKind.Accent), "#74ACFF"),
        (nameof(ArcDesignTokenKind.AccentStrong), "#89BBFF"),
        (nameof(ArcDesignTokenKind.AccentSubtle), "#203144"),
        (nameof(ArcDesignTokenKind.AccentForeground), "#06111F"),
        (nameof(ArcDesignTokenKind.Success), "#63DBA7"),
        (nameof(ArcDesignTokenKind.SuccessSubtle), "#1E3539"),
        (nameof(ArcDesignTokenKind.Warning), "#F1B966"),
        (nameof(ArcDesignTokenKind.WarningSubtle), "#2B2F31"),
        (nameof(ArcDesignTokenKind.Danger), "#FF8A96"),
        (nameof(ArcDesignTokenKind.DangerSubtle), "#2C2B36"),
        (nameof(ArcDesignTokenKind.Series1), "#68D3E0"),
        (nameof(ArcDesignTokenKind.Series2), "#B8A9FF"),
        (nameof(ArcDesignTokenKind.Series3), "#74ACFF"),
        (nameof(ArcDesignTokenKind.Series4), "#F1B966"),
        (nameof(ArcDesignTokenKind.ControlTrack), "#1B2938"),
        (nameof(ArcDesignTokenKind.ControlTrackHover), "#223347"),
        (nameof(ArcDesignTokenKind.ControlOn), "#74ACFF"),
        (nameof(ArcDesignTokenKind.ControlOnSubtle), "#203144"),
        (nameof(ArcDesignTokenKind.ControlThumb), "#B6C4D3"),
        (nameof(ArcDesignTokenKind.ControlThumbOn), "#06111F"),
        (nameof(ArcDesignTokenKind.FocusRing), "#74ACFF"),
    };

    /// <summary>按 Arc 语义 token 名从唯一 Tokens 表解析 Color（避免在视图层再抄一份 RGB）。</summary>
    public static Color ColorOf(ArcDesignTokenKind kind) => ColorOf(kind.ToString());

    /// <summary>按 token 名取色；未知 token 直接抛错，避免静默落到错误颜色。</summary>
    public static Color ColorOf(string name)
    {
        foreach (var (token, hex) in Tokens)
        {
            if (!string.Equals(token, name, StringComparison.Ordinal)) continue;
            var s = hex.TrimStart('#');
            if (s.Length == 6 || s.Length == 8)
            {
                var value = uint.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                return s.Length == 8
                    ? Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value)
                    : Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
            }
            throw new FormatException($"Palette token {name} has invalid hex '{hex}'.");
        }
        throw new ArgumentOutOfRangeException(nameof(name), name, "unknown design token");
    }
}
