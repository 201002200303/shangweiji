using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using ScottPlot;

namespace MotorWorkbench
{
    // A missing reading is a gap in both the interactive chart and its exported copy.
    internal sealed class InstrumentSample
    {
        public double Seconds;
        public double?[] Values;
        internal static readonly string[] Columns = {
            "feedback_position_deg", "feedback_rpm", "external_torque_target_nm", "external_torque_nm",
            "feedback_phase_current_a", "dac_meas_mv", "bus_voltage_v", "bus_power_w", "ntc_c"
        };
        public static InstrumentSample FromBoard(double seconds, BoardReading reading, double? commandTarget = null)
        {
            var p = reading.Point;
            bool bus = p.PowerAgeMs <= 200;
            return new InstrumentSample { Seconds = seconds, Values = new double?[] {
                p.AngleAgeMs <= 200 ? p.AngleMilliDegrees / 1000.0 : (double?)null,
                reading.SpeedRpm, reading.TargetTorqueNm, reading.TorqueNm,
                reading.SpeedRpm.HasValue ? p.MotorCurrentMilliA / 1000.0 : (double?)null,
                reading.DacMeasuredMv / 1000.0, bus ? p.BusMilliV / 1000.0 : (double?)null,
                bus ? p.BusMilliV * (double)p.BusCurrentMilliA / 1e6 : (double?)null,
                p.NtcAgeMs <= 200 ? p.NtcCentiC / 100.0 : (double?)null,
                commandTarget,
                p.DacAgeMs <= 200 ? p.DacCommandMilliV / 1000.0 : (double?)null,
                bus ? p.BusCurrentMilliA / 1000.0 : (double?)null,
                p.MotorAgeMs <= 200 ? p.MotorCentiC / 100.0 : (double?)null
            }};
        }
    }

    internal static class InstrumentPlot
    {
        internal static readonly string[] Labels = {
            "累计角度 (°)", "转速 (rpm)", "目标制动扭矩 (N·m)", "DYN-200 (N·m)",
            "相电流 (A)", "OUT1 回采 (V)", "母线 (V)", "母线功率 (W)", "NTC (°C)",
            "主控给定", "OUT1 指令 (V)", "母线电流 (A)", "电机温度 (°C)"
        };
        internal static readonly string[] Groups = { "运动", "制动与相电流", "母线与温度" };
        internal static readonly int[][] Channels = {
            new[] { 0, 1, 9 },
            new[] { 2, 3, 4, 10, 5 },
            new[] { 6, 11, 7, 8, 12 }
        };

        internal static void Draw(Plot plot, IList<InstrumentSample> points, int group, bool[] enabled = null)
        {
            int[] chs = group >= 0 && group < Channels.Length
                ? Channels[group]
                : Enumerable.Range(0, Labels.Length).ToArray();
            DrawChannels(plot, points, chs, group, enabled);
        }

        internal static void DrawChannels(Plot plot, IList<InstrumentSample> points, int[] chs, int group, bool[] enabled = null)
        {
            plot.Clear();
            double[] x = points.Select(p => p.Seconds).ToArray();
            bool plotted = false;
            bool useAxis2 = group == 0 || group == 2;
            foreach (int i in chs)
            {
                if (enabled != null && (i >= enabled.Length || !enabled[i])) continue;
                if (!points.Any(p => p.Values != null && i < p.Values.Length && p.Values[i].HasValue)) continue;
                var line = plot.AddScatter(x, points.Select(p => (p.Values != null && i < p.Values.Length ? p.Values[i] : null) ?? double.NaN).ToArray(),
                    lineWidth: 1.8f, markerSize: x.Length == 1 ? 4 : 0, label: Labels[i]);
                line.OnNaN = ScottPlot.Plottable.ScatterPlot.NanBehavior.Gap;
                if (useAxis2 && (i == 1 || i == 7)) line.YAxisIndex = 1;
                plotted = true;
            }
            plot.XLabel("时间 (s)");
            plot.YLabel(group == 0 ? "角度 / 给定" : group == 1 ? "扭矩 / 电流 / 电压" : group == 2 ? "电压 / 电流 / 温度" : "多通道叠加值");
            plot.YAxis2.Ticks(useAxis2);
            plot.YAxis2.Label(group == 0 ? "转速 (rpm)" : group == 2 ? "功率 (W)" : "");
            plot.Legend(plotted, Alignment.UpperRight);
            if (plotted) plot.AxisAuto();
        }

        internal static void WriteHtml(TextWriter writer, IList<InstrumentSample> samples)
        {
            if (samples.Count == 0) return;
            for (int i = 0; i < Groups.Length; i++)
            {
                if (!Channels[i].Any(ch => samples.Any(s => s.Values != null && ch < s.Values.Length && s.Values[ch].HasValue))) continue;
                var plot = new Plot(2400, 840);
                Draw(plot, samples, i);
                using (var bitmap = plot.Render())
                using (var bytes = new MemoryStream())
                {
                    bitmap.SetResolution(300, 300);
                    bitmap.Save(bytes, ImageFormat.Png);
                    writer.WriteLine("<section><h2>" + Groups[i] + "</h2><img style='width:100%;height:auto' alt='" +
                        Groups[i] + "' src='data:image/png;base64," + Convert.ToBase64String(bytes.ToArray()) + "'></section>");
                }
            }
        }
    }

