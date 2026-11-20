using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using MotorWorkbench;

namespace JointBench
{
    internal sealed class TrialSample
    {
        public uint BootId, RunId, BoardTick;
        public long TimeMs;
        public uint? CurveMs;
        public int Round;
        public int? Segment;
        public string Stage, Fault, Event;
        public double? TargetNm, ActualNm, TargetRpm, ActualRpm, MotorA, OutCommandV, OutReadV, BusV, BusA, MotorC, BoardC;
    }

    internal sealed class SegmentTrackingStats
    {
        public int SegmentIndex;
        public string Name;
        public int SampleCount;
        public double DurationS;
        public double MeanTargetNm;
        public double MeanActualNm;
        public double MaeNm;
        public double RmseNm;
        public double MaxAbsErrorNm;
        public double MaxErrorTimeS;
    }

    internal sealed class TrialTrackingSummary
    {
        public int ValidTorqueSamples;
        public double TotalDurationS;
        public double MaeNm;
        public double RmseNm;
        public double MaxAbsErrorNm;
        public double MaxErrorTimeS;
        public double PeakTargetNm;
        public double PeakActualNm;
        public double LatestErrorNm;
        public List<SegmentTrackingStats> Segments = new List<SegmentTrackingStats>();
    }

    internal sealed class TrialRecord
    {
        private readonly object gate = new object();
        private readonly List<TrialSample> rows = new List<TrialSample>();
        private uint lastTick;
        private long elapsed;
        private bool hasTick;

        public readonly DateTime CreatedUtc = DateTime.UtcNow;
        public readonly string TrialId = Guid.NewGuid().ToString("N").Substring(0, 12).ToUpperInvariant();
        public readonly TrialPlan Plan;
        public readonly WaveQueueDocument Queue;
        public readonly string Firmware, Approval, Parameters;
        public readonly bool Simulated;
        public string Result { get; private set; }

        public TrialRecord(TrialPlan plan, ApprovalProfile profile, bool simulated, string firmware)
        {
            Plan = plan; Firmware = firmware; Approval = profile.Approval; Simulated = simulated;
            Parameters = plan.Parameters + ";" + profile.Summary;
        }

        public TrialRecord(WaveQueueDocument queue, bool simulated, string firmware)
        {
            Queue = queue;
            Plan = TrialPlan.AcceptanceCurve();
            Firmware = firmware;
            Approval = "DIRECT-V2";
            Simulated = simulated;
            Parameters = queue.SummaryParameters;
        }

        public void Add(TrialSample sample)
        {
            lock (gate)
            {
                uint advance = hasTick ? unchecked(sample.BoardTick - lastTick) : 0;
                if (advance > int.MaxValue) return;
                elapsed += advance;
                lastTick = sample.BoardTick;
                hasTick = true;
                sample.TimeMs = elapsed;
                rows.Add(sample);
            }
        }

        public void Event(string message, int round)
        {
            lock (gate)
            {
                var prior = rows.Count == 0 ? null : rows[rows.Count - 1];
                rows.Add(new TrialSample {
                    TimeMs = elapsed, BoardTick = lastTick, Round = round, Event = message,
                    BootId = prior == null ? 0 : prior.BootId, RunId = prior == null ? 0 : prior.RunId
                });
            }
        }

        public void Finish(string result, int round)
        {
            lock (gate)
            {
                Result = result;
                Event(result, round);
            }
        }

        public TrialSample[] Read(int from = 0)
        {
            lock (gate)
            {
                var result = new TrialSample[rows.Count - from];
                rows.CopyTo(from, result, 0, result.Length);
                return result;
            }
        }

