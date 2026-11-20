using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using MotorWorkbench;

namespace JointBench
{
    internal enum TrialKind { Continuous, Endurance }
    internal enum SegmentKind : byte { Hold, Ramp }

    internal enum WaveKind
    {
        Hold,
        Ramp,
        Sine,
        Triangle,
        Pulse,
        CsvPoints,
        Rest
    }

    internal sealed class WaveQueueStep
    {
        public string Name = "保持段";
        public string GroupName = "默认组";
        public int GroupRounds = 1;
        public bool Included = true;
        public WaveKind Kind = WaveKind.Hold;
        public double SpeedRpm = 30.0;
        public double CurrentLimitA = 15.0;
        public double DurationS = 5.0;
        public double StartNm = 5.0;
        public double EndNm = 10.0;
        public double OffsetNm = 8.0;
        public double AmplitudeNm = 4.0;
        public double FrequencyHz = 0.2;
        public double PhaseDeg = 0.0;
        public double DutyCycle = 0.5;
        public double[] CsvTimes;
        public double[] CsvValues;

        public WaveQueueStep Clone()
        {
            var copy = (WaveQueueStep)MemberwiseClone();
            if (CsvTimes != null) copy.CsvTimes = (double[])CsvTimes.Clone();
            if (CsvValues != null) copy.CsvValues = (double[])CsvValues.Clone();
            return copy;
        }

        public double EvaluateTorqueNm(double localSeconds)
        {
            if (Kind == WaveKind.Rest) return 0.0;
            double d = Math.Max(0.001, DurationS);
            double t = Math.Max(0.0, Math.Min(d, localSeconds));
            double val = 0.0;
            switch (Kind)
            {
                case WaveKind.Hold:
                    val = StartNm;
                    break;
                case WaveKind.Ramp:
                    val = StartNm + (EndNm - StartNm) * (t / d);
                    break;
                case WaveKind.Sine:
                    {
                        double phase = t * FrequencyHz + PhaseDeg / 360.0;
                        val = OffsetNm + AmplitudeNm * Math.Sin(2.0 * Math.PI * phase);
                    }
                    break;
                case WaveKind.Triangle:
                    {
                        double phase = t * FrequencyHz + PhaseDeg / 360.0;
                        phase -= Math.Floor(phase);
                        val = OffsetNm + AmplitudeNm * (1.0 - 4.0 * Math.Abs(phase - 0.5));
                    }
                    break;
                case WaveKind.Pulse:
                    {
                        double phase = t * FrequencyHz + PhaseDeg / 360.0;
                        phase -= Math.Floor(phase);
                        val = phase < DutyCycle ? OffsetNm + AmplitudeNm : OffsetNm;
                    }
                    break;
                case WaveKind.CsvPoints:
                    if (CsvTimes == null || CsvValues == null || CsvTimes.Length == 0) val = StartNm;
                    else if (CsvTimes.Length == 1) val = CsvValues[0];
                    else
                    {
                        double srcT = (t / d) * CsvTimes[CsvTimes.Length - 1];
                        int idx = Array.BinarySearch(CsvTimes, srcT);
                        if (idx >= 0) val = CsvValues[idx];
                        else
                        {
                            int next = ~idx;
                            if (next <= 0) val = CsvValues[0];
                            else if (next >= CsvTimes.Length) val = CsvValues[CsvValues.Length - 1];
                            else
                            {
                                double span = Math.Max(1e-9, CsvTimes[next] - CsvTimes[next - 1]);
                                double u = (srcT - CsvTimes[next - 1]) / span;
                                val = CsvValues[next - 1] + u * (CsvValues[next] - CsvValues[next - 1]);
                            }
                        }
                    }
                    break;
            }
            return Math.Max(0.0, val);
        }

        public double EffectiveSpeedRpm
        {
            get { return Kind == WaveKind.Rest ? 0.0 : SpeedRpm; }
        }

