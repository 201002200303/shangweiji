using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace MotorWorkbench
{
    internal enum TrialRepeat { Once, Count, Duration, Forever }

    internal sealed class TrialBlock
    {
        public string Name = "组合";
        public TrialRepeat Repeat;
        public long Count = 1;
        public double Seconds = 3600;
        public bool FinishRound;
        public readonly List<Segment> Steps = new List<Segment>();
        public TrialBlock Copy() {
            var b=new TrialBlock{Name=Name,Repeat=Repeat,Count=Count,Seconds=Seconds,FinishRound=FinishRound};
            b.Steps.AddRange(Steps.Select(s=>s.Copy()));return b;
        }
        public double CycleSeconds { get { return Steps.Sum(s=>s.ScheduledDuration); } }
        public double TotalSeconds { get {
            if(Steps.Count==0)return 0;
            switch(Repeat) {
                case TrialRepeat.Forever:return double.PositiveInfinity;
                case TrialRepeat.Count:return CycleSeconds*Count;
                case TrialRepeat.Duration:return FinishRound?Math.Ceiling(Seconds/CycleSeconds-1e-12)*CycleSeconds:Seconds;
                default:return CycleSeconds;
            }
        } }
    }

    internal sealed class TrialDocument
    {
        public string Name="未命名试验";
        public CoupledSafetyLimits CoupledSafety;
        public readonly List<TrialBlock> Blocks=new List<TrialBlock>();
        public TrialDocument Copy() { var d=new TrialDocument{Name=Name,CoupledSafety=CoupledSafety};d.Blocks.AddRange(Blocks.Select(b=>b.Copy()));return d; }
        public double Duration { get { return Blocks.Sum(b=>b.TotalSeconds); } }

        public TrialSchedule Compile(bool live, bool selectedOnly = false) {
            if(Blocks.Count==0)throw new ArgumentException("请添加一个组合和波形段。");
            var frozen=Copy(); var waves=new List<Segment>();var warnings=new List<string>();
            if(selectedOnly) {
                foreach(var block in frozen.Blocks) {
                    for(int i=1;i<block.Steps.Count;i++)
                        if(block.Steps[i].Included && block.Steps[i].JoinPrevious && !block.Steps[i-1].Included)
                            throw new ArgumentException(block.Steps[i].Name+" 接续未选中的「"+block.Steps[i-1].Name+"」，请补选前段或指定独立起点。");
                    block.Steps.RemoveAll(step=>!step.Included);
                }
                frozen.Blocks.RemoveAll(block=>block.Steps.Count==0);
                if(frozen.Blocks.Count==0)throw new ArgumentException("请至少勾选一个步骤。");
            }
            foreach(var step in frozen.Blocks.SelectMany(block=>block.Steps)) step.Included=true;
            Segment previousBlockEnd=null;
            foreach(var block in frozen.Blocks) {
                if(!Enum.IsDefined(typeof(TrialRepeat),block.Repeat)||block.Count<1||block.Count>1000000000
                    ||!Finite(block.Seconds)||block.Seconds<QueueProgram.TrialMinimumSegment||block.Seconds>QueueProgram.MaxDuration)
                    throw new ArgumentException(block.Name+" 的循环次数或时长无效。");
                if(block.Repeat==TrialRepeat.Forever && block!=frozen.Blocks.Last())throw new ArgumentException("无限组合只能放在最后，否则后面的组合无法执行。");
                if(block.Steps.Count==0)throw new ArgumentException(block.Name+" 还没有波形段。");
                if(block.Repeat==TrialRepeat.Duration && block.Steps.Any(step=>step.Action!=StepAction.Wave || step.CoupledLoad!=null))
                    throw new ArgumentException(block.Name+" 含换向或到速步骤。请选择运行一次、重复指定次数或无限循环，避免按组合时长截断动作。");
                Segment previous=null;
                foreach(var s in block.Steps) {
                    if(s.Infinite)throw new ArgumentException("新试验的每段需有有限时长；请在组合中选择无限循环。");
                    if(!new[]{"恒值","线性斜坡","正弦","三角","正弦弧","脉冲","CSV"}.Contains(s.Shape))throw new ArgumentException("未知波形类型。");
                    if(!Finite(s.Offset)||!Finite(s.Amplitude)||!Finite(s.PhaseDegrees)||!Finite(s.Frequency)
                        ||!Finite(s.Duty)||s.Duty<=0||s.Duty>=1||!Finite(s.CycleFraction)||s.CycleFraction<=0)
                        throw new ArgumentException(s.Name+" 的波形参数无效。");
                    if (s.CoupledLoad != null) s.CoupledLoad.Validate(s, frozen.CoupledSafety);
                    if(s.Times!=null && (s.Values==null||s.Times.Length!=s.Values.Length||s.Times.Length<2
                        ||s.Times[0]!=0||s.Times.Last()<QueueProgram.TrialMinimumSegment||s.Times.Where((t,i)=>!Finite(t)||(i>0&&t<=s.Times[i-1])).Any()
                        ||s.Values.Any(v=>!Finite(v))))throw new ArgumentException(s.Name+" 的控制点无效。");
                    if(s.JoinPrevious) {
                        if(previous==null||previous.Mode!=s.Mode||previous.Action!=StepAction.Wave)throw new ArgumentException(s.Name+" 只能接续同一组合中前一条相同控制量的波形。");
                        if(s.Shape!="线性斜坡"&&s.Shape!="正弦弧"&&s.Shape!="恒值")throw new ArgumentException("接续起点适用于恒值、斜坡和正弦弧。");
                        double end=s.At(s.Duration);s.Offset=previous.At(previous.Duration);
                        if(s.Shape!="恒值")s.Amplitude=end-s.Offset;
                    }
                    QueueProgram.Prepare(new[]{s},false,live, trial: true);
                    var before=previous??previousBlockEnd;
                    if(before!=null && before.Mode!=s.Mode)
                        warnings.Add(s.Name+"：从 "+QueueProgram.ModeNames[(int)before.Mode]+" 切换至 "+QueueProgram.ModeNames[(int)s.Mode]+"；零电流不是刹停，轴仍在运动时接管可能急减速。请在试验中安排合适的过渡。");
                    if(s.UseMotorCurrentLimit && !s.MixedPosition)
                        warnings.Add(s.Name+"：不加本段电流限制，实际报文电流阈值 "+s.EffectiveCurrent.ToString("0.##")+" A。设备自身保护仍有效。");
                    if(before!=null && before.Mode==s.Mode && !before.IsPositionPair && !s.IsPositionPair && Math.Abs(before.At(before.Duration)-s.At(0))>1e-8)
                        warnings.Add(block.Name+" / "+s.Name+"：边界跳变 "+before.At(before.Duration).ToString("0.###")+" → "+s.At(0).ToString("0.###")+" "+QueueProgram.Unit(s.Mode));
                    if(before!=null && before.IsPositionPair && s.Mode==ControlMode.Position && !s.IsPositionPair)
                        warnings.Add(block.Name+" / "+s.Name+"：实机首点接续前一换向段最后下发的位置；边界速度由两段曲线决定。");
                    if(s.Action==StepAction.PositionArrival && s.MotionCurve!="直接给定" && Math.Max(TrialMotion.LegDuration(s,0),TrialMotion.LegDuration(s,1))>=s.ArrivalTimeout)
                        warnings.Add(s.Name+"：给定轨迹耗时已达到超时值，请延长超时或调整速度；到位等待也计入超时。");
                    if(s.MixedPosition)
                        warnings.Add(s.Name+"：力位混控使用驱动器坐标和量程，试验中不会归零。混控报文没有电流阈值字段。");
                    if(s.Action==StepAction.PositionTimed && !s.MixedPosition) {
                        var required=Math.Max(Math.Abs(s.Offset)/s.FirstLegSeconds,Math.Abs(s.Amplitude)/(s.Duration-s.FirstLegSeconds))/6;
                        warnings.Add(string.Format("{0}：按时换向，曲线平均约 {1:0.##} rpm，电流阈值 {2:0.##} A。软件不限制转速，负载或电流仍可能让轴跟不上。",s.Name,required,s.EffectiveCurrent));
                    }
                    if(s.Frequency>0 && 1/s.Frequency/WaveRunner.TrialPeriod(s)<20)
                        warnings.Add(s.Name+" 每周期不足20个给定点；预览平滑不代表实机跟随质量。");
                    waves.Add(s);previous=s;
                }
                previousBlockEnd=previous;
                if(block.Repeat!=TrialRepeat.Once) {
                    var first=block.Steps[0];var last=block.Steps.Last();
                    if(first.Mode==last.Mode&&!first.IsPositionPair&&!last.IsPositionPair&&Math.Abs(first.At(0)-last.At(last.Duration))>1e-8)
                        warnings.Add(block.Name+"：重复边界存在给定跳变。");
                }
            }
            if (live && SettingsStore.Current.TemperatureAction != MonitorAction.关闭 &&
                ((SettingsStore.Current.UseType3CurrentFeedback && waves.Any(s => s.Mode == ControlMode.Current)) ||
                 (SettingsStore.Current.UseType3VelocityFeedback && waves.Any(s => s.Mode == ControlMode.Velocity))))
                warnings.Add("温度监控已开启：本次实机电流/转速段将自动使用含驱动温度的类型 1 回包（忽略类型 3 回包开关）。");
            if(!double.IsPositiveInfinity(frozen.Duration)&&(!Finite(frozen.Duration)||frozen.Duration>QueueProgram.MaxDuration))
                throw new ArgumentException("试验总时长超出支持范围。");
            return new TrialSchedule(frozen,waves.ToArray(),warnings.ToArray());
        }
        public TrialSchedule CompileStream(bool selectedOnly = false)
        {
            // Upgrade legacy one-shot reversal steps on a copy. USB-CAN and saved v1–v6 recipes retain their original curve.
            var stream = Copy();
            foreach (var step in stream.Blocks.SelectMany(block => block.Steps))
            {
                SmoothLegacyReversal(step);
            }
            return stream.Compile(false, selectedOnly);
        }

        internal static void SmoothLegacyReversal(Segment step)
        {
                if (!step.IsPositionPair || step.MotionCurve != "直接给定") return;
                step.MotionCurve = "平滑正弦";
                if (step.Action == StepAction.PositionArrival)
                {
                    // Half-cosine peak velocity is 1.57 times the mean.
                    double factor = Math.PI / (12 * step.SpeedLimitRpm);
                    step.FirstLegSeconds = Math.Max(.1, Math.Abs(step.Offset) * factor);
                    step.Duration = step.FirstLegSeconds + Math.Max(.1, Math.Abs(step.Amplitude) * factor);
                }
        }

        internal static bool Finite(double v) { return !double.IsNaN(v)&&!double.IsInfinity(v); }

        public void Save(string path) {
            Compile(false);
            Write(path, ToXml());
        }
        internal XElement ToXml() {
            bool newFormat=Blocks.SelectMany(b=>b.Steps).Any(s=>!s.Included||s.Action!=StepAction.Wave);
            bool extended=Blocks.SelectMany(b=>b.Steps).Any(s=>s.HasExtendedOptions);
            bool segmentCycles=Blocks.SelectMany(b=>b.Steps).Any(s=>s.PositionCycles>1);
            bool mixed=Blocks.SelectMany(b=>b.Steps).Any(s=>s.MixedPosition);
            bool stream = Blocks.SelectMany(b => b.Steps).Any(s => s.Rest || s.BrakeTorque != 0 || s.SpeedLimitRpm != 60);
            bool coupled = CoupledSafety != null || Blocks.SelectMany(b => b.Steps).Any(s => s.CoupledLoad != null);
            return new XElement("MotorWorkbenchTrial",new XAttribute("version",stream?7:coupled?6:mixed?5:segmentCycles?4:extended?3:newFormat?2:1),new XAttribute("waveVersion",4),new XAttribute("name",Name),
                CoupledSafety == null ? null : CoupledSafety.ToXml(),
                Blocks.Select(b=>new XElement("group",new XAttribute("name",b.Name),new XAttribute("repeat",b.Repeat),
                    new XAttribute("count",b.Count),new XAttribute("seconds",b.Seconds),new XAttribute("finishRound",b.FinishRound),b.Steps.Select(QueueProgram.WriteSegment))));
        }
        internal static void Write(string path,XElement root) {
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try { root.Save(temp);if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path); }
            finally { if(File.Exists(temp))File.Delete(temp); }
        }
        internal static XElement ReadXml(string path) {
            using(var reader=XmlReader.Create(path,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=32000000}))return XElement.Load(reader);
        }
        public static TrialDocument Load(string path) {
            return FromXml(ReadXml(path),path,true);
        }
        internal static TrialDocument FromXml(XElement root,string path,bool validate) {
            var d=new TrialDocument{Name=(string)root.Attribute("name")??Path.GetFileNameWithoutExtension(path)};
            if(root.Name=="MotorWorkbenchQueue") {
                bool repeat;var old=QueueProgram.Load(path,out repeat);
                var prefix=new TrialBlock{Name="导入旧队列",Repeat=repeat?TrialRepeat.Forever:TrialRepeat.Once};
                foreach(var wave in old) {
                    if(!wave.Infinite) {prefix.Steps.Add(wave);continue;}
                    prefix.Repeat=TrialRepeat.Once;if(prefix.Steps.Count>0)d.Blocks.Add(prefix);
                    var tail=new TrialBlock{Name="旧末段无限",Repeat=TrialRepeat.Forever};wave.Infinite=false;
                    if(wave.Shape=="线性斜坡"&&wave.HoldAfterRamp) {
                        var ramp=new TrialBlock{Name="到达终点"};ramp.Steps.Add(wave.Copy());d.Blocks.Add(ramp);
                        wave.Offset=wave.At(wave.Duration);wave.Amplitude=0;wave.Shape="恒值";
                    }
                    tail.Steps.Add(wave);d.Blocks.Add(tail);prefix=null;
                }
                if(prefix!=null)d.Blocks.Add(prefix);
            } else {
                int? version = (int?)root.Attribute("version");
                if(root.Name!="MotorWorkbenchTrial"||!new int?[]{1,2,3,4,5,6,7}.Contains(version)||(int?)root.Attribute("waveVersion")!=4)
                    throw new FormatException("不支持的试验文件版本。");
                var limits = root.Elements("coupledSafety").Take(2).ToArray();
                if (limits.Length > 1 || (limits.Length == 1 && version < 6))
                    throw new FormatException("协同安全限值只能在 v6 试验中配置一次。");
                if (limits.Length == 1) d.CoupledSafety = CoupledSafetyLimits.FromXml(limits[0]);
                foreach(var node in root.Elements("group")) {
                    TrialRepeat policy;if(!Enum.TryParse((string)node.Attribute("repeat"),out policy))throw new FormatException("循环方式无效。");
                    var b=new TrialBlock{Name=(string)node.Attribute("name")??"组合",Repeat=policy,Count=(long)node.Attribute("count"),Seconds=(double)node.Attribute("seconds"),FinishRound=(bool)node.Attribute("finishRound")};
                    b.Steps.AddRange(node.Elements("wave").Select(wave=>QueueProgram.ReadSegment(wave,true,version>=6,version>=7)));d.Blocks.Add(b);
                }
            }
            if(validate)d.Compile(false);return d;
        }

        public static TrialDocument Example() {
            var d=new TrialDocument{Name="分段曲线示例"};var b=new TrialBlock{Name="自定义五段"};d.Blocks.Add(b);
            b.Steps.Add(new Segment{Name="平台 1",Mode=ControlMode.Current,Shape="恒值",Offset=1,Duration=1});
            b.Steps.Add(new Segment{Name="平台 2",Mode=ControlMode.Current,Shape="恒值",Offset=2,Duration=3});
            b.Steps.Add(new Segment{Name="零电流",Mode=ControlMode.Current,Shape="恒值",Offset=0,Duration=1});
            b.Steps.Add(new Segment{Name="四分之一正弦弧",Mode=ControlMode.Current,Shape="正弦弧",Offset=3,Amplitude=1,Duration=1});
            b.Steps.Add(new Segment{Name="斜坡回零",Mode=ControlMode.Current,Shape="线性斜坡",Offset=3,Amplitude=-3,Duration=2});return d;
        }
    }

    internal sealed class TrialSchedule
    {
        public readonly TrialDocument Document;
        public readonly Segment[] Waves;
        public readonly string[] Warnings;
        public double Duration {get{return Document.Duration;}}
        public bool WaitsForFeedback {get{return Waves.Any(w=>w.WaitsForFeedback || w.CoupledLoad!=null);}}
        public TrialSchedule(TrialDocument d,Segment[] waves,string[] warnings){Document=d;Waves=waves;Warnings=warnings;}

        // Stream the program. Repetition does not allocate more segments or samples.
        // A boundary belongs to the new segment; the finite trial's terminal value is sent once.
        public IEnumerable<RunSample> Plan(bool simulate=false, int commandPeriodMs=0) {
            RunSample previous = null;
            if (commandPeriodMs < 0 || commandPeriodMs > 1000) throw new ArgumentOutOfRangeException("commandPeriodMs");
            foreach (var point in Points(simulate, commandPeriodMs / 1000.0))
            {
                if (previous != null) point.PlannedSeparation = point.PlannedTime - previous.PlannedTime;
                previous = point;
                yield return point;
            }
        }

        private IEnumerable<RunSample> Points(bool simulate, double commandPeriod) {
            var settings=SettingsStore.Current.Copy();
            double start=0;int baseIndex=0;RunSample last=null;
            foreach(var b in Document.Blocks) {
                double blockEnd=b.Repeat==TrialRepeat.Duration?start+b.TotalSeconds:double.PositiveInfinity;
                long rounds=b.Repeat==TrialRepeat.Count?b.Count:b.Repeat==TrialRepeat.Once?1:long.MaxValue;
                long iteration=0;
                while(iteration<rounds && start<blockEnd-1e-9) {
                    iteration++;
                    for(int i=0;i<b.Steps.Count&&start<blockEnd-1e-9;i++) {
                        var w=b.Steps[i];double end=Math.Min(start+w.ScheduledDuration,blockEnd);
                        if(commandPeriod>0 && w.CoupledLoad!=null) {
                            foreach(var point in TrialMotion.Coupled(w, start, baseIndex+i, iteration, b.Name, settings, Document.CoupledSafety, commandPeriod)) {
                                last=point; yield return point;
                            }
                            start=last.PlannedTime+commandPeriod;last=null;continue;
                        }
                        if(w.Action!=StepAction.Wave) {
                            double segmentStart = start;
                            for (int cycle = 1; cycle <= w.PositionCycles; cycle++)
                            {
                                bool continuous = w.Action == StepAction.PositionTimed && !w.MixedPosition && cycle > 1;
                                foreach (var point in TrialMotion.Plan(w, start, baseIndex+i, iteration, b.Name, settings, simulate, continuous, commandPeriod))
                                {
                                    point.LocalTime = point.PlannedTime - segmentStart;
                                    point.PositionCycle = cycle;
                                    point.PlotOffset = (cycle - 1) * (w.Offset + w.Amplitude);
                                    point.WindowEnd = w.ScheduledDuration;
                                    if (w.PositionCycles > 1)
                                        point.MotionState = "第 " + cycle + " / " + w.PositionCycles + " 周期 · " + point.MotionState;
                                    last = point;
                                    yield return point;
                                }
                                start = last.PlannedTime + (w.WaitsForFeedback ? last.PeriodSeconds : 0);
                            }
                            last=null;
                            continue;
                        }
                        double period = commandPeriod > 0 ? commandPeriod : WaveRunner.TrialPeriod(w);
                        for(long tick=0;start+tick*period<end-1e-9;tick++) {
                            double local=tick*period;
                            last=new RunSample{Segment=baseIndex+i,PlannedTime=start+local,PeriodSeconds=period,Target=Quantize(w,w.RepeatedValueAt(local)),LocalTime=local,WindowEnd=end-start,Iteration=iteration,GroupName=b.Name};
                            yield return last;
                        }
                        last=new RunSample{Segment=baseIndex+i,PlannedTime=end,PeriodSeconds=period,Target=Quantize(w,w.RepeatedValueAt(end-start)),LocalTime=end-start,WindowEnd=end-start,Iteration=iteration,GroupName=b.Name};
                        start=end;
                    }
                    // Infinite while remains cancellable through WaveRunner.Play's token checks.
                }
                baseIndex+=b.Steps.Count;
            }
            if(last!=null){last.Event="terminal";yield return last;}
        }
        static double Quantize(Segment w,double v) {return w.Mode==ControlMode.Current||w.Mode==ControlMode.Torque?Math.Round(v,2,MidpointRounding.AwayFromZero):v;}
    }
}