        public TrialTrackingSummary Summarize()
        {
            var samples = Read().Where(s => s.Event == null).ToArray();
            var summary = new TrialTrackingSummary();
            if (samples.Length == 0) return summary;
            summary.TotalDurationS = samples[samples.Length - 1].TimeMs / 1000.0;
            double sumAbs = 0, sumSq = 0;
            int n = 0;
            var bySeg = new Dictionary<int, List<TrialSample>>();
            foreach (var s in samples)
            {
                if (s.TargetNm.HasValue && s.TargetNm.Value > summary.PeakTargetNm) summary.PeakTargetNm = s.TargetNm.Value;
                if (s.ActualNm.HasValue && Math.Abs(s.ActualNm.Value) > summary.PeakActualNm) summary.PeakActualNm = Math.Abs(s.ActualNm.Value);
                if (s.TargetNm.HasValue && s.ActualNm.HasValue)
                {
                    double err = Math.Abs(s.ActualNm.Value) - s.TargetNm.Value;
                    double absErr = Math.Abs(err);
                    summary.LatestErrorNm = err;
                    sumAbs += absErr;
                    sumSq += err * err;
                    n++;
                    if (absErr > summary.MaxAbsErrorNm)
                    {
                        summary.MaxAbsErrorNm = absErr;
                        summary.MaxErrorTimeS = s.TimeMs / 1000.0;
                    }
                    int seg = s.Segment ?? 0;
                    List<TrialSample> list;
                    if (!bySeg.TryGetValue(seg, out list))
                    {
                        list = new List<TrialSample>();
                        bySeg[seg] = list;
                    }
                    list.Add(s);
                }
            }
            summary.ValidTorqueSamples = n;
            if (n > 0)
            {
                summary.MaeNm = sumAbs / n;
                summary.RmseNm = Math.Sqrt(sumSq / n);
            }
            foreach (var kv in bySeg.OrderBy(k => k.Key))
            {
                var list = kv.Value;
                double sAbs = 0, sSq = 0, maxE = 0, maxT = 0, sumT = 0, sumA = 0;
                foreach (var pt in list)
                {
                    double t = pt.TargetNm ?? 0;
                    double a = Math.Abs(pt.ActualNm ?? 0);
                    double e = Math.Abs(a - t);
                    sumT += t; sumA += a; sAbs += e; sSq += e * e;
                    if (e > maxE) { maxE = e; maxT = pt.TimeMs / 1000.0; }
                }
                string name = "第 " + (kv.Key + 1) + " 段";
                if (Queue != null && kv.Key >= 0 && kv.Key < Queue.Steps.Count)
                    name = Queue.Steps[kv.Key].Name;
                summary.Segments.Add(new SegmentTrackingStats
                {
                    SegmentIndex = kv.Key,
                    Name = name,
                    SampleCount = list.Count,
                    DurationS = (list[list.Count - 1].TimeMs - list[0].TimeMs) / 1000.0,
                    MeanTargetNm = sumT / list.Count,
                    MeanActualNm = sumA / list.Count,
                    MaeNm = sAbs / list.Count,
                    RmseNm = Math.Sqrt(sSq / list.Count),
                    MaxAbsErrorNm = maxE,
                    MaxErrorTimeS = maxT
                });
            }
            return summary;
        }
    }

    internal static class TrialCsv
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private const string Header = "record,trial_id,created_utc,mode,simulated,firmware,approval,parameters,boot_id,run_id," +
            "board_tick_ms,time_s,curve_s,round,segment,stage,target_nm,actual_nm,torque_valid,target_rpm,actual_rpm,speed_valid," +
            "motor_a,out1_cmd_v,out1_read_v,bus_v,bus_a,motor_c,board_c,fault,event";

        public static void Export(string file, TrialRecord trial)
        {
            using (var output = new StreamWriter(file, false, new UTF8Encoding(true)))
            {
                output.WriteLine(Header);
                string modeName = trial.Queue != null ? "WaveQueue" : trial.Plan.Kind.ToString();
                string common = string.Join(",", new[] {
                    trial.TrialId, trial.CreatedUtc.ToString("o", Invariant), modeName,
                    trial.Simulated ? "1" : "0", Quote(trial.Firmware), Quote(trial.Approval), Quote(trial.Parameters)
                });
                foreach (var row in trial.Read())
                {
                    bool sample = row.Event == null;
                    output.Write(sample ? "sample," : "event,");
                    output.Write(common);
                    output.Write(',');
                    output.WriteLine(string.Join(",", new[] {
                        row.BootId == 0 ? "" : row.BootId.ToString(Invariant),
                        row.RunId == 0 ? "" : row.RunId.ToString(Invariant),
                        row.BootId == 0 ? "" : row.BoardTick.ToString(Invariant), Formats.Milli(row.TimeMs),
                        row.CurveMs.HasValue ? Formats.Milli(row.CurveMs.Value) : "",
                        row.Round > 0 ? row.Round.ToString(Invariant) : "",
                        row.Segment.HasValue ? row.Segment.Value.ToString(Invariant) : "", row.Stage ?? "",
                        Number(row.TargetNm), Number(row.ActualNm), sample ? (row.ActualNm.HasValue ? "1" : "0") : "",
                        Number(row.TargetRpm), Number(row.ActualRpm), sample ? (row.ActualRpm.HasValue ? "1" : "0") : "",
                        Number(row.MotorA), Number(row.OutCommandV), Number(row.OutReadV), Number(row.BusV), Number(row.BusA),
                        Number(row.MotorC), Number(row.BoardC), row.Fault ?? "", Quote(row.Event)
                    }));
                }
            }
        }

        private static string Number(double? value) { return value.HasValue ? value.Value.ToString("0.###", Invariant) : ""; }
        private static string Quote(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if ("=+-@\t\r".IndexOf(value[0]) >= 0) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }

    internal static class TrialHtmlReport
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static void Export(string file, TrialRecord trial)
        {
            var stats = trial.Summarize();
            var samples = trial.Read().Where(s => s.Event == null).ToArray();
            var sb = new StringBuilder();
            string title = trial.Queue != null ? trial.Queue.Title : (trial.Plan.Kind == TrialKind.Continuous ? "连续扭矩曲线" : "带载耐久循环");
            sb.AppendLine("<!DOCTYPE html><html lang='zh-CN'><head><meta charset='utf-8'/>");
            sb.AppendLine("<title>JointBench 试验报告 - " + WebUtility.HtmlEncode(trial.TrialId) + "</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body{font-family:'Microsoft YaHei UI',sans-serif;background:#f4f7fa;color:#182d3f;margin:24px;}");
            sb.AppendLine(".card{background:#fff;border-radius:8px;padding:18px 22px;margin-bottom:18px;box-shadow:0 1px 4px rgba(0,0,0,0.08);}");
            sb.AppendLine("h1{margin:0 0 6px 0;font-size:22px;} .sub{color:#54697d;font-size:13px;}");
            sb.AppendLine(".grid{display:grid;grid-template-columns:repeat(6,1fr);gap:12px;margin-top:14px;}");
            sb.AppendLine(".metric{background:#f8fbfd;border:1px solid #dde6ed;border-radius:6px;padding:10px 12px;}");
            sb.AppendLine(".metric .k{font-size:12px;color:#54697d;} .metric .v{font-size:18px;font-weight:bold;color:#007e6e;margin-top:4px;}");
            sb.AppendLine("table{width:100%;border-collapse:collapse;font-size:13px;margin-top:10px;}");
            sb.AppendLine("th,td{border:1px solid #dde6ed;padding:8px 10px;text-align:right;} th{background:#eef4f8;text-align:center;} td:first-child,td:nth-child(2){text-align:left;}");
            sb.AppendLine("</style></head><body>");
            sb.AppendLine("<div class='card'><h1>JointBench 联合台架扭矩曲线拟合报告 · " + WebUtility.HtmlEncode(title) + "</h1>");
            sb.AppendLine("<div class='sub'>试验编号: " + WebUtility.HtmlEncode(trial.TrialId) + " | 时间(UTC): " + trial.CreatedUtc.ToString("yyyy-MM-dd HH:mm:ss", Inv) +
                " | 来源: " + (trial.Simulated ? "离线模拟" : "V1 实机 (" + WebUtility.HtmlEncode(trial.Firmware) + ")") +
                " | 结果: " + WebUtility.HtmlEncode(trial.Result ?? "") + "</div>");
            sb.AppendLine("<div class='grid'>");
            AddMetric(sb, "总运行时长", stats.TotalDurationS.ToString("0.00", Inv) + " s");
            AddMetric(sb, "有效采样点", stats.ValidTorqueSamples.ToString(Inv));
            AddMetric(sb, "平均绝对误差 (MAE)", stats.MaeNm.ToString("0.000", Inv) + " N·m");
            AddMetric(sb, "均方根误差 (RMSE)", stats.RmseNm.ToString("0.000", Inv) + " N·m");
            AddMetric(sb, "最大绝对误差", stats.MaxAbsErrorNm.ToString("0.000", Inv) + " N·m @ " + stats.MaxErrorTimeS.ToString("0.2", Inv) + "s");
            AddMetric(sb, "峰值目标 / 实测", stats.PeakTargetNm.ToString("0.00", Inv) + " / " + stats.PeakActualNm.ToString("0.00", Inv) + " N·m");
            sb.AppendLine("</div></div>");

            sb.AppendLine("<div class='card'><h3>扭矩跟踪波形 (目标 N·m vs 实测 N·m)</h3>");
            sb.AppendLine(BuildSvgChart(samples, true));
            sb.AppendLine("</div>");

            sb.AppendLine("<div class='card'><h3>电机转速 (rpm) 与 OUT1 控制电压 (V)</h3>");
            sb.AppendLine(BuildSvgChart(samples, false));
            sb.AppendLine("</div>");

            sb.AppendLine("<div class='card'><h3>分段跟踪误差统计</h3><table><thead><tr><th>段号</th><th>段名称</th><th>样本数</th><th>段时长 (s)</th><th>平均目标 (N·m)</th><th>平均实测 (N·m)</th><th>MAE (N·m)</th><th>RMSE (N·m)</th><th>最大误差 (N·m)</th><th>发生时刻 (s)</th></tr></thead><tbody>");
            foreach (var seg in stats.Segments)
            {
                sb.AppendLine("<tr><td>" + (seg.SegmentIndex + 1) + "</td><td>" + WebUtility.HtmlEncode(seg.Name) + "</td><td>" + seg.SampleCount + "</td><td>" +
                    seg.DurationS.ToString("0.00", Inv) + "</td><td>" + seg.MeanTargetNm.ToString("0.000", Inv) + "</td><td>" +
                    seg.MeanActualNm.ToString("0.000", Inv) + "</td><td>" + seg.MaeNm.ToString("0.000", Inv) + "</td><td>" +
                    seg.RmseNm.ToString("0.000", Inv) + "</td><td>" + seg.MaxAbsErrorNm.ToString("0.000", Inv) + "</td><td>" +
                    seg.MaxErrorTimeS.ToString("0.00", Inv) + "</td></tr>");
            }
            sb.AppendLine("</tbody></table></div></body></html>");
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
        }