        public static string KindLabel(WaveKind kind)
        {
            switch (kind)
            {
                case WaveKind.Hold: return "恒值保持";
                case WaveKind.Ramp: return "线性斜坡";
                case WaveKind.Sine: return "正弦波";
                case WaveKind.Triangle: return "三角波";
                case WaveKind.Pulse: return "脉冲方波";
                case WaveKind.CsvPoints: return "CSV 点表";
                case WaveKind.Rest: return "零输出休息";
                default: return kind.ToString();
            }
        }

        public string SummaryText
        {
            get
            {
                var inv = CultureInfo.InvariantCulture;
                switch (Kind)
                {
                    case WaveKind.Hold:
                        return StartNm.ToString("0.##", inv) + " N·m 保持";
                    case WaveKind.Ramp:
                        return StartNm.ToString("0.##", inv) + " → " + EndNm.ToString("0.##", inv) + " N·m";
                    case WaveKind.Sine:
                        return OffsetNm.ToString("0.##", inv) + " ± " + AmplitudeNm.ToString("0.##", inv) + " N·m @ " + FrequencyHz.ToString("0.##", inv) + " Hz";
                    case WaveKind.Triangle:
                        return "三角 " + OffsetNm.ToString("0.##", inv) + " ± " + AmplitudeNm.ToString("0.##", inv) + " N·m @ " + FrequencyHz.ToString("0.##", inv) + " Hz";
                    case WaveKind.Pulse:
                        return "脉冲 " + OffsetNm.ToString("0.##", inv) + "/" + (OffsetNm + AmplitudeNm).ToString("0.##", inv) + " N·m (" + (DutyCycle * 100).ToString("0", inv) + "%)";
                    case WaveKind.CsvPoints:
                        return "CSV (" + (CsvTimes == null ? 0 : CsvTimes.Length) + " 点)";
                    case WaveKind.Rest:
                        return "0 rpm / 0 N·m 停稳休息";
                    default:
                        return "";
                }
            }
        }

        public static WaveQueueStep FromCsvFile(string path, double speedRpm = 30.0)
        {
            var times = new List<double>();
            var values = new List<double>();
            foreach (string rawLine in File.ReadAllLines(path))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                if (times.Count == 0 && (line.StartsWith("time", StringComparison.OrdinalIgnoreCase) || line.Contains("torque")))
                    continue;
                string[] parts = line.Split(new[] { ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                double t, v;
                if (!double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out t) ||
                    !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                    throw new FormatException("CSV 行格式无效（需为 time_s,torque_nm）：" + line);
                if (t < 0 || (times.Count > 0 && t <= times[times.Count - 1]))
                    throw new FormatException("CSV 时间列必须从 >=0 开始且严格递增。");
                times.Add(t);
                values.Add(Math.Max(0.0, v));
            }
            if (times.Count < 2) throw new FormatException("CSV 至少需要 2 个数据点。");
            double duration = Math.Max(0.1, times[times.Count - 1] - times[0]);
            double t0 = times[0];
            if (t0 > 0)
            {
                for (int i = 0; i < times.Count; i++) times[i] -= t0;
            }
            return new WaveQueueStep
            {
                Name = Path.GetFileNameWithoutExtension(path),
                GroupName = "CSV导入组",
                GroupRounds = 1,
                Included = true,
                Kind = WaveKind.CsvPoints,
                SpeedRpm = speedRpm,
                DurationS = duration,
                StartNm = values[0],
                EndNm = values[values.Count - 1],
                CsvTimes = times.ToArray(),
                CsvValues = values.ToArray()
            };
        }
    }

    internal sealed class ScheduledQueueSlice
    {
        public int SliceIndex;
        public int StepIndex;
        public int Round;
        public double StartTimeS;
        public double EndTimeS;
        public WaveQueueStep Step;
    }

    internal sealed class WaveQueueDocument
    {
        public string Title = "41 秒七段连续扭矩验收曲线";
        public int QueueRounds = 1;
        public readonly List<WaveQueueStep> Steps = new List<WaveQueueStep>();

