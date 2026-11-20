using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml.Linq;

namespace MotorWorkbench
{
    internal enum ControlMode { Torque, Current, Position, Velocity }

    internal static class QueueProgram
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        // 新增控制量时，在这里补名称、单位、实机峰值和相邻步长，并在 Encos 增加对应指令。
        public static readonly string[] ModeNames = { "扭矩给定", "电流", "相对角度", "转速" };
        private static readonly string[] Units = { "N·m", "A", "°", "rpm" };
        public const double MaxDuration = 1000000000;
        public const int PositionCommandLimit = 1000000000;
        public const int MaxPositionPeriod = 1000000000;
        public const string PositionReferenceHelp = "首次进入角度段读取累计位置为0°，本次各角度段共用基准；单圈显示不改变绝对目标。";
        public const double MinimumSegment = WaveRunner.PeriodMs / 1000.0;
        public const double TrialMinimumSegment = WaveRunner.TrialPeriodMs / 1000.0;
        public static string Unit(ControlMode mode) { return Units[(int)mode]; }
        public static double EncodingPeak(ControlMode mode) {return mode==ControlMode.Current||mode==ControlMode.Torque?327.67:1000000000;}
        public static double LivePeak(ControlMode mode) {return Peak(mode,SettingsStore.Current);}
        static double Peak(ControlMode mode,WorkbenchSettings s) {double bound=mode==ControlMode.Current?s.MaxCurrent:mode==ControlMode.Torque?s.MaxTorque:mode==ControlMode.Position?s.MaxTravel:s.MaxSpeed;return bound>0?Math.Min(bound,EncodingPeak(mode)):EncodingPeak(mode);}
        public static void ValidateQueue(Segment[] queue, bool repeat, bool trial = false) {
            if(queue.Length==0)throw new InvalidOperationException("请至少添加一段波形。");
            if(queue.Take(queue.Length-1).Any(w=>w.Infinite))throw new InvalidOperationException("持续运行段应位于队尾，否则后续段不可达。");
            foreach(var w in queue) {
                if (!TrialDocument.Finite(w.BrakeTorque) || w.BrakeTorque < 0 || w.BrakeTorque > int.MaxValue / 1000.0 ||
                    !TrialDocument.Finite(w.SpeedLimitRpm) || w.SpeedLimitRpm <= 0 || w.SpeedLimitRpm > int.MaxValue / 1000.0 ||
                    (w.BrakeTorque != 0 && (w.CoupledLoad != null || (w.Mode != ControlMode.Velocity && w.Mode != ControlMode.Position))))
                    throw new ArgumentException(w.Name + " 的制动扭矩或位置速度限制无效。");
                if (w.Rest && (w.Mode != ControlMode.Current || w.Shape != "恒值" || w.Action != StepAction.Wave ||
                    w.Offset != 0 || w.Amplitude != 0 || w.Times != null || w.JoinPrevious))
                    throw new ArgumentException(w.Name + " 的 Rest 段须为恒定零电流。");
                double minSegment = trial && !w.MixedPosition ? TrialMinimumSegment : MinimumSegment;
                if(!Enum.IsDefined(typeof(ControlMode),w.Mode)||double.IsNaN(w.Duration)||double.IsInfinity(w.Duration)||w.Duration<minSegment||w.Duration>MaxDuration)
                    throw new ArgumentException(string.Format("波形时长必须为有限正数，至少 {0:0.#} ms。", minSegment * 1000));
                if (w.PositionCycles < 1 || w.PositionCycles > 1000000000 ||
                    (w.Mode != ControlMode.Position && w.PositionCycles != 1) || w.ScheduledDuration > MaxDuration)
                    throw new ArgumentException(w.Name + " 的周期数或总时长超出范围。");
                if(double.IsNaN(w.Peak())||double.IsInfinity(w.Peak())||w.Peak()>EncodingPeak(w.Mode))throw new ArgumentException(w.Name+" 超过报文/数值输入范围。");
                if (w.Shape == "正弦" || w.Shape == "三角" || w.Shape == "脉冲")
                {
                    double period = trial ? WaveRunner.TrialPeriod(w) : MinimumSegment;
                    if (!TrialDocument.Finite(w.Frequency) || w.Frequency <= 0 || w.Frequency >= .5 / period)
                        throw new ArgumentException(w.Name + "：波形周期必须大于 " + (2000 * period).ToString("0.##") +
                            " ms，当前给定间隔为 " + (1000 * period).ToString("0.##") + " ms。");
                }
                if(w.ServoCurrent<.1||w.ServoCurrent>409.5||double.IsNaN(w.ServoCurrent))throw new ArgumentException("伺服电流超出报文范围。");
                if (w.MixedPosition && (w.Mode != ControlMode.Position || !TrialDocument.Finite(w.MixedKp) ||
                    w.MixedKp < 0 || w.MixedKp > 65535 || !TrialDocument.Finite(w.MixedKd) || w.MixedKd < 0 ||
                    w.MixedKd > 65535 || !TrialDocument.Finite(w.MixedTorque) || w.MixedTorque < -3276.8 || w.MixedTorque > 3276.7))
                    throw new ArgumentException(w.Name + " 的力位混控参数无效。");
                if(!new[]{"直接给定","线性斜坡","平滑正弦"}.Contains(w.MotionCurve))throw new ArgumentException("未知换向轨迹。");
                if(!TrialDocument.Finite(w.MotorCurrentLimit)||w.MotorCurrentLimit<0||w.MotorCurrentLimit>409.5)
                    throw new ArgumentException("电机允许电流超出报文范围。");
                if(!Enum.IsDefined(typeof(StepAction),w.Action)
                    ||(w.IsPositionPair && (w.Mode!=ControlMode.Position||w.Shape!="恒值"||w.JoinPrevious
                        ||!TrialDocument.Finite(w.Offset+w.Amplitude)||w.PairPeak()>EncodingPeak(w.Mode)
                        ||Math.Abs(w.Amplitude)>EncodingPeak(w.Mode)))
                    ||(w.Action==StepAction.SpeedHold && (w.Mode!=ControlMode.Velocity||w.Shape!="恒值"||w.JoinPrevious))
                    ||(w.Action==StepAction.PositionArrival && (!TrialDocument.Finite(w.ArrivalTimeout)||w.ArrivalTimeout<.1||w.ArrivalTimeout>MaxDuration))
                    ||(w.Action==StepAction.SpeedHold && (!TrialDocument.Finite(w.ArrivalTimeout)||w.ArrivalTimeout<0||(w.ArrivalTimeout>0&&w.ArrivalTimeout<.1)||w.ArrivalTimeout>MaxDuration))
                    ||((w.Action==StepAction.PositionTimed || w.Action==StepAction.PositionArrival&&w.MotionCurve!="直接给定") &&
                        (!TrialDocument.Finite(w.FirstLegSeconds)||w.FirstLegSeconds<.1||w.Duration-w.FirstLegSeconds<.1-1e-9)))
                    throw new ArgumentException(w.Name+" 的执行方式或时长无效。按时间运行的换向轨迹每程至少 0.1 秒。");
            }
        }
        public static IEnumerable<RunSample> Prepare(Segment[] queue,bool repeat,bool live,double positionTravel=PositionCommandLimit,bool trial=false) {
            if ((!trial || live) && queue.Any(step => step.CoupledLoad != null || step.BrakeTorque != 0))
                throw new InvalidOperationException(CoupledLoadPlan.BoardModeRequired);
            ValidateQueue(queue,repeat,trial);if(live) {
                var settings=SettingsStore.Current;
                foreach(var w in queue) {
                    if((w.Mode==ControlMode.Position||w.Mode==ControlMode.Velocity)&&!w.MixedPosition&&w.EffectiveCurrent<.1)
                        throw new InvalidOperationException(w.Name+"：请填写已确认的电机允许电流上限；不设限不是发送零或协议最大值。");
                    double peak=w.IsPositionPair?w.PairPeak():w.Peak();
                    if(peak>Peak(w.Mode,settings)+1e-9)throw new InvalidOperationException(w.Name+" 峰值 "+peak+" "+Unit(w.Mode)+" 超过设备档案限值 "+Peak(w.Mode,settings)+"；请检查设备档案。");
                }
            }
            return WaveRunner.Plan(queue);
        }

