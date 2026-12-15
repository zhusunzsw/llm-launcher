using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using LlmLauncher.ViewModels;

namespace LlmLauncher.Views;

public partial class ClientConnectionPanel : UserControl
{
    public ClientConnectionPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ClientConnectionViewModel vm) vm.CopyTextAsync = CopyAsync;
        };
    }

    private async Task CopyAsync(string value)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
            ?? throw new InvalidOperationException("剪贴板暂不可用");
        await clipboard.SetTextAsync(value);
    }
}