        public List<ScheduledQueueSlice> Compile()
        {
            var active = Steps.Select((s, idx) => new { Step = s, Index = idx }).Where(x => x.Step != null && x.Step.Included && x.Step.DurationS > 0).ToList();
            var result = new List<ScheduledQueueSlice>();
            if (active.Count == 0) return result;
            int totalQueueRounds = Math.Max(1, QueueRounds);
            double cursor = 0.0;
            int globalRound = 0;
            for (int qr = 1; qr <= totalQueueRounds; qr++)
            {
                int i = 0;
                while (i < active.Count)
                {
                    string grp = active[i].Step.GroupName ?? "";
                    int grpRounds = Math.Max(1, active[i].Step.GroupRounds);
                    int j = i;
                    while (j < active.Count && string.Equals(active[j].Step.GroupName ?? "", grp, StringComparison.Ordinal))
                        j++;
                    for (int gr = 1; gr <= grpRounds; gr++)
                    {
                        globalRound++;
                        for (int k = i; k < j; k++)
                        {
                            var st = active[k].Step;
                            double dur = Math.Max(0.05, st.DurationS);
                            result.Add(new ScheduledQueueSlice
                            {
                                SliceIndex = result.Count,
                                StepIndex = active[k].Index,
                                Round = globalRound,
                                StartTimeS = cursor,
                                EndTimeS = cursor + dur,
                                Step = st
                            });
                            cursor += dur;
                        }
                    }
                    i = j;
                }
            }
            return result;
        }

        public double TotalDurationS
        {
            get
            {
                var slices = Compile();
                return slices.Count == 0 ? 0.0 : slices[slices.Count - 1].EndTimeS;
            }
        }

        public string SummaryParameters
        {
            get
            {
                var inv = CultureInfo.InvariantCulture;
                var slices = Compile();
                return "queue=" + Title + ";slices=" + slices.Count.ToString(inv) +
                    ";total_s=" + TotalDurationS.ToString("0.##", inv);
            }
        }

        public static WaveQueueDocument Acceptance41s(double rpm = 30.0)
        {
            var doc = new WaveQueueDocument { Title = "41 秒七段连续扭矩验收曲线", QueueRounds = 1 };
            doc.Steps.AddRange(new[]
            {
                new WaveQueueStep { Name = "1. 初段保持 5 N·m", GroupName = "验收曲线", GroupRounds = 1, Kind = WaveKind.Hold, SpeedRpm = rpm, DurationS = 10, StartNm = 5, EndNm = 5 },
                new WaveQueueStep { Name = "2. 线性升至 10 N·m", GroupName = "验收曲线", GroupRounds = 1, Kind = WaveKind.Ramp, SpeedRpm = rpm, DurationS = 2, StartNm = 5, EndNm = 10 },
                new WaveQueueStep { Name = "3. 中段保持 10 N·m", GroupName = "验收曲线", GroupRounds = 1, Kind = WaveKind.Hold, SpeedRpm = rpm, DurationS = 5, StartNm = 10, EndNm = 10 },
                new WaveQueueStep { Name = "4. 线性升至 15 N·m", GroupName = "验收曲线", GroupRounds = 1, Kind = WaveKind.Ramp, SpeedRpm = rpm, DurationS = 2, StartNm = 10, EndNm = 15 },
                new WaveQueueStep { Name = "5. 高位保持 15 N·m", GroupName = "验收曲线", GroupRounds = 1, Kind = WaveKind.Hold, SpeedRpm = rpm, DurationS = 10, StartNm = 15, EndNm = 15 },
                new WaveQueueStep { Name = "6. 线性降至 10 N·m", GroupName = "验收曲线", GroupRounds = 1, Kind = WaveKind.Ramp, SpeedRpm = rpm, DurationS = 2, StartNm = 15, EndNm = 10 },
                new WaveQueueStep { Name = "7. 末段保持 10 N·m", GroupName = "验收曲线", GroupRounds = 1, Kind = WaveKind.Hold, SpeedRpm = rpm, DurationS = 10, StartNm = 10, EndNm = 10 }
            });
            return doc;
        }

