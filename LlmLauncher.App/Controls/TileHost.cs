using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace LlmLauncher.Controls;

/// <summary>#77 监控读数格根：无模板 ContentControl，仅补 AutomationPeer，让 tile-NN 与可读名进入 UIA 树。</summary>
public sealed class TileHost : ContentControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);
}