    internal sealed class InstrumentMonitor : UserControl
    {
        private readonly ComboBox viewMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
        private readonly ComboBox spanBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 96 };
        private readonly CheckBox[] channelChecks = new CheckBox[InstrumentPlot.Labels.Length];
        private readonly FormsPlot[] plots = new[] {
            new FormsPlot { Dock = DockStyle.Fill },
            new FormsPlot { Dock = DockStyle.Fill },
            new FormsPlot { Dock = DockStyle.Fill }
        };
        private readonly TableLayoutPanel grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        private readonly Queue<InstrumentSample> recent = new Queue<InstrumentSample>();
        private readonly double[] spanSeconds = { 10, 30, 60, double.MaxValue };

        internal InstrumentMonitor()
        {
            Dock = DockStyle.Fill;
            BackColor = Color.White;

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(8, 4, 8, 4), BackColor = Color.FromArgb(248, 250, 252) };
            viewMode.Items.AddRange(new object[] { "三图分栏（全部监控）", "单图自由叠加", "仅运动", "仅制动与相电流", "仅母线与温度" });
            viewMode.SelectedIndex = 0;
            viewMode.SelectedIndexChanged += delegate { UpdateLayoutMode(); Redraw(); };

            spanBox.Items.AddRange(new object[] { "10 秒", "30 秒", "1 分钟", "全部" });
            spanBox.SelectedIndex = 0;
            spanBox.SelectedIndexChanged += delegate { Redraw(); };

            top.Controls.Add(new Label { AutoSize = true, Text = "视图:", Margin = new Padding(2, 6, 4, 0) });
            top.Controls.Add(viewMode);
            top.Controls.Add(new Label { AutoSize = true, Text = "窗口:", Margin = new Padding(8, 6, 4, 0) });
            top.Controls.Add(spanBox);

            var checkAll = new Button { Text = "全选", AutoSize = true, Height = 26, Margin = new Padding(8, 1, 2, 1) };
            checkAll.Click += delegate { SetAllChecks(true); };
            var clearAll = new Button { Text = "全不选", AutoSize = true, Height = 26, Margin = new Padding(2, 1, 8, 1) };
            clearAll.Click += delegate { SetAllChecks(false); };
            top.Controls.Add(checkAll);
            top.Controls.Add(clearAll);

            var checksPanel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(8, 2, 8, 4), BackColor = Color.White };
            for (int i = 0; i < InstrumentPlot.Labels.Length; i++)
            {
                var cb = new CheckBox { Text = InstrumentPlot.Labels[i], Checked = true, AutoSize = true, Margin = new Padding(2, 2, 10, 2) };
                cb.CheckedChanged += delegate { Redraw(); };
                channelChecks[i] = cb;
                checksPanel.Controls.Add(cb);
            }

            for (int i = 0; i < 3; i++)
            {
                grid.RowStyles.Add(new RowStyle(SizeType.Percent, 33.33f));
                grid.Controls.Add(plots[i], 0, i);
            }

            Controls.Add(grid);
            Controls.Add(checksPanel);
            Controls.Add(top);
            VisibleChanged += delegate { if (Visible && recent.Count > 0) Redraw(); };
        }

        private void SetAllChecks(bool state)
        {
            foreach (var cb in channelChecks) cb.Checked = state;
            Redraw();
        }

        private void UpdateLayoutMode()
        {
            int mode = viewMode.SelectedIndex;
            grid.SuspendLayout();
            if (mode == 0)
            {
                for (int i = 0; i < 3; i++)
                {
                    plots[i].Visible = true;
                    grid.RowStyles[i].Height = 33.33f;
                }
            }
            else
            {
                plots[0].Visible = true;
                plots[1].Visible = plots[2].Visible = false;
                grid.RowStyles[0].Height = 100f;
                grid.RowStyles[1].Height = grid.RowStyles[2].Height = 0f;
            }
            grid.ResumeLayout();
        }

        internal int CurveCount { get { return plots.Sum(p => p.Plot.GetPlottables().Length); } }
        internal void Reset() { recent.Clear(); }

        internal void Observe(RunProgress point)
        {
            recent.Enqueue(InstrumentSample.FromBoard(point.Elapsed, point.Board, point.Target));
            while (recent.Count > 36000) recent.Dequeue();
        }

        internal void Redraw()
        {
            var all = recent.ToArray();
            double span = spanSeconds[Math.Max(0, spanBox.SelectedIndex)];
            InstrumentSample[] visible = all;
            if (all.Length > 0 && span < double.MaxValue)
            {
                double cutoff = all[all.Length - 1].Seconds - span;
                visible = all.Where(s => s.Seconds >= cutoff).ToArray();
            }
            bool[] enabled = channelChecks.Select(c => c.Checked).ToArray();
            int mode = viewMode.SelectedIndex;
            if (mode == 0)
            {
                for (int i = 0; i < 3; i++)
                {
                    InstrumentPlot.Draw(plots[i].Plot, visible, i, enabled);
                    plots[i].Refresh();
                }
            }
            else if (mode == 1)
            {
                InstrumentPlot.Draw(plots[0].Plot, visible, -1, enabled);
                plots[0].Refresh();
            }
            else
            {
                InstrumentPlot.Draw(plots[0].Plot, visible, mode - 2, enabled);
                plots[0].Refresh();
            }
        }
    }
}