        public static WaveQueueDocument EnduranceCycle(int rounds = 2, double rpm = 30.0, double torqueNm = 16.5, double holdS = 30.0, double dwellS = 30.0)
        {
            var doc = new WaveQueueDocument { Title = "带载耐久循环队列", QueueRounds = 1 };
            doc.Steps.AddRange(new[]
            {
                new WaveQueueStep { Name = "1. 斜坡加载至目标", GroupName = "耐久循环组", GroupRounds = Math.Max(1, rounds), Kind = WaveKind.Ramp, SpeedRpm = rpm, DurationS = 2.0, StartNm = 1.0, EndNm = torqueNm },
                new WaveQueueStep { Name = "2. 恒速带载保持", GroupName = "耐久循环组", GroupRounds = Math.Max(1, rounds), Kind = WaveKind.Hold, SpeedRpm = rpm, DurationS = holdS, StartNm = torqueNm, EndNm = torqueNm },
                new WaveQueueStep { Name = "3. 停机零输出停留", GroupName = "耐久循环组", GroupRounds = Math.Max(1, rounds), Kind = WaveKind.Rest, SpeedRpm = 0, DurationS = dwellS, StartNm = 0, EndNm = 0 }
            });
            return doc;
        }

        public static WaveQueueDocument MultiWaveformDemo()
        {
            var doc = new WaveQueueDocument { Title = "多波形综合拟合队列（斜坡+正弦+三角+脉冲+休息）", QueueRounds = 1 };
            doc.Steps.AddRange(new[]
            {
                new WaveQueueStep { Name = "1. 预加载斜坡", GroupName = "动态拟合组", GroupRounds = 1, Kind = WaveKind.Ramp, SpeedRpm = 30, DurationS = 3, StartNm = 2, EndNm = 8 },
                new WaveQueueStep { Name = "2. 正弦扭矩跟踪", GroupName = "动态拟合组", GroupRounds = 1, Kind = WaveKind.Sine, SpeedRpm = 30, DurationS = 10, OffsetNm = 8, AmplitudeNm = 4, FrequencyHz = 0.2, PhaseDeg = 0 },
                new WaveQueueStep { Name = "3. 三角扭矩跟踪", GroupName = "动态拟合组", GroupRounds = 1, Kind = WaveKind.Triangle, SpeedRpm = 40, DurationS = 8, OffsetNm = 9, AmplitudeNm = 5, FrequencyHz = 0.25, PhaseDeg = 0 },
                new WaveQueueStep { Name = "4. 脉冲阶跃冲击", GroupName = "动态拟合组", GroupRounds = 1, Kind = WaveKind.Pulse, SpeedRpm = 30, DurationS = 6, OffsetNm = 5, AmplitudeNm = 7, FrequencyHz = 0.5, DutyCycle = 0.5 },
                new WaveQueueStep { Name = "5. 平滑卸载斜坡", GroupName = "动态拟合组", GroupRounds = 1, Kind = WaveKind.Ramp, SpeedRpm = 30, DurationS = 2, StartNm = 8, EndNm = 0 },
                new WaveQueueStep { Name = "6. 零输出冷却休息", GroupName = "动态拟合组", GroupRounds = 1, Kind = WaveKind.Rest, SpeedRpm = 0, DurationS = 3 }
            });
            return doc;
        }

