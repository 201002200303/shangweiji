using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace MotorWorkbench
{
    internal enum StepAction { Wave, PositionArrival, PositionTimed, SpeedHold }

    internal sealed class Segment
    {
        public ControlMode Mode = ControlMode.Torque;
        public CoupledLoadPlan CoupledLoad;
        public string Name;
        public string Shape;
        public double Duration;
        public int PositionCycles = 1;
        public double ScheduledDuration { get { return Duration * PositionCycles; } }

        public double PairPeak()
        {
            double net = Offset + Amplitude;
            double lastStart = (PositionCycles - 1) * net;
            return Math.Max(Math.Max(Math.Abs(Offset), Math.Abs(net)),
                Math.Max(Math.Abs(lastStart + Offset), Math.Abs(lastStart + net)));
        }

        public double RepeatedValueAt(double time)
        {
            if (PositionCycles == 1) return At(time);
            if (time >= ScheduledDuration) return At(Duration);
            return At(time % Duration);
        }
        public bool Infinite;
        public double ServoCurrent = SettingsStore.Current.ServoCurrent;
        // 电流没有协议定义的“无限”值。勾选后改用下方填写的有限电流上限。
        public bool UseMotorCurrentLimit;
        public double MotorCurrentLimit;
        public bool Rest;
        public double BrakeTorque;
        public double SpeedLimitRpm = 60;
        public double BrakeTargetNm { get { return CoupledLoad == null ? BrakeTorque : CoupledLoad.TargetTorqueNm; } }
        public bool MixedPosition;
        public double MixedKp = 1, MixedKd = .1, MixedTorque;
        public string MotionCurve = "直接给定";
        public bool HasExtendedOptions { get { return UseMotorCurrentLimit || MotorCurrentLimit>0 || MotionCurve!="直接给定"; } }
        public double EffectiveCurrent { get { return UseMotorCurrentLimit ? MotorCurrentLimit : ServoCurrent; } }
        // Legacy v1 queue/XML compatibility fields; not used by current TrialComposer UI or execution.
        public bool HoldAfterRamp;
        public string TimingMode = "给定时长";
        public int Cycles = 1;
        public string DurationUnit = "秒", PeriodUnit = "秒";
        public double Offset;
        public double Amplitude;
        public double Frequency;
        public double PhaseDegrees;
        public double CycleFraction = 1;
        public double Duty = .5;
        public bool ArcEaseIn;
        public bool JoinPrevious;
        public bool Included = true;
        public StepAction Action;
        public double ArrivalTimeout = 30;
        public double FirstLegSeconds = 2;
        public bool IsPositionPair { get { return Action == StepAction.PositionArrival || Action == StepAction.PositionTimed; } }
        public bool WaitsForFeedback { get { return Action == StepAction.PositionArrival || Action == StepAction.SpeedHold; } }
        public bool StepPoints;
        public double[] Times;
        public double[] Values;

        public double At(double t)
        {
            if (Times != null)
            {
                t = t / Duration * Times[Times.Length - 1];
                int i = Array.BinarySearch(Times, t);
                if (i >= 0) return Values[i];
                i = ~i;
                if (i == 0) return Values[0];
                if (i == Times.Length) return Values[i - 1];
                if (StepPoints) return Values[i - 1];
                double u = (t - Times[i - 1]) / (Times[i] - Times[i - 1]);
                return Values[i - 1] + u * (Values[i] - Values[i - 1]);
            }
            double phase = t * Frequency + PhaseDegrees / 360.0;
            phase -= Math.Floor(phase);
            switch (Shape)
            {
                case "正弦": return Offset + Amplitude * Math.Sin(2 * Math.PI * phase);
                case "三角": return Offset + Amplitude * (1 - 4 * Math.Abs(phase - 0.5));
                case "线性斜坡": return Offset + Amplitude * Math.Min(1, t / Duration);
                case "正弦弧":
                    double u = Math.Max(0, Math.Min(1, t / Duration));
                    return Offset + Amplitude * (ArcEaseIn ? 1 - Math.Cos(Math.PI * u / 2) : Math.Sin(Math.PI * u / 2));
                case "脉冲": return Offset + (phase < Duty ? Amplitude : 0);
                default: return Offset;
            }
        }

        public double PositionVelocity(double time)
        {
            double t = Math.Max(0, Math.Min(Duration, time));
            if (PositionCycles > 1) t = time >= ScheduledDuration ? Duration : time % Duration;
            if (Times != null)
            {
                if (StepPoints || t >= Duration) return 0;
                double sourceTime = t / Duration * Times[Times.Length - 1];
                int index = Array.BinarySearch(Times, sourceTime);
                int right = index >= 0 ? index + 1 : ~index;
                if (right <= 0 || right >= Times.Length) return 0;
                return (Values[right] - Values[right - 1]) / (Times[right] - Times[right - 1])
                    * Times[Times.Length - 1] / Duration;
            }
            double phase = t * Frequency + PhaseDegrees / 360;
            switch (Shape)
            {
                case "正弦": return Amplitude * 2 * Math.PI * Frequency * Math.Cos(2 * Math.PI * (phase - Math.Floor(phase)));
                case "三角": return Amplitude * 4 * Frequency * (phase - Math.Floor(phase) < .5 ? 1 : -1);
                case "线性斜坡": return t < Duration ? Amplitude / Duration : 0;
                case "正弦弧":
                    double angle = Math.PI * t / (2 * Duration);
                    return Amplitude * Math.PI / (2 * Duration) * (ArcEaseIn ? Math.Sin(angle) : Math.Cos(angle));
                default: return 0;
            }
        }

        public void GetRange(out double low, out double high)
        {
            if (Values != null)
            {
                low = high = Values[0];
                foreach (double value in Values)
                {
                    low = Math.Min(low, value);
                    high = Math.Max(high, value);
                }
            }
            else if (Shape == "正弦" || Shape == "三角")
            {
                low = Math.Min(At(0), At(Duration)); high = Math.Max(At(0), At(Duration));
                double a = PhaseDegrees / 360.0, b = a + Duration * Frequency;
                if (b - a >= 1) { low = Offset - Math.Abs(Amplitude); high = Offset + Math.Abs(Amplitude); }
                else {
                    double[] extrema = Shape == "正弦" ? new[] { .25, .75 } : new[] { 0.0, .5 };
                    foreach (double e in extrema) {
                        double x = Math.Ceiling(a - e) + e;
                        if (x <= b) { double v = At((x-a)/Frequency); low=Math.Min(low,v);high=Math.Max(high,v); }
                    }
                }
            }
            else if (Shape == "脉冲")
            {
                low = Math.Min(Offset,Offset+Amplitude);high=Math.Max(Offset,Offset+Amplitude);
            }
            else
            {
                double end = At(Duration);
                low = Math.Min(Offset, end);
                high = Math.Max(Offset, end);
            }
        }

        public double Peak()
        {
            double low, high;
            GetRange(out low, out high);
            return Math.Max(Math.Abs(low), Math.Abs(high));
        }

        public Segment Copy()
        {
            var copy = (Segment)MemberwiseClone();
            if(Times!=null)copy.Times=(double[])Times.Clone();
            if(Values!=null)copy.Values=(double[])Values.Clone();
            return copy;
        }

        public static Segment FromCsv(string path, ControlMode mode, bool trial = false)
        {
            double minDuration = trial ? QueueProgram.TrialMinimumSegment : QueueProgram.MinimumSegment;
            var times = new List<double>();
            var values = new List<double>();
            foreach (string line in File.ReadLines(path))
            {
                string row = line.Trim();
                if (row.Length == 0) continue;
                if (times.Count == 0 && row == "time_s,torque_nm")
                {
                    mode = ControlMode.Torque;
                    continue;
                }
                if (times.Count == 0 && row == "time_s,value") continue;
                string[] fields = row.Split(',');
                double time, value;
                double limit = QueueProgram.EncodingPeak(mode);
                if (fields.Length != 2 || !Number(fields[0], out time) || !Number(fields[1], out value)
                    || time < 0 || time > QueueProgram.MaxDuration || Math.Abs(value) > limit
                    || (times.Count == 0 ? time != 0 : time <= times[times.Count - 1]))
                    throw new FormatException("CSV 需从 0 秒开始，时间严格递增且为有限数值，给定绝对值不超过 " + limit + " " + QueueProgram.Unit(mode) + "。");
                times.Add(time);
                values.Add(value);
                if (times.Count > 100000) throw new FormatException("CSV 最多支持 100000 个点。");
            }
            if (times.Count < 2 || times[times.Count - 1] < minDuration)
                throw new FormatException(string.Format("CSV 至少需要两个时间点，曲线至少 {0:0.###} 秒。", minDuration));
            return new Segment { Mode = mode, Name = Path.GetFileNameWithoutExtension(path), Shape = "CSV", Duration = times[times.Count - 1], Times = times.ToArray(), Values = values.ToArray() };
        }

        private static bool Number(string input, out double value)
        {
            return double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }

    internal sealed class RunSample
    {
        public int Segment;
        public double PlannedTime;
        public double PeriodSeconds = WaveRunner.PeriodMs / 1000.0;
        public double PlannedSeparation;
        public double LatenessSeconds;
        public double SentTime;
        public double? FeedbackTime;
        public double Target;
        public double PositionVelocity;
        public double? MixedVelocity;
        public double? PhaseCurrentQuery, PhaseCurrentQueryTime, ControlReplyTime;
        public double? Speed;
        public MotorFeedback Feedback;
        public string Event = "sample";
        public double PreparationSeconds;
        public long Iteration = 1;
        public double LocalTime;
        public string GroupName;
        public int Leg = -1;
        public double PairStart, WindowEnd;
        public int PositionCycle = 1;
        public double PlotOffset;
        public bool Checkpoint;
        public double? Measured;
        public double? SentTarget, MeasurementTime;
        public double? BrakeDemand, BrakeMeasured;
        public double? TrackingError { get { return Measured - SentTarget; } }
        public string MotionState;
    }

    internal static class WaveRunner
    {
        public const int PeriodMs = 50;
        public const int TrialPeriodMs = 5;

        public static double TrialPeriod(Segment step)
        {
            return (step.MixedPosition ? PeriodMs : TrialPeriodMs) / 1000.0;
        }

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint period);

        public static IDisposable PreciseTimer(bool enabled)
        {
            return enabled && timeBeginPeriod(1) == 0 ? new TimerResolution() : null;
        }

        private sealed class TimerResolution : IDisposable
        {
            public void Dispose() { timeEndPeriod(1); }
        }

        public static IEnumerable<RunSample> Plan(Segment[] queue)
        {
            long index = 0; double start = 0;
            for (int i=0;i<queue.Length;i++) {
                Segment segment=queue[i];double end=start+segment.Duration;
                while(index*PeriodMs/1000.0 < end-1e-9) {
                    double time=index*PeriodMs/1000.0;
                    double target=segment.At(time-start);
                    if(segment.Mode==ControlMode.Current||segment.Mode==ControlMode.Torque)target=Math.Round(target,2,MidpointRounding.AwayFromZero);
                    yield return new RunSample{Segment=i,PlannedTime=time,Target=target};index++;
                }
                start=end;
            }
        }

        public static void Play(IEnumerable<RunSample> plan, double duration, Stopwatch clock, double roundStart, ref double last,
            CancellationToken stop, Func<RunSample, double?> exchange, Action<RunSample> record, bool live, WorkbenchSettings settings = null)
        {
            settings = settings ?? SettingsStore.Current.Copy();
            int lateCount = 0;double scheduleOffset=0;
            foreach (RunSample sample in plan)
            {
                // Anchor each point to the queue clock. A late wakeup must not
                // shift every subsequent point, and catch-up must not burst.
                double scheduled = roundStart + scheduleOffset + sample.PlannedTime;
                bool fast = sample.PeriodSeconds < PeriodMs / 1000.0;
                double spacing = sample.PeriodSeconds / 2;
                if (sample.PlannedSeparation > 0) spacing = Math.Min(spacing, sample.PlannedSeparation / 2);
                double due = Math.Max(scheduled, last + spacing);
                while (clock.Elapsed.TotalSeconds < due)
                {
                    if (fast && live && due - clock.Elapsed.TotalSeconds <= .006)
                    {
                        stop.ThrowIfCancellationRequested();
                        Thread.SpinWait(80);
                    }
                    else if (stop.WaitHandle.WaitOne(fast && live ? 1 : 2)) stop.ThrowIfCancellationRequested();
                }
                stop.ThrowIfCancellationRequested();
                sample.SentTime = clock.Elapsed.TotalSeconds;
                double late=sample.SentTime-scheduled;
                sample.LatenessSeconds = late;
                double stopLimit = settings.LateMilliseconds / 1000.0;
                double skipLimit = fast ? Math.Min(stopLimit, sample.PeriodSeconds * 2) : stopLimit;
                bool severeLate = late > stopLimit;
                if (!severeLate) lateCount = 0;
                if (live && (severeLate || (!sample.Checkpoint && late > skipLimit)))
                {
                    if (severeLate) lateCount++;
                    sample.Event = "skipped_late";
                    record(sample);
                    if (severeLate && settings.LateAction == MonitorAction.停止 && lateCount >= settings.LateCount)
                        throw new IOException("连续严重迟到达到 " + lateCount + " 次，当前迟到 " + (late * 1000).ToString("0.##") + " ms，停机阈值 " + settings.LateMilliseconds + " ms。");
                    if (sample.Checkpoint && severeLate)
                        throw new IOException("换向检查点迟到 " + (late * 1000).ToString("0.##") + " ms，超过停机阈值 " + settings.LateMilliseconds + " ms，已停止本段。");
                    continue;
                }
                lateCount = 0;
                last = sample.SentTime;
                try
                {
                    sample.Feedback = null;
                    sample.Speed = null;
                    sample.FeedbackTime = null;
                    sample.Speed = exchange(sample);
                    if (sample.Speed.HasValue) sample.FeedbackTime = clock.Elapsed.TotalSeconds;
                }
                finally
                {
                    record(sample);
                    if (sample.PreparationSeconds > 0)
                    {
                        scheduleOffset += sample.PreparationSeconds;
                        if (fast)
                            scheduleOffset += Math.Max(0, clock.Elapsed.TotalSeconds - sample.SentTime -
                                sample.PeriodSeconds - sample.PreparationSeconds);
                    }
                }
            }
            while (duration > 0 && clock.Elapsed.TotalSeconds < roundStart + scheduleOffset + duration)
                if (stop.WaitHandle.WaitOne(2)) stop.ThrowIfCancellationRequested();
            stop.ThrowIfCancellationRequested();
        }
    }
}
