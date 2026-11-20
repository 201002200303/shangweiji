using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using ScottPlot;

namespace JointBench
{
    internal sealed class TrialChart : Control
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private readonly FormsPlot formsPlot = new FormsPlot { Dock = DockStyle.Fill };
        private readonly Dictionary<int, List<TrialSample>> samplesByRound = new Dictionary<int, List<TrialSample>>();
        private int rowsRead;
        private TrialPlan plan = TrialPlan.AcceptanceCurve();
        private WaveQueueDocument queue;
        private TrialRecord record;
        private double? zoomLeft, zoomRight;
        private int round = 1;
        public TrialSample LastSample { get; private set; }

        public TrialChart()
        {
            BackColor = Color.White;
            Controls.Add(formsPlot);
            formsPlot.Configuration.Quality = ScottPlot.Control.QualityMode.High;
            formsPlot.Configuration.LockVerticalAxis = false;
            RefreshPlot();
        }

        public void Preview(TrialPlan currentPlan)
        {
            plan = currentPlan;
            queue = null;
            record = null;
            ClearPoints();
            round = 1;
            ResetZoom();
        }

        public void PreviewQueue(WaveQueueDocument currentQueue)
        {
            queue = currentQueue;
            record = null;
            ClearPoints();
            round = 1;
            ResetZoom();
        }

        public void Observe(TrialRecord trial)
        {
            record = trial;
            queue = trial.Queue;
            plan = trial.Plan;
            ClearPoints();
            round = 1;
            UpdateSamples();
            ResetZoom();
        }

        public void UpdateSamples()
        {
            if (record == null) return;
            var additions = record.Read(rowsRead);
            rowsRead += additions.Length;
            foreach (var sample in additions)
            {
                if (sample.Event != null) continue;
                List<TrialSample> roundPoints;
                if (!samplesByRound.TryGetValue(sample.Round, out roundPoints))
                {
                    roundPoints = new List<TrialSample>();
                    samplesByRound.Add(sample.Round, roundPoints);
                }
                roundPoints.Add(sample);
                LastSample = sample;
            }
            if (additions.Length > 0) RefreshPlot();
        }

        private void ClearPoints()
        {
            samplesByRound.Clear();
            rowsRead = 0;
            LastSample = null;
        }

        public void ShowRound(int selectedRound)
        {
            round = selectedRound;
            ResetZoom();
        }

        public void ResetZoom()
        {
            zoomLeft = zoomRight = null;
            RefreshPlot();
        }

        public void ShowRange(double startSeconds, double endSeconds)
        {
            var bounds = CurrentBounds();
            if (startSeconds < bounds.Item1 - 1e-6 || endSeconds > bounds.Item2 + 1e-6 || startSeconds >= endSeconds)
                throw new ArgumentOutOfRangeException("startSeconds");
            zoomLeft = startSeconds;
            zoomRight = endSeconds;
            RefreshPlot();
        }

        private Tuple<double, double> CurrentBounds()
        {
            if (record != null)
            {
                var pts = ActiveSamples();
                if (pts.Count > 0)
                {
                    double t0 = pts[0].TimeMs / 1000.0;
                    double t1 = Math.Max(t0 + 0.1, pts[pts.Count - 1].TimeMs / 1000.0);
                    return Tuple.Create(0.0, t1 - t0);
                }
            }
            if (queue != null)
            {
                return Tuple.Create(0.0, Math.Max(1.0, queue.TotalDurationS));
            }
            double total = plan.Kind == TrialKind.Continuous ? plan.DurationMs / 1000.0 :
                (TrialPlan.EnduranceHoldMs + TrialPlan.EnduranceDwellMs) / 1000.0;
            return Tuple.Create(0.0, Math.Max(1.0, total));
        }

        private List<TrialSample> ActiveSamples()
        {
            if (record == null) return new List<TrialSample>();
            if (record.Queue != null)
            {
                return record.Read().Where(s => s.Event == null).ToList();
            }
            List<TrialSample> pts;
            if (samplesByRound.TryGetValue(round, out pts)) return pts;
            if (samplesByRound.Count > 0) return samplesByRound.Values.First();
            return new List<TrialSample>();
        }