        public void SaveXml(string path)
        {
            var inv = CultureInfo.InvariantCulture;
            var root = new XElement("JointBenchWaveQueue",
                new XAttribute("version", "2"),
                new XAttribute("title", Title ?? ""),
                new XAttribute("rounds", QueueRounds.ToString(inv)));
            foreach (var s in Steps)
            {
                var el = new XElement("Step",
                    new XAttribute("name", s.Name ?? ""),
                    new XAttribute("group", s.GroupName ?? ""),
                    new XAttribute("group_rounds", s.GroupRounds.ToString(inv)),
                    new XAttribute("included", s.Included ? "1" : "0"),
                    new XAttribute("kind", s.Kind.ToString()),
                    new XAttribute("rpm", s.SpeedRpm.ToString("0.###", inv)),
                    new XAttribute("current_a", s.CurrentLimitA.ToString("0.###", inv)),
                    new XAttribute("duration_s", s.DurationS.ToString("0.###", inv)),
                    new XAttribute("start_nm", s.StartNm.ToString("0.###", inv)),
                    new XAttribute("end_nm", s.EndNm.ToString("0.###", inv)),
                    new XAttribute("offset_nm", s.OffsetNm.ToString("0.###", inv)),
                    new XAttribute("amp_nm", s.AmplitudeNm.ToString("0.###", inv)),
                    new XAttribute("freq_hz", s.FrequencyHz.ToString("0.####", inv)),
                    new XAttribute("phase_deg", s.PhaseDeg.ToString("0.##", inv)),
                    new XAttribute("duty", s.DutyCycle.ToString("0.###", inv)));
                if (s.Kind == WaveKind.CsvPoints && s.CsvTimes != null && s.CsvValues != null)
                {
                    el.Add(new XAttribute("csv_times", string.Join(",", s.CsvTimes.Select(v => v.ToString("0.####", inv)))));
                    el.Add(new XAttribute("csv_values", string.Join(",", s.CsvValues.Select(v => v.ToString("0.####", inv)))));
                }
                root.Add(el);
            }
            new XDocument(root).Save(path);
        }

        public static WaveQueueDocument LoadXml(string path)
        {
            var inv = CultureInfo.InvariantCulture;
            XDocument doc;
            using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                doc = XDocument.Load(reader);
            XElement root = doc.Root;
            if (root == null || root.Name != "JointBenchWaveQueue")
                throw new InvalidDataException("不是有效的 JointBench 波形队列文件。");
            var queue = new WaveQueueDocument
            {
                Title = (string)root.Attribute("title") ?? Path.GetFileNameWithoutExtension(path),
                QueueRounds = Math.Max(1, ParseInt((string)root.Attribute("rounds"), 1))
            };
            foreach (var el in root.Elements("Step"))
            {
                WaveKind kind;
                if (!Enum.TryParse((string)el.Attribute("kind"), true, out kind)) kind = WaveKind.Hold;
                var step = new WaveQueueStep
                {
                    Name = (string)el.Attribute("name") ?? "步骤",
                    GroupName = (string)el.Attribute("group") ?? "默认组",
                    GroupRounds = Math.Max(1, ParseInt((string)el.Attribute("group_rounds"), 1)),
                    Included = ((string)el.Attribute("included") ?? "1") != "0",
                    Kind = kind,
                    SpeedRpm = ParseDouble((string)el.Attribute("rpm"), 30),
                    CurrentLimitA = ParseDouble((string)el.Attribute("current_a"), 15),
                    DurationS = Math.Max(0.05, ParseDouble((string)el.Attribute("duration_s"), 5)),
                    StartNm = ParseDouble((string)el.Attribute("start_nm"), 5),
                    EndNm = ParseDouble((string)el.Attribute("end_nm"), 10),
                    OffsetNm = ParseDouble((string)el.Attribute("offset_nm"), 8),
                    AmplitudeNm = ParseDouble((string)el.Attribute("amp_nm"), 4),
                    FrequencyHz = Math.Max(0.001, ParseDouble((string)el.Attribute("freq_hz"), 0.2)),
                    PhaseDeg = ParseDouble((string)el.Attribute("phase_deg"), 0),
                    DutyCycle = Math.Max(0.01, Math.Min(0.99, ParseDouble((string)el.Attribute("duty"), 0.5)))
                };
                string ct = (string)el.Attribute("csv_times");
                string cv = (string)el.Attribute("csv_values");
                if (!string.IsNullOrWhiteSpace(ct) && !string.IsNullOrWhiteSpace(cv))
                {
                    step.CsvTimes = ct.Split(',').Select(s => double.Parse(s, inv)).ToArray();
                    step.CsvValues = cv.Split(',').Select(s => double.Parse(s, inv)).ToArray();
                }
                queue.Steps.Add(step);
            }
            return queue;
        }