        public static double FoldDegrees(double angle)
        {
            double wrapped = angle % 360.0;
            if (wrapped < 0) wrapped += 360.0;
            if (wrapped < 1e-6 || wrapped > 360.0 - 1e-6) return 0;
            return wrapped;
        }

        public static void ValidatePositionTravel(double limit) {if(double.IsNaN(limit)||double.IsInfinity(limit)||limit<=0)throw new ArgumentException("行程应为有限正数。");}

        internal static XElement WriteSegment(Segment segment)
        {
            return new XElement("wave", new XAttribute("name", segment.Name ?? "未命名"), new XAttribute("mode", segment.Mode),
                new XAttribute("shape",segment.Shape),new XAttribute("seconds",segment.Duration),new XAttribute("infinite",segment.Infinite),
                new XAttribute("durationUnit",segment.DurationUnit),new XAttribute("periodUnit",segment.PeriodUnit),
                new XAttribute("servoCurrent",segment.ServoCurrent),
                segment.MixedPosition ? new object[] { new XAttribute("mixedPosition", true),
                    new XAttribute("mixedKp", segment.MixedKp), new XAttribute("mixedKd", segment.MixedKd),
                    new XAttribute("mixedTorque", segment.MixedTorque) } : null,
                segment.HasExtendedOptions?new object[]{
                    new XAttribute("motorCurrent",segment.MotorCurrentLimit),
                    new XAttribute("useMotorCurrent",segment.UseMotorCurrentLimit),new XAttribute("motionCurve",segment.MotionCurve)}:null,
                new XAttribute("holdAfterRamp",segment.HoldAfterRamp),new XAttribute("timing",segment.TimingMode),new XAttribute("cycles",segment.Cycles),
                new XAttribute("offset",segment.Offset),new XAttribute("amplitude",segment.Amplitude),new XAttribute("frequency",segment.Frequency),
                new XAttribute("phase",segment.PhaseDegrees),new XAttribute("fraction",segment.CycleFraction),new XAttribute("duty",segment.Duty),
                new XAttribute("easeIn",segment.ArcEaseIn),new XAttribute("join",segment.JoinPrevious),new XAttribute("stepPoints",segment.StepPoints),
                segment.PositionCycles == 1 ? null : new XAttribute("positionCycles", segment.PositionCycles),
                segment.Included?null:new XAttribute("included",false),
                segment.Action==StepAction.Wave?null:new object[]{new XAttribute("action",segment.Action),new XAttribute("arrivalTimeout",segment.ArrivalTimeout),new XAttribute("firstLegSeconds",segment.FirstLegSeconds)},
                segment.CoupledLoad == null ? null : segment.CoupledLoad.ToXml(),
                segment.Rest ? new XAttribute("rest", true) : null,
                segment.BrakeTorque == 0 ? null : new XAttribute("brakeNm", segment.BrakeTorque),
                segment.SpeedLimitRpm == 60 ? null : new XAttribute("speedLimitRpm", segment.SpeedLimitRpm),
                segment.Times==null?null:segment.Times.Select((t,i)=>new XElement("point",new XAttribute("time",t),new XAttribute("value",segment.Values[i]))));
        }

