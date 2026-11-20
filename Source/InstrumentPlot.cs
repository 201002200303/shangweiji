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
        public static InstrumentSample FromBoard(double seconds, BoardReading reading)
        {
            var p = reading.Point;
            bool bus = p.PowerAgeMs <= 200;
            return new InstrumentSample { Seconds = seconds, Values = new double?[] {
                p.AngleAgeMs <= 200 ? p.AngleMilliDegrees / 1000.0 : (double?)null,
                reading.SpeedRpm, reading.TargetTorqueNm, reading.TorqueNm,
                reading.SpeedRpm.HasValue ? p.MotorCurrentMilliA / 1000.0 : (double?)null,
                reading.DacMeasuredMv / 1000.0, bus ? p.BusMilliV / 1000.0 : (double?)null,
                bus ? p.BusMilliV * (double)p.BusCurrentMilliA / 1e6 : (double?)null,
                p.NtcAgeMs <= 200 ? p.NtcCentiC / 100.0 : (double?)null
            }};
        }
    }

    internal static class InstrumentPlot
    {
        private static readonly string[] Labels = { "累计角度 (°)", "转速 (rpm)", "目标制动扭矩 (N·m)", "DYN-200 (N·m)",
            "相电流 (A)", "OUT1 回采 (V)", "母线 (V)", "母线功率 (W)", "NTC (°C)" };
        internal static readonly string[] Groups = { "运动", "制动与相电流", "母线与温度" };
        private static readonly int[][] Channels = { new[] {0,1}, new[] {2,3,4,5}, new[] {6,7,8} };

        internal static void Draw(Plot plot, IList<InstrumentSample> points, int group)
        {
            plot.Clear();
            double[] x = points.Select(p => p.Seconds).ToArray();
            bool plotted = false;
            foreach (int i in Channels[group])
            {
                if (!points.Any(p => p.Values[i].HasValue)) continue;
                var line = plot.AddScatter(x, points.Select(p => p.Values[i] ?? double.NaN).ToArray(),
                    lineWidth: 1.8f, markerSize: x.Length == 1 ? 4 : 0, label: Labels[i]);
                line.OnNaN = ScottPlot.Plottable.ScatterPlot.NanBehavior.Gap;
                if (i == 1 || i == 7) line.YAxisIndex = 1;
                plotted = true;
            }
            plot.XLabel("时间 (s)");
            plot.YLabel(group == 0 ? "角度 (°)" : group == 1 ? "扭矩 / 电流 / 电压" : "电压 / 温度");
            plot.YAxis2.Ticks(group != 1);
            plot.YAxis2.Label(group == 0 ? "转速 (rpm)" : group == 2 ? "功率 (W)" : "");
            plot.Legend(plotted, Alignment.UpperRight);
            if (plotted) plot.AxisAuto();
        }

        internal static void WriteHtml(TextWriter writer, IList<InstrumentSample> samples)
        {
            if (samples.Count == 0) return;
            for (int i = 0; i < Groups.Length; i++)
            {
                if (!Channels[i].Any(ch => samples.Any(s => s.Values[ch].HasValue))) continue;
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
        private readonly FormsPlot chart = new FormsPlot { Dock = DockStyle.Fill };
        private readonly ComboBox group = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly Queue<InstrumentSample> recent = new Queue<InstrumentSample>();
        internal InstrumentMonitor()
        {
            Dock = DockStyle.Fill;
            Controls.Add(chart);
            Controls.Add(group);
            group.Items.AddRange(InstrumentPlot.Groups);
            group.SelectedIndex = 0;
            group.SelectedIndexChanged += delegate { Redraw(); };
            VisibleChanged += delegate { if (Visible && recent.Count > 0) Redraw(); };
        }
        internal int CurveCount { get { return chart.Plot.GetPlottables().Length; } }
        internal void Reset() { recent.Clear(); }
        internal void Observe(RunProgress point)
        {
            recent.Enqueue(InstrumentSample.FromBoard(point.Elapsed, point.Board));
            while (recent.Count > 6000 || recent.Peek().Seconds < point.Elapsed - 10) recent.Dequeue();
        }
        internal void Redraw()
        {
            InstrumentPlot.Draw(chart.Plot, recent.ToArray(), group.SelectedIndex);
            chart.Refresh();
        }
    }
}