        private static int ParseInt(string s, int fallback)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        private static double ParseDouble(string s, double fallback)
        {
            double v;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }
    }

    internal struct TorqueSegment
    {
        public readonly SegmentKind Kind;
        public readonly uint DurationMs, EndMilliNm;

        public TorqueSegment(SegmentKind kind, uint durationMs, uint endMilliNm)
        {
            Kind = kind; DurationMs = durationMs; EndMilliNm = endMilliNm;
        }
    }

    internal sealed class TrialPlan
    {
        public const int MaxSegments = 20;
        public const int EnduranceSpeed = 30000;
        public const uint EnduranceTorque = 16500, EnduranceHoldMs = 30000, EnduranceDwellMs = 30000;
        public readonly TrialKind Kind;
        public readonly int SpeedMilliRpm, Rounds;
        public readonly uint FirstMilliNm, DurationMs;
        public readonly TorqueSegment[] Segments;

        public TrialPlan(int speedMilliRpm, uint firstMilliNm, IEnumerable<TorqueSegment> segments)
        {
            Kind = TrialKind.Continuous; Rounds = 1; SpeedMilliRpm = speedMilliRpm;
            FirstMilliNm = firstMilliNm; Segments = segments.ToArray();
            if (speedMilliRpm == 0 || firstMilliNm == 0 || Segments.Length < 1 || Segments.Length > MaxSegments)
                throw new ArgumentException("填写非零转速、正预加载扭矩，以及 1～20 段曲线。");
            ulong total = 0;
            uint last = FirstMilliNm;
            foreach (TorqueSegment segment in Segments)
            {
                if (segment.DurationMs == 0 || (segment.Kind != SegmentKind.Hold && segment.Kind != SegmentKind.Ramp) ||
                    (segment.Kind == SegmentKind.Hold && segment.EndMilliNm != last))
                    throw new ArgumentException("各段时长须大于零，保持段目标须等于前一目标。");
                total += segment.DurationMs;
                last = segment.EndMilliNm;
            }
            if (total > int.MaxValue) throw new ArgumentException("曲线总时长超出协议范围。");
            DurationMs = (uint)total;
        }

        private TrialPlan(int rounds)
        {
            if (rounds < 1) throw new ArgumentException("循环轮数须大于零。");
            Kind = TrialKind.Endurance; Rounds = rounds; SpeedMilliRpm = EnduranceSpeed;
            FirstMilliNm = EnduranceTorque; DurationMs = EnduranceHoldMs;
            Segments = new TorqueSegment[0];
        }

        public static TrialPlan Endurance(int rounds) { return new TrialPlan(rounds); }

        public static TrialPlan AcceptanceCurve(int speedMilliRpm = 30000)
        {
            return new TrialPlan(speedMilliRpm, 5000, new[] {
                new TorqueSegment(SegmentKind.Hold, 10000, 5000),
                new TorqueSegment(SegmentKind.Ramp, 2000, 10000),
                new TorqueSegment(SegmentKind.Hold, 5000, 10000),
                new TorqueSegment(SegmentKind.Ramp, 2000, 15000),
                new TorqueSegment(SegmentKind.Hold, 10000, 15000),
                new TorqueSegment(SegmentKind.Ramp, 2000, 10000),
                new TorqueSegment(SegmentKind.Hold, 10000, 10000)
            });
        }

        public uint Target(uint elapsedMs, out int segmentIndex)
        {
            uint startMs = 0, target = FirstMilliNm;
            for (int i = 0; i < Segments.Length; i++)
            {
                var segment = Segments[i];
                if (elapsedMs < startMs + segment.DurationMs)
                {
                    segmentIndex = i;
                    long delta = (long)segment.EndMilliNm - target;
                    return (uint)(target + delta * (elapsedMs - startMs) / segment.DurationMs);
                }
                startMs += segment.DurationMs;
                target = segment.EndMilliNm;
            }
            segmentIndex = Segments.Length - 1;
            return target;
        }