        public static void Save(string path, Segment[] queue, bool repeat)
        {
            if (queue.Any(wave => wave.CoupledLoad != null || wave.Rest || wave.BrakeTorque != 0 || wave.SpeedLimitRpm != 60))
                throw new InvalidOperationException("协同负载只支持 v6 试验文件。");
            if (queue.Any(wave => wave.MixedPosition))
                throw new InvalidOperationException("力位混控请保存为试验文件。");
            if (queue.Any(wave => wave.PositionCycles != 1))
                throw new InvalidOperationException("含段内周期的波形请保存为试验文件。");
            new XElement("MotorWorkbenchQueue", new XAttribute("version", queue.Any(w=>w.HasExtendedOptions)?5:4), new XAttribute("repeat", repeat),
                queue.Select(WriteSegment)).Save(path);
        }

        public static Segment[] Load(string path, out bool repeat)
        {
            XElement root = XElement.Load(path);
            if (root.Name != "MotorWorkbenchQueue" || ((int?)root.Attribute("version") != 1 && (int?)root.Attribute("version") != 2 && (int?)root.Attribute("version") != 3 && (int?)root.Attribute("version") != 4 && (int?)root.Attribute("version") != 5))
                throw new FormatException("队列文件格式或版本不受支持。");
            repeat = (bool?)root.Attribute("repeat") ?? false;
            Segment[] queue = root.Elements("wave").Select(wave=>ReadSegment(wave)).ToArray();
            ValidateQueue(queue, repeat);
            if (queue.Any(wave => wave.MixedPosition))
                throw new FormatException("力位混控只支持试验文件格式。");
            if (queue.Any(wave => wave.PositionCycles != 1))
                throw new FormatException("队列文件中的段内周期只支持试验文件格式。");
            return queue;
        }

