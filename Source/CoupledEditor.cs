using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal static class CoupledEditor
    {
        public static bool EditLimits(IWin32Window owner, CoupledSafetyLimits current, out CoupledSafetyLimits limits)
        {
            return Edit(owner, "协同安全限值", new[] { "传感器单侧量程 N·m", "目标负载上限 N·m", "过载跳闸阈值 N·m" },
                current == null ? null : new[] { current.SensorRangeNm, current.CoupledMaxTorqueNm, current.OverloadTripNm },
                values => new CoupledSafetyLimits(values[0], values[1], values[2]), "清空限值", out limits);
        }

        public static bool EditLoad(IWin32Window owner, CoupledLoadPlan current, out CoupledLoadPlan load)
        {
            return Edit(owner, "协同负载", new[] { "恒扭矩目标 N·m", "加载斜率 N·m/s" },
                current == null ? null : new[] { current.TargetTorqueNm, current.RampNmPerSecond },
                values => new CoupledLoadPlan(values[0], values[1]), "设为无加载", out load);
        }

        private static bool Edit<T>(IWin32Window owner, string title, string[] names, double[] initial,
            Func<double[], T> make, string removeText, out T value) where T : class
        {
            T result = null;
            using (var dialog = new Form { Text = title, ClientSize = new Size(476, 72 + 44 * names.Length),
                AutoScaleMode = AutoScaleMode.Dpi, Font = new Font("Microsoft YaHei UI", 10), FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false })
            {
                var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(14) };
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 51));
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 49));
                var inputs = new TextBox[names.Length];
                for (int i = 0; i < inputs.Length; i++)
                {
                    table.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
                    table.Controls.Add(new Label { Text = names[i], AutoSize = true, Anchor = AnchorStyles.Left }, 0, i);
                    inputs[i] = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right,
                        Text = initial == null ? "" : initial[i].ToString("G", CultureInfo.CurrentCulture) };
                    table.Controls.Add(inputs[i], 1, i);
                }
                var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
                var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
                var save = new Button { Text = "应用", AutoSize = true };
                var remove = new Button { Text = removeText, AutoSize = true };
                remove.Click += delegate { result = null; dialog.DialogResult = DialogResult.OK; };
                save.Click += delegate
                {
                    try
                    {
                        var values = Array.ConvertAll(inputs, p => double.Parse(p.Text, NumberStyles.Float, CultureInfo.CurrentCulture));
                        result = make(values);
                        dialog.DialogResult = DialogResult.OK;
                    }
                    catch (Exception error) { MessageBox.Show(dialog, error.Message, title); }
                };
                actions.Controls.AddRange(new Control[] { cancel, save, remove });
                table.Controls.Add(actions, 0, names.Length);
                table.SetColumnSpan(actions, 2);
                dialog.Controls.Add(table);
                dialog.AcceptButton = save;
                dialog.CancelButton = cancel;
                bool accepted = dialog.ShowDialog(owner) == DialogResult.OK;
                value = result;
                return accepted;
            }
        }
    }
}