        public string Parameters
        {
            get
            {
                if (Kind == TrialKind.Endurance)
                    return "rpm=30;target_nm=16.5;hold_s=30;dwell_s=30;rounds=" + Rounds.ToString(CultureInfo.InvariantCulture);
                return "rpm=" + Formats.Milli(SpeedMilliRpm) + ";preload_nm=" + Formats.Milli(FirstMilliNm) +
                    ";segments=" + string.Join("|", Segments.Select(s => s.Kind + ":" +
                    Formats.Milli(s.DurationMs) + "s:" + Formats.Milli(s.EndMilliNm) + "Nm"));
            }
        }
    }

    internal static class Formats
    {
        public static string Milli(long value) { return (value / 1000m).ToString("0.###", CultureInfo.InvariantCulture); }

        public static uint UnsignedMilli(string value, string label)
        {
            decimal result;
            if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                CultureInfo.InvariantCulture, out result) ||
                result < 0 || result > uint.MaxValue / 1000m || decimal.Truncate(result * 1000) != result * 1000)
                throw new ArgumentException(label + "须为非负数，最多三位小数。");
            return (uint)(result * 1000);
        }
    }

    internal sealed class ApprovalProfile
    {
        public readonly string Approval;
        public readonly int MaxRounds;
        private readonly uint maxSpeed, currentLimit, ramp, speedTolerance, torqueTolerance, stableMs;
        private readonly uint acquireMs, unloadTolerance, unloadMs, stopMs;
        private readonly BoardConfig config;

        private ApprovalProfile(Func<string, uint> number, string approval)
        {
            Approval = approval;
            maxSpeed = number("max_speed_mrpm");
            MaxRounds = checked((int)number("max_rounds"));
            currentLimit = number("current_limit_ma"); ramp = number("ramp_mnm_per_s");
            speedTolerance = number("speed_tol_mrpm"); torqueTolerance = number("torque_tol_mnm");
            stableMs = number("stable_ms"); acquireMs = number("acquire_timeout_ms");
            unloadTolerance = number("unload_tol_mnm"); unloadMs = number("unload_timeout_ms");
            stopMs = number("stop_timeout_ms");
            config = new BoardConfig {
                BootId = 1, SensorRangeMilliNm = number("sensor_range_mnm"), CoupledMaxMilliNm = number("max_torque_mnm"),
                TripMilliNm = number("trip_mnm"), MotorMaxAgeMs = checked((ushort)number("motor_max_age_ms")),
                TorqueMaxAgeMs = checked((ushort)number("torque_max_age_ms")), HoldTrigger = 1
            };
            if (!config.IsSafe || maxSpeed < 1 || maxSpeed > int.MaxValue || MaxRounds < 1 || ramp < 1 ||
                !Step(TrialPlan.AcceptanceCurve(), 1, 1).IsSafe(new BoardConfig { CoupledMaxMilliNm = uint.MaxValue }))
                throw new InvalidDataException("审核档案中的限值、容差或超时无效。");
        }

        public static ApprovalProfile Load(string path)
        {
            XDocument doc;
            using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 16384 }))
                doc = XDocument.Load(reader);
            XElement root = doc.Root;
            string approval = root == null ? null : (string)root.Attribute("approval");
            if (root == null || root.Name != "JointBenchProfile" || (string)root.Attribute("version") != "1" ||
                string.IsNullOrWhiteSpace(approval) || approval.Length > 128)
                throw new InvalidDataException("需要现场审核的 JointBenchProfile v1 文件和审核编号。");
            return new ApprovalProfile(key =>
            {
                uint result;
                var attributes = root.Attributes(key).ToArray();
                if (attributes.Length != 1 || !uint.TryParse(attributes[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out result))
                    throw new InvalidDataException("审核档案缺少有效的 " + key + "。");
                return result;
            }, approval);
        }

        public static ApprovalProfile Simulation()
        {
            var values = new Dictionary<string, uint> {
                { "max_speed_mrpm", 2000000000 }, { "max_rounds", 999999 }, { "current_limit_ma", 15000 },
                { "ramp_mnm_per_s", 1000000 }, { "speed_tol_mrpm", 1000 }, { "torque_tol_mnm", 500 },
                { "stable_ms", 300 }, { "acquire_timeout_ms", 12000 }, { "unload_tol_mnm", 300 },
                { "unload_timeout_ms", 15000 }, { "stop_timeout_ms", 10000 },
                { "sensor_range_mnm", 2000000000 }, { "max_torque_mnm", 1500000000 }, { "trip_mnm", 1800000000 },
                { "motor_max_age_ms", 50 }, { "torque_max_age_ms", 160 }
            };
            return new ApprovalProfile(key => values[key], "DIRECT-V2");
        }

        public BoardConfig Config(uint bootId)
        {
            BoardConfig settings = config;
            settings.BootId = bootId;
            return settings;
        }

        public BoardStepPlan Step(TrialPlan plan, uint bootId, uint planId)
        {
            return new BoardStepPlan {
                BootId = bootId, PlanId = planId, SpeedMilliRpm = plan.SpeedMilliRpm, CurrentLimitMilliA = currentLimit,
                TorqueMilliNm = plan.FirstMilliNm, RampMilliNmPerSecond = ramp, SpeedToleranceMilliRpm = speedTolerance,
                TorqueToleranceMilliNm = torqueTolerance, StableMs = stableMs, HoldMs = TrialPlan.EnduranceHoldMs,
                AcquireTimeoutMs = acquireMs, UnloadToleranceMilliNm = unloadTolerance, UnloadTimeoutMs = unloadMs,
                StopTimeoutMs = stopMs
            };
        }

        public void Validate(TrialPlan plan)
        {
            BoardStepPlan step = Step(plan, 1, 1);
            if (Math.Abs((long)plan.SpeedMilliRpm) > maxSpeed || plan.Rounds > MaxRounds || !step.IsSafe(config))
                throw new InvalidOperationException("试验超出所选档案的速度、扭矩、轮数或容差。");
            uint last = plan.FirstMilliNm;
            foreach (var segment in plan.Segments)
            {
                long difference = Math.Abs((long)segment.EndMilliNm - last);
                if (segment.EndMilliNm > config.CoupledMaxMilliNm || (ulong)difference * 1000 > (ulong)ramp * segment.DurationMs)
                    throw new InvalidOperationException("曲线超过审核档案的扭矩上限或斜率上限。");
                last = segment.EndMilliNm;
            }
        }

        public string Summary
        {
            get
            {
                return "max_rpm=" + Formats.Milli(maxSpeed) + ";max_rounds=" + MaxRounds.ToString(CultureInfo.InvariantCulture) +
                    ";current_a=" + Formats.Milli(currentLimit) + ";ramp_nm_s=" + Formats.Milli(ramp) +
                    ";speed_tol_rpm=" + Formats.Milli(speedTolerance) + ";torque_tol_nm=" + Formats.Milli(torqueTolerance) +
                    ";unload_tol_nm=" + Formats.Milli(unloadTolerance) + ";stable_s=" + Formats.Milli(stableMs) +
                    ";acquire_s=" + Formats.Milli(acquireMs) + ";unload_s=" + Formats.Milli(unloadMs) +
                    ";stop_s=" + Formats.Milli(stopMs) + ";range_nm=" + Formats.Milli(config.SensorRangeMilliNm) +
                    ";max_nm=" + Formats.Milli(config.CoupledMaxMilliNm) + ";trip_nm=" + Formats.Milli(config.TripMilliNm) +
                    ";motor_max_age_ms=" + config.MotorMaxAgeMs + ";torque_max_age_ms=" + config.TorqueMaxAgeMs;
            }
        }
    }
}