        internal static Segment ReadSegment(XElement node, bool trial = false, bool allowCoupled = false, bool allowStream = false)
        {
            ControlMode mode;
            string shape = (string)node.Attribute("shape");
            if (!Enum.TryParse((string)node.Attribute("mode"), out mode) || !Enum.IsDefined(typeof(ControlMode), mode)
                || !new[] { "恒值", "正弦", "三角", "线性斜坡", "正弦弧", "脉冲", "CSV" }.Contains(shape))
                throw new FormatException("队列文件有无效控制量或波形。");
            bool position = mode == ControlMode.Position;
            double valueLimit = EncodingPeak(mode);
            StepAction action = StepAction.Wave;
            var actionText = (string)node.Attribute("action");
            if(actionText!=null && (!Enum.TryParse(actionText,out action)||!Enum.IsDefined(typeof(StepAction),action)))
                throw new FormatException("不支持的波形执行方式。");
            bool signedAmplitude = shape == "线性斜坡" || shape == "正弦弧" || action==StepAction.PositionTimed || action==StepAction.PositionArrival;
            double amplitudeLimit = signedAmplitude ? valueLimit * 2 : valueLimit;
            double minFrequency = shape == "正弦" || shape == "三角" ? 1.0 / MaxPositionPeriod : 0;
            double minSegment = trial ? TrialMinimumSegment : MinimumSegment;
            var wave = new Segment { Mode = mode, Shape = shape, Name = (string)node.Attribute("name") ?? "波形",
                Duration = ReadNumber(node, "seconds", minSegment, MaxDuration), Offset = ReadNumber(node, "offset", -valueLimit, valueLimit),
                Amplitude = ReadNumber(node, "amplitude", signedAmplitude ? -amplitudeLimit : 0, amplitudeLimit),
                Frequency = ReadNumber(node, "frequency", minFrequency,
                    trial ? 500.0 / WaveRunner.TrialPeriodMs : 10) };
            var loads = node.Elements("coupledLoad").Take(2).ToArray();
            if (loads.Length > 1 || (loads.Length == 1 && !allowCoupled))
                throw new FormatException("协同负载只能在 v6 试验段中定义一次。");
            if (loads.Length == 1) wave.CoupledLoad = CoupledLoadPlan.FromXml(loads[0]);
            if (!allowStream && (node.Attribute("rest") != null || node.Attribute("brakeNm") != null || node.Attribute("speedLimitRpm") != null))
                throw new FormatException("流控参数需要 v7 试验配方。");
            wave.Rest = (bool?)node.Attribute("rest") ?? false;
            wave.BrakeTorque = (double?)node.Attribute("brakeNm") ?? 0;
            wave.SpeedLimitRpm = (double?)node.Attribute("speedLimitRpm") ?? 60;
            wave.Action=action;
            wave.PositionCycles=(int?)node.Attribute("positionCycles") ?? 1;
            wave.Included=(bool?)node.Attribute("included") ?? true;
            wave.ArrivalTimeout=(double?)node.Attribute("arrivalTimeout") ?? 30;
            wave.FirstLegSeconds=(double?)node.Attribute("firstLegSeconds") ?? 2;
            wave.PhaseDegrees=(double?)node.Attribute("phase") ?? 0;
            wave.CycleFraction=(double?)node.Attribute("fraction") ?? 1;
            wave.Duty=(double?)node.Attribute("duty") ?? .5;
            wave.ArcEaseIn=(bool?)node.Attribute("easeIn") ?? false;
            wave.JoinPrevious=(bool?)node.Attribute("join") ?? false;
            wave.StepPoints=(bool?)node.Attribute("stepPoints") ?? false;
            wave.ServoCurrent=(double?)node.Attribute("servoCurrent") ?? SettingsStore.Current.ServoCurrent;
            wave.MixedPosition = (bool?)node.Attribute("mixedPosition") ?? false;
            wave.MixedKp = (double?)node.Attribute("mixedKp") ?? wave.MixedKp;
            wave.MixedKd = (double?)node.Attribute("mixedKd") ?? wave.MixedKd;
            wave.MixedTorque = (double?)node.Attribute("mixedTorque") ?? wave.MixedTorque;
            wave.UseMotorCurrentLimit=(bool?)node.Attribute("useMotorCurrent")??false;
            wave.MotorCurrentLimit=(double?)node.Attribute("motorCurrent")??0;
            wave.MotionCurve=(string)node.Attribute("motionCurve")??"直接给定";
            wave.HoldAfterRamp=(bool?)node.Attribute("holdAfterRamp") ?? false;
            wave.TimingMode=(string)node.Attribute("timing") ?? "给定时长";
            wave.Cycles=(int?)node.Attribute("cycles") ?? 1;
            wave.Infinite = (bool?)node.Attribute("infinite") ?? false;
            wave.DurationUnit = (string)node.Attribute("durationUnit") ?? "秒";
            wave.PeriodUnit = (string)node.Attribute("periodUnit") ?? "秒";
            if (shape == "CSV")
            {
                var points = node.Elements("point").Take(100001).ToArray();
                if (points.Length < 2 || points.Length > 100000) throw new FormatException("控制点数量无效。");
                wave.Times = points.Select(point => ReadNumber(point, "time", 0, MaxDuration)).ToArray();
                wave.Values = points.Select(point => ReadNumber(point, "value", -valueLimit, valueLimit)).ToArray();
                if (wave.Times[0] != 0 || wave.Times.Last() < minSegment)
                    throw new FormatException(string.Format("控制点需从 0 秒开始，原始曲线至少 {0:0.###} 秒。", minSegment));
                for (int i = 1; i < points.Length; i++)
                    if (wave.Times[i] <= wave.Times[i - 1]) throw new FormatException("控制点时间必须严格递增。");
            }
            return wave;
        }

