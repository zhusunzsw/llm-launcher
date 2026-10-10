using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace LlmLauncher;

/// <summary>模型环境变量编辑器：每行一条「变量名=值」，等效于调起引擎前 set 变量名=值。
/// 空行与 # 开头行忽略；容忍行首的 set 前缀（可直接粘贴终端命令）。
/// 界面（控件与布局）全在 EnvDialog.Designer.cs，本文件只管解析/校验/对外入口。</summary>
public sealed partial class EnvDialog : Form
{
    private EnvDialog(string modelDisplay, IEnumerable<KeyValuePair<string, string>> current)
    {
        InitializeComponent();

        Text = "环境变量 — " + modelDisplay;   // 随注入的模型变，不能放 Designer

        // 格式校验挡在这里：有坏行就不许关（DialogResult 不置 OK，用户回去改）
        _ok.Click += (_, _) =>
        {
            if (Parse(_box.Text) == null)
            {
                MessageBox.Show(this, "存在缺少「=」或变量名为空的行，请修正后再保存。",
                    "格式错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        };

        _box.Text = string.Join(Environment.NewLine,
            current.Where(kv => !string.IsNullOrWhiteSpace(kv.Key))
                   .Select(kv => kv.Key + "=" + kv.Value));
    }

    /// <summary>解析「变量名=值」行（后行覆盖同行名）；出现没有「=」或变量名为空的行 → 整体返回 null。</summary>
    public static Dictionary<string, string>? Parse(string text)
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            if (line.StartsWith("set ", StringComparison.OrdinalIgnoreCase)) line = line[4..].Trim();
            var eq = line.IndexOf('=');
            if (eq <= 0) return null;
            res[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return res;
    }

    /// <summary>打开编辑器；保存 → 解析结果，取消 → null。</summary>
    public static Dictionary<string, string>? Edit(IWin32Window? owner, string modelDisplay,
        IEnumerable<KeyValuePair<string, string>> current)
    {
        using var dlg = new EnvDialog(modelDisplay, current);
        return dlg.ShowDialog(owner) == DialogResult.OK ? Parse(dlg._box.Text) : null;
    }
}
