using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace LlmLauncher;

/// <summary>模型环境变量编辑器：每行一条「变量名=值」，等效于调起引擎前 set 变量名=值。
/// 空行与 # 开头行忽略；容忍行首的 set 前缀（可直接粘贴终端命令）。</summary>
public sealed class EnvDialog : Form
{
    private readonly TextBox _box = new()
    {
        Multiline = true, Dock = DockStyle.Fill,
        ScrollBars = ScrollBars.Both, WordWrap = false,
        Font = new Font("Consolas", 10F),
    };

    private EnvDialog(string modelDisplay, IEnumerable<KeyValuePair<string, string>> current)
    {
        Text = "环境变量 — " + modelDisplay;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(620, 400);

        var hint = new Label
        {
            Dock = DockStyle.Top, Height = 30,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(12, 8, 0, 0),
            Text = "每行一条：变量名=值（等效于调起前 set）。空行与 # 开头行忽略。",
        };

        var buttons = new Panel { Dock = DockStyle.Bottom, Height = 46 };
        var ok     = new Button { Text = "保存", Width = 88, Height = 30 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Width = 76, Height = 30 };
        ok.Location     = new Point(ClientSize.Width - 12 - 88, 8);
        cancel.Location = new Point(ok.Left - 8 - 76, 8);
        ok.Click += (_, _) =>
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
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);

        Controls.Add(_box);       // Fill 先加
        Controls.Add(buttons);    // Bottom
        Controls.Add(hint);       // Top
        AcceptButton = ok;
        CancelButton = cancel;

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