        private static double ReadNumber(XElement node, string key, double min, double max)
        {
            double value;
            if (!double.TryParse((string)node.Attribute(key), NumberStyles.Float, Invariant, out value)
                || double.IsNaN(value) || value < min || value > max)
                throw new FormatException("队列文件中的数值超出范围。");
            return value;
        }

        public static string Execute(Segment[] queue, IEnumerable<RunSample> plan, bool repeat, ICanLink adapter, int id,
            CancellationToken token, Stopwatch clock, TextWriter log, Action<string> report, Action<RunProgress> progress = null, TrialSchedule schedule = null)
        {
            if (queue.Any(step => step.CoupledLoad != null || step.BrakeTorque != 0))
                throw new InvalidOperationException(CoupledLoadPlan.BoardModeRequired);
            var settings = SettingsStore.Current.Copy();
            IMotionRunChannel channel = adapter == null ? null : new UsbCanMotionRunChannel(adapter, id, settings, schedule != null);
            var sink = new TelemetrySink(log, clock, channel != null, id, progress);
            var safety = new LegacyMotionSafety(settings);
            var anchors = new MotionModeAnchors();
            long samples=0, skipped=0;
            double completedTime=0;
            long round = 0;
            RunSample active = null;
            bool type3Current = schedule != null && settings.UseType3CurrentFeedback && settings.TemperatureAction == MonitorAction.关闭;
            bool type3Velocity = schedule != null && settings.UseType3VelocityFeedback && settings.TemperatureAction == MonitorAction.关闭;
            if (schedule != null && settings.TemperatureAction != MonitorAction.关闭 &&
                ((settings.UseType3CurrentFeedback && queue.Any(s => s.Mode == ControlMode.Current)) ||
                 (settings.UseType3VelocityFeedback && queue.Any(s => s.Mode == ControlMode.Velocity))))
                sink.Record("notice", 0, null, null, "", "温度监控已开启，电流/转速段自动改用含驱动温度的类型 1 回包（已忽略类型 3 开关）。");
            int checkedPairs=0, reachedPairs=0, reachedPeaks=0, missedPeaks=0, unknownPeaks=0;
            bool firstLegReached=false;
            string notice=null;
            int noticeSegment=-1;
            var peakCheck=new SpeedPeakCheck();
            string lastFrames="";
            var frames = new StringBuilder();
            Action<string> trace = frame =>
            {
                if (frames.Length < 2048) frames.Append(frame).Append(" | ");
            };
            string outcome = "完成";
            double duration = schedule == null ? queue.Sum(wave => wave.Duration) : schedule.Duration;
            sink.WriteHeader();
            try
            {
                using (WaveRunner.PreciseTimer(adapter != null && schedule != null &&
                    queue.Any(step => WaveRunner.TrialPeriod(step) < MinimumSegment)))
                {
                sink.Record("start", 0, null, null, "", (repeat ? "持续循环" : "单次运行") + "；外部扭矩未采集；target为电机给定，轮次不代表扭矩达标次数");
                if (channel != null)
                    channel.Initialize(queue, token, trace, frames,
                        (entry, segment, raw, message) => sink.Record(entry, 0, null, segment, raw, message));
                double firstRound = clock.Elapsed.TotalSeconds;
                double lastDispatch = firstRound - 1;
                double roundStart = firstRound;
                bool infinite = schedule == null && queue.Last().Infinite;
                do
                {
                    round++;
                    long cycle = round;
                    int lastReportedSegment = -1;
                    double nextReport = 0;
                    WaveRunner.Play(plan, schedule!=null&&schedule.WaitsForFeedback?0:duration, clock, roundStart, ref lastDispatch, token, sample =>
                    {
                        active = sample;
                        if(schedule!=null) cycle=sample.Iteration;
                        if (channel != null) channel.ResetDispatch();
                        sample.SentTarget = sample.Measured = sample.MeasurementTime = sample.PhaseCurrentQuery =
                            sample.PhaseCurrentQueryTime = sample.ControlReplyTime = null;
                        if (channel == null) return null;
                        Segment segment = queue[sample.Segment];
                        bool newPair;
                        double? origin = anchors.Prepare(segment, sample, cycle, channel, settings, safety, token,
                            clock, trace, frames, sink, out newPair);
                        if (newPair) firstLegReached = false;
                        safety.CheckTarget(segment, sample, origin, anchors.PositionOrigin, completedTime, trace);
                        return channel.Exchange(sample, segment, origin, clock, trace,
                            position => anchors.PositionSent(segment, position), safety.InspectFeedback,
                            () => anchors.BeginExchange(segment.Mode));
                    }, sample =>
                    {
                        Segment segment = queue[sample.Segment];
                        if(sample.Event=="skipped_late"){
                            if (channel != null) channel.ResetDispatch();
                            frames.Clear();
                            sample.SentTarget=sample.Measured=sample.MeasurementTime=sample.PhaseCurrentQuery=
                                sample.PhaseCurrentQueryTime=sample.ControlReplyTime=null;
                        }
                        if(noticeSegment!=sample.Segment){notice=null;noticeSegment=sample.Segment;}
                        string result=null;
                        if(adapter!=null && schedule!=null) {
                            if(sample.Checkpoint && sample.Event != "skipped_late") {
                                result=TrialMotion.PositionResult(sample,settings);
                                bool reached=sample.Measured.HasValue&&Math.Abs(sample.Measured.Value-sample.Target)<=settings.ArrivalDegrees;
                                if(sample.Leg==0)firstLegReached=reached;
                                else {checkedPairs++;if(firstLegReached&&reached)reachedPairs++;}
                            } else {
                                result=peakCheck.Record(segment,sample,settings.SpeedTolerance);
                                if(result!=null && result.StartsWith("转速未达峰值",StringComparison.Ordinal))missedPeaks++;
                                if(result!=null && result.StartsWith("峰值无法判定",StringComparison.Ordinal))unknownPeaks++;
                                if(result!=null && result.StartsWith("峰值达标",StringComparison.Ordinal))reachedPeaks++;
                            }
                            if(result!=null)notice=result;
                        }
                        double? actualDispatch = channel == null ? null : channel.DispatchTime;
                        double? commandedAngle = channel == null ? null : channel.CommandedAngle;
                        lastFrames=frames.ToString();
                        sink.Record(sample.Event, cycle, sample, segment, lastFrames, result??"", actualDispatch,
                            anchors.OriginFor(segment), actualDispatch.HasValue ? commandedAngle : null);
                        frames.Clear();
                        if(sample.Event=="skipped_late")skipped++;
                        else if(adapter==null||actualDispatch.HasValue||sample.SentTarget.HasValue)samples++;
                        double segmentStart=schedule==null&&!(infinite&&round>1)?queue.Take(sample.Segment).Sum(w=>w.Duration):0;
                        if(progress!=null)sink.Publish(new RunProgress{Elapsed=clock.Elapsed.TotalSeconds,Round=schedule==null?round:sample.Iteration,Segment=sample.Segment+1,Planned=completedTime+sample.PlannedTime,SegmentTime=schedule==null?Math.Max(0,sample.PlannedTime-segmentStart):sample.LocalTime,SegmentDuration=sample.WindowEnd>0?sample.WindowEnd:segment.ScheduledDuration,Samples=samples,Skipped=skipped,Timeouts=(channel == null ? 0 : channel.ReplyTimeouts),Target=(sample.SentTarget??sample.Target)+sample.PlotOffset,HasSentTarget=sample.SentTarget.HasValue,Measured=sample.Measured+sample.PlotOffset,TrackingError=sample.TrackingError,DispatchTime=actualDispatch,MeasurementTime=sample.MeasurementTime,Notice=notice,Event=sample.Event,MotionState=sample.MotionState,Leg=sample.Leg,
                            Feedback=sample.Feedback, CurrentReplyType=segment.Mode==ControlMode.Current?(type3Current?3:1):segment.Mode==ControlMode.Velocity?(type3Velocity?3:1):0});
                        if (sample.Segment != lastReportedSegment || sample.PlannedTime >= nextReport)
                        {
                            lastReportedSegment = sample.Segment;
                            nextReport = sample.PlannedTime + .25;
                            report(string.Format("第 {0} 轮 · 第 {1}/{2} 段 {3} · {4:0.00} {5}{6}",
                                cycle, sample.Segment + 1, queue.Length, segment.Name, sample.Target, Unit(segment.Mode),
                                (commandedAngle.HasValue ? string.Format(" · 基准 {0:0.00}° / 绝对目标 {1:0.00}°", anchors.OriginFor(segment), commandedAngle) : "")
                                + (sample.Speed.HasValue ? string.Format(" · 反馈 {0:0.00} rpm", sample.Speed.Value) : "")
                                + (sample.Feedback == null ? "" : string.Format(" · 电机 {0:0.0}°C", sample.Feedback.MotorTemperature))
                                + (sample.Feedback == null || !sample.Feedback.DriverTemperature.HasValue ? "" :
                                    string.Format(" / 驱动 {0:0.0}°C", sample.Feedback.DriverTemperature.Value))));
                        }
                    }, adapter != null, settings);
                    completedTime += duration;
                    roundStart = clock.Elapsed.TotalSeconds;
                    if (infinite && round == 1) {
                        duration = queue.Last().Duration;
                        var tail=queue.Last().Copy();
                        if(tail.Shape=="线性斜坡"&&tail.HoldAfterRamp){tail.Offset=tail.At(tail.Duration);tail.Shape="恒值";}
                        plan=WaveRunner.Plan(new[]{tail}).Select(point=>{point.Segment=queue.Length-1;return point;});
                    }
                } while ((repeat || infinite) && !token.IsCancellationRequested);
                token.ThrowIfCancellationRequested();
                }
            }
            catch (OperationCanceledException) { outcome = "手动停止"; }
            catch (Exception error) {
                outcome = "中止 · " + error.Message;
                sink.Record("fault", round,active,active==null?null:queue[active.Segment],frames.Length>0?frames.ToString():lastFrames,error.Message);
            }
            finally
            {
                string stopResult = safety.Stop(channel, schedule != null, trace, frames);
                string execution = outcome.StartsWith("完成", StringComparison.Ordinal)
                    ? (adapter == null ? "完成离线演练" : "完成计划执行") : outcome;
                execution += string.Format(" · {0} {1} 点 · 迟到未下发 {2} 点 · 控制回包超时 {3} 次 · 累计角度超时 {4} 次",
                    adapter == null ? "演练" : "已下发", samples, skipped, (channel == null ? 0 : channel.ReplyTimeouts), (channel == null ? 0 : channel.AngleTimeouts));
                var tracking = new List<string>();
                if (checkedPairs > 0)
                {
                    tracking.Add("按时换向已检查 " + checkedPairs + " 轮，双段角度达标 " + reachedPairs + " 轮" +
                        (reachedPairs < checkedPairs ? "，角度未全部达标" : ""));
                }
                if(reachedPeaks+missedPeaks+unknownPeaks>0)
                    tracking.Add("转速峰值达标 "+reachedPeaks+" 周期，未达峰值 "+missedPeaks+" 周期，无法判定 "+unknownPeaks+" 周期");
                string trackingResult = tracking.Count == 0 ? "无换向角度或周期峰值汇总，逐点误差见报告" : string.Join(" · ",tracking);
                outcome = execution + "｜跟踪：" + trackingResult + "｜收尾：" + stopResult;
                try
                {
                    sink.Record("execution_result", round, null, null, "", execution);
                    sink.Record("tracking_result", round, null, null, "", trackingResult);
                    sink.Record("stop_result", round, null, null, frames.ToString(), stopResult);
                    sink.Record("end", round, null, active == null ? null : queue[active.Segment], "", outcome);
                }
                catch(Exception error) { outcome+=" · 结束记录写入失败："+error.Message; }
            }
            return outcome;
        }
    }
}