        private static void AddMetric(StringBuilder sb, string k, string v)
        {
            sb.AppendLine("<div class='metric'><div class='k'>" + WebUtility.HtmlEncode(k) + "</div><div class='v'>" + WebUtility.HtmlEncode(v) + "</div></div>");
        }

        private static string BuildSvgChart(TrialSample[] samples, bool torqueMode)
        {
            if (samples.Length == 0) return "<div>无采样数据</div>";
            int w = 1100, h = 300, padL = 55, padR = 25, padT = 20, padB = 35;
            double maxT = Math.Max(0.1, samples[samples.Length - 1].TimeMs / 1000.0);
            double maxY = 1.0;
            foreach (var s in samples)
            {
                double v1 = torqueMode ? (s.TargetNm ?? 0) : Math.Abs(s.ActualRpm ?? (s.TargetRpm ?? 0));
                double v2 = torqueMode ? Math.Abs(s.ActualNm ?? 0) : (s.OutReadV ?? (s.OutCommandV ?? 0)) * 10.0;
                maxY = Math.Max(maxY, Math.Max(v1, v2) * 1.12);
            }
            int step = Math.Max(1, samples.Length / 1200);
            var p1 = new StringBuilder();
            var p2 = new StringBuilder();
            for (int i = 0; i < samples.Length; i += step)
            {
                var s = samples[i];
                double t = s.TimeMs / 1000.0;
                double x = padL + (t / maxT) * (w - padL - padR);
                double y1Val = torqueMode ? (s.TargetNm ?? 0) : (s.ActualRpm ?? (s.TargetRpm ?? 0));
                double y2Val = torqueMode ? Math.Abs(s.ActualNm ?? 0) : (s.OutReadV ?? (s.OutCommandV ?? 0)) * 10.0;
                double y1 = h - padB - (Math.Max(0, y1Val) / maxY) * (h - padT - padB);
                double y2 = h - padB - (Math.Max(0, y2Val) / maxY) * (h - padT - padB);
                p1.Append(x.ToString("0.1", Inv)).Append(',').Append(y1.ToString("0.1", Inv)).Append(' ');
                p2.Append(x.ToString("0.1", Inv)).Append(',').Append(y2.ToString("0.1", Inv)).Append(' ');
            }
            string leg1 = torqueMode ? "目标扭矩 (N·m)" : "转速 (rpm)";
            string leg2 = torqueMode ? "实测扭矩 (N·m)" : "OUT1 电压×10 (0.1V)";
            return "<svg viewBox='0 0 " + w + " " + h + "' style='width:100%;height:auto;border:1px solid #e3ebf2;background:#fcfdfe;border-radius:4px;'>" +
                "<line x1='" + padL + "' y1='" + (h - padB) + "' x2='" + (w - padR) + "' y2='" + (h - padB) + "' stroke='#99aebf'/>" +
                "<line x1='" + padL + "' y1='" + padT + "' x2='" + padL + "' y2='" + (h - padB) + "' stroke='#99aebf'/>" +
                "<polyline fill='none' stroke='#3767b0' stroke-width='2' points='" + p1 + "'/>" +
                "<polyline fill='none' stroke='#008674' stroke-width='2' points='" + p2 + "'/>" +
                "<text x='" + (padL + 10) + "' y='" + (padT + 14) + "' font-size='12' fill='#3767b0'>■ " + leg1 + "</text>" +
                "<text x='" + (padL + 150) + "' y='" + (padT + 14) + "' font-size='12' fill='#008674'>■ " + leg2 + "</text>" +
                "<text x='" + (w - 85) + "' y='" + (h - 10) + "' font-size='12' fill='#54697d'>" + maxT.ToString("0.1", Inv) + " s</text>" +
                "<text x='6' y='" + (padT + 10) + "' font-size='12' fill='#54697d'>" + maxY.ToString("0.1", Inv) + "</text>" +
                "</svg>";
        }
    }
}