        private void PopulatePlot(Plot plt)
        {
            plt.Clear();
            plt.Style(ScottPlot.Style.Default);
            plt.Palette = Palette.Category10;
            plt.XLabel("时间 (s)");
            plt.YAxis.Label("扭矩 (N·m) / 电压 (V)");
            plt.YAxis2.Label("电机转速 (rpm)");
            plt.YAxis2.Ticks(true);

            if (record != null)
            {
                var pts = ActiveSamples();
                string src = record.Simulated ? " [模拟数据]" : " [实机采集]";
                string title = (record.Queue != null ? record.Queue.Title :
                    (record.Plan.Kind == TrialKind.Continuous ? "连续扭矩曲线" : "耐久循环 第 " + round + " 轮")) +
                    " · 编号 " + record.TrialId + src;
                plt.Title(title);

                if (pts.Count > 0)
                {
                    double originS = pts[0].TimeMs / 1000.0;
                    double[] xs = new double[pts.Count];
                    double[] targetNm = new double[pts.Count];
                    double[] actualNm = new double[pts.Count];
                    double[] outV = new double[pts.Count];
                    double[] actualRpm = new double[pts.Count];

                    for (int i = 0; i < pts.Count; i++)
                    {
                        xs[i] = pts[i].TimeMs / 1000.0 - originS;
                        targetNm[i] = pts[i].TargetNm ?? 0.0;
                        actualNm[i] = Math.Abs(pts[i].ActualNm ?? 0.0);
                        outV[i] = pts[i].OutReadV ?? (pts[i].OutCommandV ?? 0.0);
                        actualRpm[i] = pts[i].ActualRpm ?? (pts[i].TargetRpm ?? 0.0);
                    }

                    var sTarget = plt.AddScatterLines(xs, targetNm, Color.FromArgb(55, 103, 176), 2.2f, LineStyle.Dash, "目标扭矩 (N·m)");
                    var sActual = plt.AddScatterLines(xs, actualNm, Color.FromArgb(0, 134, 116), 2.4f, LineStyle.Solid, "实测扭矩 (N·m)");
                    var sOut = plt.AddScatterLines(xs, outV, Color.FromArgb(142, 84, 184), 1.4f, LineStyle.Dot, "OUT1 电压 (V)");
                    var sRpm = plt.AddScatterLines(xs, actualRpm, Color.FromArgb(217, 119, 36), 1.6f, LineStyle.Solid, "电机转速 (rpm)");
                    sRpm.YAxisIndex = 1;
                }
            }
            else if (queue != null)
            {
                plt.Title("波形队列预览 · " + queue.Title + " (总时长 " + queue.TotalDurationS.ToString("0.##", Invariant) + " s)");
                var slices = queue.Compile();
                if (slices.Count > 0)
                {
                    double totalS = slices[slices.Count - 1].EndTimeS;
                    int count = Math.Max(200, Math.Min(3000, (int)(totalS * 40)));
                    double[] xs = new double[count + 1];
                    double[] tq = new double[count + 1];
                    double[] rpm = new double[count + 1];
                    for (int i = 0; i <= count; i++)
                    {
                        double t = totalS * i / count;
                        xs[i] = t;
                        ScheduledQueueSlice sl = slices[slices.Count - 1];
                        for (int k = 0; k < slices.Count; k++)
                        {
                            if (t <= slices[k].EndTimeS || k == slices.Count - 1) { sl = slices[k]; break; }
                        }
                        tq[i] = sl.Step.EvaluateTorqueNm(Math.Max(0, t - sl.StartTimeS));
                        rpm[i] = sl.Step.EffectiveSpeedRpm;
                    }
                    plt.AddScatterLines(xs, tq, Color.FromArgb(55, 103, 176), 2.4f, LineStyle.Solid, "目标扭矩 (N·m)");
                    var sRpm = plt.AddScatterLines(xs, rpm, Color.FromArgb(217, 119, 36), 1.6f, LineStyle.Dash, "设定转速 (rpm)");
                    sRpm.YAxisIndex = 1;
                }
            }
            else
            {
                plt.Title("目标曲线预览 · " + (plan.Kind == TrialKind.Continuous ? "连续扭矩曲线" : "耐久循环"));
                if (plan.Kind == TrialKind.Continuous)
                {
                    int n = 400;
                    double[] xs = new double[n + 1];
                    double[] ys = new double[n + 1];
                    for (int i = 0; i <= n; i++)
                    {
                        uint ms = (uint)(plan.DurationMs * i / n);
                        int seg;
                        xs[i] = ms / 1000.0;
                        ys[i] = plan.Target(ms, out seg) / 1000.0;
                    }
                    plt.AddScatterLines(xs, ys, Color.FromArgb(55, 103, 176), 2.4f, LineStyle.Solid, "目标扭矩 (N·m)");
                }
                else
                {
                    double[] xs = { 0, 30, 30.01, 60 };
                    double[] ys = { 16.5, 16.5, 0, 0 };
                    plt.AddScatterLines(xs, ys, Color.FromArgb(55, 103, 176), 2.4f, LineStyle.Solid, "目标扭矩 (N·m)");
                }
            }

            plt.Legend(true, Alignment.UpperRight);
            plt.AxisAuto();
            if (zoomLeft.HasValue && zoomRight.HasValue)
            {
                plt.SetAxisLimits(xMin: zoomLeft.Value, xMax: zoomRight.Value);
            }
        }

        private void RefreshPlot()
        {
            PopulatePlot(formsPlot.Plot);
            formsPlot.Refresh();
        }

        public void Export(string file)
        {
            UpdateSamples();
            var plt = new Plot(2600, 1452);
            PopulatePlot(plt);
            using (var bmp = plt.Render())
            {
                SavePng(bmp, file);
            }
        }

        public static void SavePng(Bitmap bitmap, string file)
        {
            string directory = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            using (var clone = new Bitmap(bitmap.Width, bitmap.Height, PixelFormat.Format24bppRgb))
            {
                clone.SetResolution(300, 300);
                using (var g = Graphics.FromImage(clone))
                {
                    g.Clear(Color.White);
                    g.DrawImage(bitmap, 0, 0, bitmap.Width, bitmap.Height);
                }
                clone.Save(file, ImageFormat.Png);
            }
        }
    }
}
