using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TKCode.Arc;

namespace LlmLauncher.Dialogs;

/// <summary>打开「电费设置」时的现状：每千瓦时单价（0 = 不算钱）与币种代码（空 = 跟随系统）。</summary>
public sealed record ElectricityEditRequest(double PricePerKwh, string Currency);

/// <summary>保存后的值；<see cref="PricePerKwh"/> 为 0 表示关闭费用显示。</summary>
public sealed record ElectricityEditResult(double PricePerKwh, string Currency);

/// <summary>电费设置：两行（单价 / 币种）。不写说明段 —— 留空或 0 即不算钱，由占位符表达。</summary>
public sealed partial class ElectricityDialog : UserControl
{
    private const double MaxPrice = 1000;   // 与 Strata 同一上限：超过 1000 一定是打错了

    private TaskCompletionSource<ElectricityEditResult?>? _pending;
    private ElectricityEditResult? _result;

    public ElectricityDialog() => InitializeComponent();

    /// <summary>打开对话框；保存 → 新值，取消 / Esc / 遮罩 → null。</summary>
    public async Task<ElectricityEditResult?> EditAsync(Visual owner, ElectricityEditRequest request)
    {
        _ = owner;   // Dialog 常驻 owner 的视觉树；owner 只用于保留模态入口语义
        Dlg.Title = "电费设置";
        PriceBox.Text = request.PricePerKwh > 0
            ? request.PricePerKwh.ToString("0.####", CultureInfo.CurrentCulture)
            : string.Empty;
        CurrencyBox.Text = request.Currency;
        ClearValidation();
        _result = null;
        _pending = new TaskCompletionSource<ElectricityEditResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dlg.IsOpen = true;
        return await _pending.Task.ConfigureAwait(true);
    }

    private void OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (ValidationAlert.IsOpen) ClearValidation();
    }

    private void OnDialogClosing(object? sender, OverlayClosingEventArgs e)
    {
        if (e.Result is not string result || result != "save") return;

        var text = (PriceBox.Text ?? string.Empty).Trim();
        var price = 0.0;
        if (text.Length > 0
            && !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out price)
            && !double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out price))
        {
            e.Cancel = true;
            ShowValidation("单价不是数字。");
            return;
        }
        if (price < 0 || price >= MaxPrice)
        {
            e.Cancel = true;
            ShowValidation($"单价要在 0 到 {MaxPrice:0} 之间；填 0 或留空 = 不算电费。");
            return;
        }

        var currency = (CurrencyBox.Text ?? string.Empty).Trim().ToUpperInvariant();
        if (currency.Length > 0 && !IsCurrencyCode(currency))
        {
            e.Cancel = true;
            ShowValidation("币种写三字母代码（如 CNY、USD），或留空跟随系统。");
            return;
        }

        _result = new ElectricityEditResult(price, currency);
    }

    private void OnDialogClosed(object? sender, OverlayClosedEventArgs e)
    {
        Dlg.IsOpen = false;
        var pending = _pending;
        _pending = null;
        pending?.TrySetResult(_result);
    }

    private static bool IsCurrencyCode(string value)
    {
        if (value.Length != 3) return false;
        foreach (var ch in value)
            if (ch is < 'A' or > 'Z') return false;
        return true;
    }

    private void ShowValidation(string message)
    {
        ValidationAlert.Content = message;
        ValidationAlert.IsOpen = true;
    }

    private void ClearValidation() => ValidationAlert.IsOpen = false;
}
