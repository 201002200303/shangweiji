using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Button = MotorWorkbench.WorkbenchButton;

namespace MotorWorkbench
{
    internal sealed class CurveEditor : Form
    {
        public Segment Result;
        private readonly DataGridView points = new DataGridView();
        public CurveEditor(Segment source, ControlMode mode)
        {
            string unit = QueueProgram.Unit(mode);
            double limit = QueueProgram.EncodingPeak(mode);
            Text = "自定义曲线 · 时间 / 控制点";
            Size = new Size(560, 460);
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Microsoft YaHei UI", 10);
            BackColor = Color.FromArgb(240, 245, 251);
            Padding = new Padding(20);
            points.Dock = DockStyle.Fill;
            points.BackgroundColor = Color.White;
            points.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            points.Columns.Add("Time", "时间 (s)");
            points.Columns.Add("Value", "给定 (" + unit + ")");
            points.Columns[0].SortMode = points.Columns[1].SortMode = DataGridViewColumnSortMode.NotSortable;
            if (source != null && source.Times != null)
                for (int i = 0; i < source.Times.Length; i++) points.Rows.Add(source.Times[i], source.Values[i]);
            else
            {
                points.Rows.Add(0, 0);
                points.Rows.Add(1, .2);
                points.Rows.Add(2, 0);
            }
            var note = new Label { Text = "编辑控制点，末行可新增，选中行可按 Delete 删除。\n从 0 秒开始，时间严格递增，点间采用线性插值。", Dock = DockStyle.Top, Height = 58 };
            var apply = UiKit.Button("应用并预览", delegate { }, true);
            apply.Dock = DockStyle.Bottom;
            apply.Click += delegate
            {
                points.EndEdit();
                var times = new List<double>();
                var values = new List<double>();
                foreach (DataGridViewRow row in points.Rows)
                {
                    if (row.IsNewRow) continue;
                    double time, value;
                    if (!double.TryParse(Convert.ToString(row.Cells[0].Value), out time)
                        || !double.TryParse(Convert.ToString(row.Cells[1].Value), out value)
                        || double.IsNaN(time) || double.IsNaN(value) || time < 0 || time > QueueProgram.MaxDuration || double.IsInfinity(time) || double.IsInfinity(value) || Math.Abs(value) > limit
                        || (times.Count == 0 ? time != 0 : time <= times[times.Count - 1]))
                    { MessageBox.Show(this, "请检查第 " + (row.Index + 1) + " 行。时间需从0开始递增且为有限数值，给定在 ±" + limit + " " + unit + "。"); return; }
                    times.Add(time); values.Add(value);
                }
                if (times.Count < 2 || times[times.Count - 1] < QueueProgram.MinimumSegment)
                { MessageBox.Show(this, "至少需要两个控制点，曲线至少 0.05 秒。"); return; }
                Result = new Segment { Mode=mode, Name = source == null ? "自定义曲线" : source.Name, Shape = "CSV", Duration = times[times.Count - 1], Times = times.ToArray(), Values = values.ToArray() };
                DialogResult = DialogResult.OK;
            };
            Controls.Add(points); Controls.Add(note); Controls.Add(apply);
        }
    }
}
