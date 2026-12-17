using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MotorWorkbench
{
    internal enum TrialRepeatPolicy { Once, Count, Duration, Infinite }
    internal enum TrialBrakeMode { Off, ClosedTorque, DirectVoltage, AutoLoad }
    internal enum TrialWaveShape { Constant, Ramp, QuarterSine, Sine, Triangle, Pulse }

    internal sealed class TrialAutoLoadPlan
    {
        public readonly double TargetNm, SpeedRpm, CurrentA, TimeoutS,SpeedTolerancePct;
        public readonly double MinRpm,MinimumS,ToleranceNm;
        public readonly int StableMs,AverageMs,MaxGapMs;

        internal double EffectiveCurrent(BoardV2Params settings)
        {
            return Math.Min(CurrentA, settings.MotorLimitMilliA / 1000.0);
        }

        // Timeout governs acquisition only. A stored voltage belongs to its search conditions.
        internal bool CanReuse(TrialAutoLoadPlan previous, BoardV2Params settings)
        {
            return previous != null && TargetNm == previous.TargetNm && SpeedRpm == previous.SpeedRpm &&
                SpeedTolerancePct==previous.SpeedTolerancePct && StableMs==previous.StableMs &&
                AverageMs==previous.AverageMs && MaxGapMs==previous.MaxGapMs && MinRpm==previous.MinRpm &&
                MinimumS==previous.MinimumS && ToleranceNm==previous.ToleranceNm && EffectiveCurrent(settings) == previous.EffectiveCurrent(settings);
        }

        public TrialAutoLoadPlan(double targetNm, double speedRpm, double currentA, double timeoutS,double tolerance=0,Dictionary<string,object> options=null)
        {
            TargetNm = targetNm;
            SpeedRpm = speedRpm;
            CurrentA = currentA;
            TimeoutS = timeoutS; SpeedTolerancePct=tolerance;
            StableMs=Option.Count(options,"lockStableMs",500);
            AverageMs=Option.Count(options,"lockAverageMs",150);
            MaxGapMs=Option.Count(options,"lockMaxGapMs",100);
            MinRpm=Option.Read(options,"lockMinRpm");
            MinimumS=Option.Read(options,"lockMinimumS",.8);
            ToleranceNm=Math.Max(Option.Read(options,"lockToleranceNm",.03),targetNm*Option.Read(options,"lockTolerancePct",3)/100);
        }
    }

    internal sealed class TrialSineStallPlan
    {
        public readonly double PeakNm, PeriodS, MaxCurrentA, RampAps;
        public readonly ushort LockMv;

        public readonly StallLimits Limits;
        public readonly double PreLockS,HoldConfirmS;
        public double SeekTripNm {get{return Limits.tripNm;}}
        internal double RampScale { get { return Math.Max(.5, Math.Min(4, RampAps / 1.5)); } }

        internal void CheckPreparationTorque(double torque)
        {
            if (SeekTripNm>0 && Math.Abs(torque)>=SeekTripNm)
                throw new InvalidOperationException("正弦堵转准备阶段实测扭矩 "+torque+" N·m 超过 "+SeekTripNm+" N·m");
        }

        internal double EffectiveCurrent(BoardV2Params settings)
        {
            return Math.Min(MaxCurrentA, settings.MotorLimitMilliA / 1000.0);
        }

        // The period controls playback, not the measured torque/angle relationship.
        internal bool CanReuse(TrialSineStallPlan previous, BoardV2Params settings)
        {
            return previous != null && PeakNm == previous.PeakNm && LockMv == previous.LockMv &&
                EffectiveCurrent(settings) == previous.EffectiveCurrent(settings) && RampScale == previous.RampScale;
        }

        public TrialSineStallPlan(double peakNm, double periodS, ushort lockMv, double maxCurrentA, double rampAps, StallLimits limits=null, double preLockS=.6, double holdConfirmS=.25)
        {
            Limits=limits??new StallLimits(); PreLockS=preLockS; HoldConfirmS=holdConfirmS;
            PeakNm = peakNm;
            PeriodS = periodS;
            LockMv = lockMv;
            MaxCurrentA = maxCurrentA;
            RampAps = rampAps;
        }
    }

    internal struct TrialWaveform
    {
        readonly TrialWaveShape shape;
        readonly double start, end, amplitude, frequencyHz, duty;
        public readonly double Min, Max;

        public TrialWaveform(TrialWaveShape shape, double start, double end, double amplitude, double frequencyHz, double duty)
        {
            this.shape = shape;
            this.start = start;
            this.end = end;
            this.amplitude = amplitude;
            this.frequencyHz = frequencyHz;
            this.duty = duty;
            switch (shape)
            {
                case TrialWaveShape.Pulse:
                    Min=duty==0?start:duty==1?end:Math.Min(start,end);
                    Max=duty==0?start:duty==1?end:Math.Max(start,end);
                    break;
                case TrialWaveShape.Constant:
                    Min = Max = start;
                    break;
                case TrialWaveShape.Sine:
                case TrialWaveShape.Triangle:
                    Min = start - Math.Abs(amplitude);
                    Max = start + Math.Abs(amplitude);
                    break;
                default:
                    Min = Math.Min(start, end);
                    Max = Math.Max(start, end);
                    break;
            }
        }

        public double At(double timeS, double durationS)
        {
            switch (shape)
            {
                case TrialWaveShape.Ramp:
                case TrialWaveShape.QuarterSine:
                    double position = Math.Max(0, Math.Min(1, timeS / durationS));
                    if (shape == TrialWaveShape.QuarterSine)
                        position = Math.Sin(position * Math.PI / 2);
                    return start * (1 - position) + end * position;
                case TrialWaveShape.Sine:
                    return start + amplitude * Math.Sin(2.0 * Math.PI * Phase(timeS));
                case TrialWaveShape.Triangle:
                    double cycle = Phase(timeS);
                    double triangle = cycle < .25 ? 4 * cycle : cycle < .75 ? 2 - 4 * cycle : 4 * cycle - 4;
                    return start + amplitude * triangle;
                case TrialWaveShape.Pulse:
                    return Phase(timeS) < duty ? end : start;
                default:
                    return start;
            }
        }

        double Phase(double timeS)
        {
            double cycles = timeS * frequencyHz;
            return cycles - Math.Floor(cycles);
        }

        public double PeriodicFrequencyHz
        {
            get
            {
                return (shape == TrialWaveShape.Sine || shape == TrialWaveShape.Triangle || shape == TrialWaveShape.Pulse)
                    ? Math.Max(0, frequencyHz)
                    : 0;
            }
        }
    }

    internal struct TrialSetpoint
    {
        public readonly H723Setpoint Command;
        public readonly double MotorValue, TargetTorqueNm;

        public TrialSetpoint(H723Setpoint command, double motorValue, double targetTorqueNm)
        {
            Command = command;
            MotorValue = motorValue;
            TargetTorqueNm = targetTorqueNm;
        }
    }

    internal sealed class TrialStepPlan
    {
        public readonly string Name;
        public readonly double DurationS;
        public readonly H723Mode MotorMode;
        public readonly TrialBrakeMode BrakeMode;
        public readonly TrialAutoLoadPlan AutoLoad;
        public readonly TrialSineStallPlan SineStall;
        readonly TrialWaveform motor, brake;
        readonly double currentA, speedLimitRpm, kp, kd;
        readonly ushort stallMv;
        internal CurrentStallPlan Servo {get;private set;}
        public readonly StallLimits Limits;
        public readonly double MaxCurrentA,ResolutionNm;
        public readonly VoltageConfirmation Confirmation;

        public TrialStepPlan(string name, double durationS, H723Mode mode, TrialWaveform motor, double currentA = 0,
            double speedLimitRpm = 0, double kp = 0, double kd = 0, ushort stallMv = 0,
            TrialBrakeMode brakeMode = TrialBrakeMode.Off, TrialWaveform brake = default(TrialWaveform),
            TrialAutoLoadPlan autoLoad = null, TrialSineStallPlan sineStall = null,CurrentStallPlan servo=null,
            StallLimits limits=null,double resolutionNm=0,VoltageConfirmation confirmation=null)
        {
            Name = name;
            DurationS = durationS;
            MotorMode = mode;
            BrakeMode = brakeMode;
            AutoLoad = autoLoad;
            SineStall = sineStall;
            Servo=servo;
            Limits=limits;
            MaxCurrentA=currentA;
            ResolutionNm=resolutionNm;
            Confirmation=confirmation;
            this.motor = motor;
            this.brake = brake;
            this.currentA = currentA;
            this.speedLimitRpm = speedLimitRpm;
            this.kp = kp;
            this.kd = kd;
            this.stallMv = stallMv;
        }

        public TrialSetpoint Evaluate(double stepElapsedS, double actualDurationS, ushort lockedMv)
        {
            if (SineStall != null)
            {
                // Position is derived from the measured flanks during playback.
                var cmd=new H723Setpoint{Mode=H723Mode.Position,CurrentA=currentA,BrakeDirect=true,BrakeDirectMv=stallMv};
                return new TrialSetpoint(cmd,0,motor.At(stepElapsedS,actualDurationS));
            }
            if (MotorMode == H723Mode.Rest)
                return new TrialSetpoint(new H723Setpoint { Mode = H723Mode.Rest }, 0, 0);

            double motorValue = motor.At(stepElapsedS, actualDurationS);
            var command = new H723Setpoint { Mode = MotorMode };
            switch (MotorMode)
            {
                case H723Mode.StallTorque:
                    command.CurrentA = currentA;
                    command.FeedTorqueNm = motorValue;
                    command.BrakeDirect = true;
                    command.BrakeDirectMv = stallMv;
                    return new TrialSetpoint(command, motorValue, motorValue);
                case H723Mode.Position:
                    command.AngleDegrees = motorValue;
                    command.SpeedLimitRpm = speedLimitRpm;
                    command.CurrentA = currentA;
                    break;
                case H723Mode.Current:
                    command.CurrentA = motorValue;
                    break;
                case H723Mode.Torque:
                    command.FeedTorqueNm = motorValue;
                    break;
                case H723Mode.Mit:
                    command.AngleDegrees = motorValue;
                    command.Kp = kp;
                    command.Kd = kd;
                    break;
                case H723Mode.Speed:
                    command.SpeedRpm = motorValue;
                    command.CurrentA = currentA;
                    break;
            }

            switch (BrakeMode)
            {
                case TrialBrakeMode.AutoLoad:
                    command.BrakeDirect = true;
                    command.BrakeDirectMv = lockedMv;
                    return new TrialSetpoint(command, motorValue, AutoLoad.TargetNm);
                case TrialBrakeMode.DirectVoltage:
                    command.BrakeDirect = true;
                    command.BrakeDirectMv = TrialPlanCompiler.DacMilliV(brake.At(stepElapsedS, actualDurationS));
                    break;
                case TrialBrakeMode.ClosedTorque:
                    command.BrakeNm = Math.Max(0, brake.At(stepElapsedS, actualDurationS));
                    return new TrialSetpoint(command, motorValue, command.BrakeNm);
            }
            return new TrialSetpoint(command, motorValue, 0);
        }

        internal int PreviewDivisions(double duration)
        {
            int baseDiv = Math.Max(16, Math.Min(160, (int)Math.Round(Math.Min(duration, 10) * 20)));
            double freq = Math.Max(motor.PeriodicFrequencyHz, brake.PeriodicFrequencyHz);
            if (SineStall != null && SineStall.PeriodS > 0)
                freq = Math.Max(freq, 1.0 / SineStall.PeriodS);
            if (freq <= 0) return baseDiv;
            int periodicDiv = (int)Math.Ceiling(duration * freq * 24.0);
            return Math.Max(baseDiv, Math.Min(6000, periodicDiv));
        }

        internal object Describe()
        {
            return new {motor=(Servo==null?MotorMode:H723Mode.Current).ToString(),brake=BrakeMode.ToString(),currentA,speedLimitRpm,kp,kd,
                stallMv,seek=AutoLoad,sine=SineStall,servo=Servo,limits=Limits,resolutionNm=ResolutionNm,
                confirmation=Confirmation,minimum=motor.Min,maximum=motor.Max};
        }
        internal void Review(LimitReview review, string group, H723Connection board, BoardV2Params settings,SessionEnvelope envelope=null)
        {
            string label = group + " / " + Name + " · " + MotorMode;
            if (Servo!=null)
            {
                label=group+" / "+Name+" · 轴端电流闭环";
                review.details.Add(label+" · K_eff="+Servo.kt+" N·m/A，摩擦电流 "+Servo.frictionA+" A，"+Servo.sensitivity+"，斜率 "+Servo.slewAps+" A/s。");
            }
            if(Limits!=null) review.details.Add(label+" · 生效策略 "+(Servo!=null?"电流主导":SineStall!=null?"正弦位置寻峰":"位置级联")+" · 电流扭矩分辨率 "+(ResolutionNm>0?ResolutionNm+" N·m":"未知")+
                "，可选中止值（0 关闭） "+Limits.slipRpm+" rpm / "+Limits.slipDeg+"° / "+Limits.tripNm+" N·m / 电流比例 "+Limits.stopCurrentRatio);
            if (!board.Supports(Servo==null?MotorMode:H723Mode.Current))
                review.errors.Add(label + " · 板卡握手未声明该模式，请核对固件。");
            if(Confirmation!=null && AutoLoad==null && !board.Supports(H723Mode.Current))
                review.errors.Add(label+" · 固定电压预备阶段需要板卡支持零电流指令。");
            if (AutoLoad != null && (!board.Supports(H723Mode.Speed) || settings.MotorLimitMilliA < 100))
                review.errors.Add(label + " · 自动定载需要速度模式及至少 0.1 A 寻压限流。");
            double peakCurrent = SineStall != null
                ? SineStall.MaxCurrentA
                : (MotorMode == H723Mode.Current
                    ? Math.Max(Math.Abs(motor.Min), Math.Abs(motor.Max))
                    : currentA);
            if (MotorMode==H723Mode.StallTorque && Servo==null)
                review.details.Add(label+" · 随包 H723 源码的普通堵转使用位置闭环，编码上限 409.5 A。角度指令变化率 ±26°/s，领先量 1.5° 或 1.8°，误差死区取 0.03 N·m、传感器分辨率的 60% 和目标绝对值的 0.2% 中最大值。");
            if(MotorMode==H723Mode.Position && SineStall==null)
                review.details.Add(label+" · 每段入口相对角度，帧内期望速度 "+speedLimitRpm+" rpm，不是实轴超速保护。");
            if(MotorMode==H723Mode.Mit)review.details.Add(label+" · Kp "+kp+"，Kd "+kd+"，无相电流字段。");
            if(BrakeMode==TrialBrakeMode.ClosedTorque && brake.Min<0)
                review.details.Add(label+" · 单向制动，负目标按 0 执行。");
            if (AutoLoad != null)
            {
                peakCurrent = Math.Max(peakCurrent, AutoLoad.CurrentA);
                if(AutoLoad.SpeedTolerancePct>0) review.details.Add(label+" · 闭环寻压还需转速进入 "+AutoLoad.SpeedRpm+" rpm ±"+AutoLoad.SpeedTolerancePct+"% 。");
                review.details.Add(label+" · 寻压超时 "+AutoLoad.TimeoutS+" s，最低转速 "+AutoLoad.MinRpm+" rpm，判稳 "+
                    AutoLoad.StableMs+" ms，平均电压窗口 "+AutoLoad.AverageMs+" ms，容差 "+AutoLoad.ToleranceNm+" N·m。0 表示关闭对应判据。");
                review.details.Add(label + " · 同组合连续段仅在定载目标、寻压转速、稳速容差、寻压限流一致时复用锁压。只改超时不重寻。以更新的扭矩样本判稳，扭矩有效期 " +
                    AutoLoadController.MaxTorqueAge(settings) + " ms，转速有效期 200 ms，间断重置窗口 "+AutoLoad.MaxGapMs+" ms。");
            }
            if (H723Setpoint.Milli(peakCurrent) > settings.MotorLimitMilliA)
                review.errors.Add(string.Format("{0} · 请求电流或限流 {1} A，超过板卡当前相电流上限 {2} A。请调整段参数或在设备与安全核对板卡设置。",label,peakCurrent,settings.MotorLimitMilliA/1000.0));
            if (SineStall != null)
            {
                review.details.Add(label+" · 位置寻峰随局部刚度调速，准备与运行共用本段可选中止值。");
                review.details.Add(label + " · 同组合连续段仅在峰值、抱闸电压、有效限流、有效寻峰倍率一致时复用辨识曲线。只改周期不重寻。辨识要求本次运行更新的扭矩和实测角度，年龄均不超过 250 ms。寻峰缺测时保持给定位置等待反馈，不认峰。");
                review.details.Add(label + (SineStall.LockMv == 0 ? " · 当前抱闸为 0 V，未施加制动电压。" : " · ") +
                    "制动力不足且未触发中止条件时，按次数运行可能持续寻峰，可手动停止或显式设置组合或全局时长。");
            }
            double? voltage = SineStall != null || MotorMode == H723Mode.StallTorque ? (double?)stallMv/1000.0 :
                BrakeMode == TrialBrakeMode.DirectVoltage ? (double?)Math.Max(0,brake.Max) : null;
            if(envelope!=null)
            {
                double torque=SineStall!=null ? SineStall.PeakNm :
                    MotorMode==H723Mode.Torque || MotorMode==H723Mode.StallTorque ? Math.Max(Math.Abs(motor.Min),Math.Abs(motor.Max)) : 0;
                if(AutoLoad!=null) torque=Math.Max(torque,AutoLoad.TargetNm);
                if(BrakeMode==TrialBrakeMode.ClosedTorque) torque=Math.Max(torque,brake.Max);
                // Board-controlled voltage/current cannot be capped by an individual stream command.
                double volts=voltage??(BrakeMode==TrialBrakeMode.ClosedTorque || AutoLoad!=null ? LimitReview.VoltageLimit(settings)/1000.0:0);
                if(MotorMode==H723Mode.Torque || MotorMode==H723Mode.Mit) peakCurrent=settings.MotorLimitMilliA/1000.0;
                envelope.Review(review,torque,peakCurrent,volts,settings);
            }
            if (voltage.HasValue && H723Setpoint.Milli(voltage.Value) > LimitReview.VoltageLimit(settings))
                review.errors.Add(label + " · 请求 OUT1 " + voltage + " V，超过板卡有效上限 " + LimitReview.VoltageLimit(settings)/1000.0 + " V。请核对电压、量程和设备与安全页的限制。");
            if (BrakeMode == TrialBrakeMode.DirectVoltage && SineStall == null && brake.Min < 0)
                review.details.Add(label + " · 电压波形最低 " + brake.Min + " V，OUT1 单极输出，负半波按 0 V 执行。");
            review.details.Add(label + " · " + DurationS + " s · " + (peakCurrent > 0 ? "电流峰值或限流 " + peakCurrent + " A" : "无独立相电流设定") +
                (voltage.HasValue ? " · OUT1 最高 " + voltage + " V" : " · 负载 " + BrakeMode));
        }
    }

    internal sealed class TrialGroupPlan
    {
        internal const double MinimumRemainingS = .005;
        public readonly string Id, Name;
        public readonly TrialRepeatPolicy RepeatPolicy;
        public readonly int RepeatCount;
        public readonly double RepeatDurationS;
        public readonly TrialStepPlan[] Steps;

        public TrialGroupPlan(string name, TrialRepeatPolicy repeatPolicy, int repeatCount, double repeatDurationS, TrialStepPlan[] steps, string id = "")
        {
            Id = id ?? "";
            Name = name;
            RepeatPolicy = repeatPolicy;
            RepeatCount = repeatCount;
            RepeatDurationS = repeatDurationS;
            Steps = steps;
        }

        public double OneCycleS { get { return Steps.Sum(step => step.DurationS); } }
        public double PreviewCycleS
        {
            get
            {
                return RepeatPolicy == TrialRepeatPolicy.Duration ? Math.Min(OneCycleS, RepeatDurationS) : OneCycleS;
            }
        }

        public bool HasRound(int round, double elapsedS)
        {
            switch (RepeatPolicy)
            {
                case TrialRepeatPolicy.Once: return round == 1;
                case TrialRepeatPolicy.Count: return round <= RepeatCount;
                case TrialRepeatPolicy.Duration: return RemainingDurationS(elapsedS) > MinimumRemainingS;
                case TrialRepeatPolicy.Infinite: return true;
                default: throw new InvalidOperationException("无效的编译后重复策略。");
            }
        }

        public double RemainingDurationS(double elapsedS)
        {
            return RepeatPolicy == TrialRepeatPolicy.Duration ? RepeatDurationS - elapsedS : double.PositiveInfinity;
        }

        public double StepDuration(TrialStepPlan step, double elapsedS)
        {
            if (RepeatPolicy != TrialRepeatPolicy.Duration) return step.DurationS;
            double remaining = RemainingDurationS(elapsedS);
            return remaining <= MinimumRemainingS ? 0 : Math.Min(step.DurationS, remaining);
        }

        public double PlannedDurationS
        {
            get
            {
                if (RepeatPolicy == TrialRepeatPolicy.Duration) return RepeatDurationS;
                if (RepeatPolicy == TrialRepeatPolicy.Infinite) return -1;
                return Steps.Sum(step => step.DurationS) * RepeatCount;
            }
        }
    }

    internal sealed class TrialPlanPreview
    {
        public double[] time;
        public double?[] motor, brakeNm, brakeV;
        public double totalS, cycleTotalS;
        public int activeStepCount;
        public bool hasInfinite, hasAutoLoad;
        public string focusGroupName;
        public object[] groupSummaries,execution;
    }

    internal sealed class CompiledTrialPlan
    {
        public readonly TrialGroupPlan[] Groups;
        public readonly TrialRepeatPolicy GlobalRepeatPolicy;
        public readonly int GlobalRepeatCount;
        public readonly double GlobalRepeatDurationS;
        public readonly double CycleTotalS, TotalS;
        public readonly bool PreviewOnly, HasAutoLoad;

        public CompiledTrialPlan(TrialGroupPlan[] groups, bool previewOnly,
            TrialRepeatPolicy globalPolicy = TrialRepeatPolicy.Once, int globalCount = 1, double globalDurationS = 0)
        {
            Groups = groups;
            PreviewOnly = previewOnly;
            GlobalRepeatPolicy = globalPolicy;
            GlobalRepeatCount = globalCount;
            GlobalRepeatDurationS = globalDurationS;
            HasAutoLoad = groups.Any(group => group.Steps.Any(step => step.AutoLoad != null));
            CycleTotalS = groups.Any(group => group.RepeatPolicy == TrialRepeatPolicy.Infinite)
                ? -1
                : groups.Sum(group => group.PlannedDurationS);
            switch (globalPolicy)
            {
                case TrialRepeatPolicy.Once:
                    TotalS = CycleTotalS;
                    break;
                case TrialRepeatPolicy.Count:
                    TotalS = CycleTotalS < 0 ? -1 : CycleTotalS * globalCount;
                    break;
                case TrialRepeatPolicy.Duration:
                    TotalS = globalDurationS;
                    break;
                default:
                    TotalS = -1;
                    break;
            }
            if (double.IsInfinity(TotalS))
                throw new ArgumentException("试验计划总时长超出范围。");
        }

        public bool HasGlobalRound(int globalRound, double totalElapsedS)
        {
            switch (GlobalRepeatPolicy)
            {
                case TrialRepeatPolicy.Once: return globalRound == 1;
                case TrialRepeatPolicy.Count: return globalRound <= GlobalRepeatCount;
                case TrialRepeatPolicy.Duration: return RemainingGlobalS(totalElapsedS) > TrialGroupPlan.MinimumRemainingS;
                case TrialRepeatPolicy.Infinite: return true;
                default: throw new InvalidOperationException("无效的全局重复策略。");
            }
        }

        public double RemainingGlobalS(double totalElapsedS)
        {
            return GlobalRepeatPolicy == TrialRepeatPolicy.Duration ? GlobalRepeatDurationS - totalElapsedS : double.PositiveInfinity;
        }

        public void ValidateBoard(H723Connection board, BoardV2Params settings)
        {
            LimitReview.Inspect(this, board, settings).Require();
        }

        public TrialPlanPreview BuildPreview(string focusGroupId = null)
        {
            var time = new List<double>();
            var motor = new List<double?>();
            var torque = new List<double?>();
            var voltage = new List<double?>();
            double displayElapsed = 0;

            TrialGroupPlan focused = string.IsNullOrEmpty(focusGroupId)
                ? null
                : Groups.FirstOrDefault(g => string.Equals(g.Id, focusGroupId, StringComparison.Ordinal));
            var targetGroups = focused != null ? new[] { focused } : Groups;

            foreach (var group in targetGroups)
            {
                double groupElapsed = 0;
                // Always render one clean, full cycle per group (truncated if group RepeatPolicy is Duration < OneCycleS).
                foreach (var step in group.Steps)
                {
                    double duration = group.StepDuration(step, groupElapsed);
                    if (duration <= TrialGroupPlan.MinimumRemainingS) break;

                    int divisions = step.PreviewDivisions(duration);
                    for (int i = 0; i <= divisions; i++)
                    {
                        double offset = duration * (i / (double)divisions);
                        var point = step.Evaluate(offset, duration, 0);
                        bool stall = point.Command.Mode == H723Mode.StallTorque || step.SineStall != null;
                        time.Add(displayElapsed + offset);
                        motor.Add(stall ? 0 : point.MotorValue);
                        torque.Add(point.Command.BrakeDirect && !stall && step.AutoLoad == null
                            ? (double?)null
                            : point.TargetTorqueNm);
                        voltage.Add(step.AutoLoad != null || step.BrakeMode == TrialBrakeMode.ClosedTorque
                            ? (double?)null
                            : point.Command.BrakeDirectMv / 1000.0);
                    }
                    displayElapsed += duration;
                    groupElapsed += duration;
                }
            }

            var summaries = Groups.Select(g => (object)new
            {
                id = g.Id,
                name = g.Name,
                oneCycleS = Math.Round(g.OneCycleS, 3),
                previewCycleS = Math.Round(g.PreviewCycleS, 3),
                plannedS = g.PlannedDurationS < 0 ? -1 : Math.Round(g.PlannedDurationS, 3),
                repeatPolicy = g.RepeatPolicy.ToString().ToLowerInvariant(),
                repeatCount = g.RepeatCount,
                truncated = g.RepeatPolicy == TrialRepeatPolicy.Duration && g.OneCycleS > g.RepeatDurationS + TrialGroupPlan.MinimumRemainingS
            }).ToArray();

            return new TrialPlanPreview
            {
                time = time.ToArray(), motor = motor.ToArray(), brakeNm = torque.ToArray(), brakeV = voltage.ToArray(),
                totalS = TotalS < 0 ? -1 : Math.Round(TotalS, 3),
                cycleTotalS = CycleTotalS < 0 ? -1 : Math.Round(CycleTotalS, 3),
                activeStepCount = targetGroups.Sum(group => group.Steps.Length),
                hasInfinite = TotalS < 0, hasAutoLoad = HasAutoLoad,
                focusGroupName = focused != null ? focused.Name : "",
                groupSummaries = summaries, execution=targetGroups.SelectMany(g=>g.Steps).Select(s=>s.Describe()).ToArray()
            };
        }
    }

    internal static class TrialPlanCompiler
    {
        const double MinSignedWireValue = int.MinValue / 1000.0;
        const double MaxSignedWireValue = int.MaxValue / 1000.0;
        const double MaxBrakeNm = (H723Setpoint.BrakeDirectMvFlag - 1) / 1000.0;

        public static CompiledTrialPlan Compile(Dictionary<string, object> request, bool allowEmpty = false, Dictionary<string,object> fixture=null)
        {
            var groups = new List<TrialGroupPlan>();
            object value;
            if (request.TryGetValue("groups", out value))
            {
                foreach (var item in ReadArray(value, "groups"))
                {
                    if (!ReadBool(item, "enabled", true)) continue;
                    var steps = ReadSteps(item,fixture);
                    if (steps.Length == 0) continue;
                    var policy = ReadRepeatPolicy(ReadString(item, "repeatPolicy", "once"));
                    var count = policy == TrialRepeatPolicy.Count ? ReadCount(item, "repeatCount") : 1;
                    var duration = policy == TrialRepeatPolicy.Duration ? InRange(Positive(item,"repeatDurationS",10),.1,double.MaxValue,"组合时长（秒）") : 0;
                    groups.Add(new TrialGroupPlan(ReadString(item, "name", "组合"), policy, count, duration, steps, ReadString(item, "id", "")));
                }
            }
            else
            {
                var steps = ReadSteps(request,fixture);
                if (steps.Length != 0)
                {
                    int count = ReadCount(request, "rounds");
                    groups.Add(new TrialGroupPlan("默认组合", count > 1 ? TrialRepeatPolicy.Count : TrialRepeatPolicy.Once, count, 0, steps));
                }
            }
            if (!allowEmpty && groups.Count == 0)
                throw new ArgumentException("请至少勾选一个包含有效段的组合。");
            var globalPolicy = ReadRepeatPolicy(ReadString(request, "globalRepeatPolicy", "once"));
            var globalCount = globalPolicy == TrialRepeatPolicy.Count ? ReadCount(request, "globalRepeatCount") : 1;
            var globalDuration = globalPolicy == TrialRepeatPolicy.Duration ? InRange(Positive(request,"globalRepeatDurationS",60),.1,double.MaxValue,"全局时长（秒）") : 0;
            return new CompiledTrialPlan(groups.ToArray(), ReadBool(request, "previewOnly", false), globalPolicy, globalCount, globalDuration);
        }

        static TrialStepPlan[] ReadSteps(Dictionary<string, object> group,Dictionary<string,object> fixture)
        {
            object value;
            if (!group.TryGetValue("steps", out value)) return new TrialStepPlan[0];
            var steps = new List<TrialStepPlan>();
            int index = 0;
            foreach (var step in ReadArray(value, "steps"))
            {
                index++;
                if (ReadBool(step, "enabled", true))
                    steps.Add(ReadStep(step, index,fixture));
            }
            return steps.ToArray();
        }

        static TrialStepPlan ReadStep(Dictionary<string, object> step, int index,Dictionary<string,object> fixture)
        {
            string name = ReadString(step, "name", "段 " + index);
            double duration = InRange(Positive(step, "durationS", 2),.01,double.MaxValue,"段时长（秒）");
            string mode = ReadString(step, "mode", "dual");
            if (mode=="stall" || mode=="sine_stall")
                return CompileStall(step,fixture,name,duration,mode=="sine_stall");
            if (mode != "dual") throw new ArgumentException("未知的试验段模式 · " + mode);

            var motorMode = ReadMotorMode(ReadString(step, "motorMode", "speed"));
            if (motorMode == H723Mode.Rest)
                return new TrialStepPlan(name, duration, motorMode, default(TrialWaveform));

            double currentA = 0, speed = 0, kp = 0, kd = 0;
            switch (motorMode)
            {
                case H723Mode.Speed:
                    currentA = InRange(Required(step,"motorCurrentA"), 0, 6553.5, "motorCurrentA");
                    break;
                case H723Mode.Position:
                    currentA = InRange(Required(step,"motorCurrentA"), .1, 409.5, "motorCurrentA");
                    speed = InRange(Required(step,"motorSpeedLimitRpm"), .1, 3276.7, "motorSpeedLimitRpm");
                    break;
                case H723Mode.Mit:
                    kp = InRange(ReadDouble(step, "mitKp", 10), 0, uint.MaxValue / 1000.0, "mitKp");
                    kd = InRange(ReadDouble(step, "mitKd", .5), 0, uint.MaxValue / 1000.0, "mitKd");
                    break;
            }
            var motorWave = ReadWave(step, "motor", "", "const", 0, null, 0, duration);
            ValidateWaveRange(motorWave, motorMode);
            if(motorMode==H723Mode.Speed && currentA<.1 && (currentA!=0 || motorWave.Min!=0 || motorWave.Max!=0))
                throw new ArgumentException("速度模式活动输出需要 motorCurrentA 至少 0.1 A。");
            var brakeMode = ReadBrakeMode(ReadString(step, "brakeMode", "off"));
            TrialWaveform brake = default(TrialWaveform);
            TrialAutoLoadPlan autoLoad = null;
            if (brakeMode == TrialBrakeMode.AutoLoad)
            {
                autoLoad = new TrialAutoLoadPlan(
                    InRange(ReadDouble(step, "brakeStart", 0), .001, MaxBrakeNm, "brakeStart"),
                    InRange(Required(step,"lockSpeedRpm"), -3276.7, 3276.7, "lockSpeedRpm"),
                    InRange(Required(step,"lockCurrentA"), .1, 6553.5, "lockCurrentA"),
                    Option.Read(step,"lockTimeoutS",5),Option.Read(step,"lockSpeedTolerancePct"),step);
                if(H723Setpoint.Milli(autoLoad.SpeedRpm)==0 || Math.Abs(autoLoad.SpeedRpm)<autoLoad.MinRpm)
                    throw new ArgumentException("lockSpeedRpm 必须非零，且绝对值不得小于 lockMinRpm。");
                if(autoLoad.TimeoutS>0 && autoLoad.TimeoutS<Math.Max(autoLoad.MinimumS,autoLoad.StableMs*.001))
                    throw new ArgumentException("lockTimeoutS 小于判稳所需时间。");
            }
            else if (brakeMode == TrialBrakeMode.DirectVoltage || brakeMode == TrialBrakeMode.ClosedTorque)
            {
                brake = ReadWave(step, "brake", "", "const", 0, null, 0, duration);
                if (brakeMode == TrialBrakeMode.ClosedTorque)
                    InRange(brake.Max, double.MinValue, MaxBrakeNm, "brakeTorque");
            }
            // A first lock always needs a fresh direct-voltage echo. Opt-in stability also applies on reuse.
            bool waitForOut1=ReadBool(step,"waitForOut1",false);
            VoltageConfirmation confirmation=autoLoad==null?null:new VoltageConfirmation(step,!waitForOut1);
            if(brakeMode==TrialBrakeMode.DirectVoltage && waitForOut1)
            {
                if(brake.Min!=brake.Max) throw new ArgumentException("waitForOut1 仅适用于固定制动电压。");
                confirmation=new VoltageConfirmation(step);
            }
            return new TrialStepPlan(name, duration, motorMode, motorWave, currentA, speed, kp, kd,
                brakeMode: brakeMode, brake: brake, autoLoad: autoLoad,confirmation:confirmation);
        }

        static double Required(Dictionary<string,object> p,string key)
        {
            if(!p.ContainsKey(key)) throw new ArgumentException("缺少计划字段 "+key);
            return ReadDouble(p,key,0);
        }

        static TrialStepPlan CompileStall(Dictionary<string,object> step,Dictionary<string,object> fixture,
            string name,double duration,bool sine)
        {
            ushort mv=DacMilliV(InRange(ReadDouble(step,"stallLockV",sine?10:6),0,10,"stallLockV"));
            double amps=InRange(Required(step,"stallMaxCurrentA"),.01,409.5,"stallMaxCurrentA");
            double period=sine?Positive(step,"sineStallPeriodS",10):0;
            if(sine && double.IsInfinity(duration/period)) throw new ArgumentException("sineStallPeriodS 超出数值范围。");
            TrialWaveform wave=sine
                ? new TrialWaveform(TrialWaveShape.Sine,0,0,Positive(step,"sineStallPeakNm",50),1/period,.5)
                : ReadWave(step,"stall","Nm","ramp",.5,2,.5,duration);
            ValidateBounds(wave,MinSignedWireValue,MaxSignedWireValue,"stallTorque");
            double peak=Math.Max(Math.Abs(wave.Min),Math.Abs(wave.Max));
            var limits=StallLimits.ForTrial(step,sine);
            var transmission=fixture!=null && fixture.ContainsKey("transmission") ? fixture["transmission"] as Dictionary<string,object> : null;
            var measurement=transmission!=null && transmission.ContainsKey("measurement") ? transmission["measurement"] as Dictionary<string,object> : null;
            double kt=Option.Read(step,"servoKt");
            if(kt==0) kt=Option.Read(transmission,"effectiveKt");
            double resolution=kt*.01;
            string txMode=transmission!=null && transmission.ContainsKey("mode") ? Convert.ToString(transmission["mode"]) : "direct";
            double totalRatio=Option.Read(transmission,"totalRatio");
            string path=ReadString(step,"stallServo","auto");
            if(path=="auto")
            {
                bool highFrictionSeries=string.Equals(txMode,"series_gearbox",StringComparison.OrdinalIgnoreCase) || totalRatio>=60;
                double tolerance=Option.Read(step,"servoResolutionNm",peak/20);
                path=!highFrictionSeries && kt>0 && mv>0 && amps<=327.67 && (tolerance==0 || resolution<=tolerance) ? "current" : "position";
            }
            if(path=="current")
            {
                double measuredFriction=measurement!=null && kt>0?Option.Read(measurement,"frictionNm")/kt:Option.Read(transmission,"idleA");
                double friction=Option.Read(step,"frictionA",measuredFriction);
                double slew=Positive(step,"servoSlew",amps);
                var servo=new CurrentStallPlan(kt,amps,slew,mv,limits,friction,ReadString(step,"sensitivity","balanced"),step);
                return new TrialStepPlan(name,duration,H723Mode.StallTorque,wave,currentA:amps,stallMv:mv,
                    servo:servo,limits:limits,resolutionNm:resolution,brakeMode:TrialBrakeMode.DirectVoltage);
            }
            if(path!="position") throw new ArgumentException("未知堵转控制策略 "+path);
            if(amps<.1) throw new ArgumentException("位置级联 stallMaxCurrentA 至少为 0.1 A。");
            if(!sine) return new TrialStepPlan(name,duration,H723Mode.StallTorque,wave,currentA:amps,stallMv:mv,brakeMode:TrialBrakeMode.DirectVoltage,
                limits:limits,resolutionNm:resolution);
            double ramp=Positive(step,"sineStallRampAps",Math.Max(.2,Math.Min(3,amps/10)));
            var model=new TrialSineStallPlan(peak,period,mv,amps,ramp,limits,
                Option.Read(step,"preLockS",.6),Option.Read(step,"holdConfirmS",.25));
            return new TrialStepPlan(name,duration,H723Mode.Position,wave,currentA:amps,stallMv:mv,
                brakeMode:TrialBrakeMode.DirectVoltage,sineStall:model,limits:limits,resolutionNm:resolution);
        }

        static TrialWaveform ReadWave(Dictionary<string, object> source, string prefix, string unit, string defaultShape,
            double defaultStart, double? defaultEnd, double defaultAmplitude, double duration)
        {
            var shape = ReadWaveShape(ReadString(source, prefix + "Shape", defaultShape));
            double start = ReadDouble(source, prefix + "Start" + unit, defaultStart);
            double end = ReadDouble(source, prefix + "End" + unit, defaultEnd ?? start);
            double amplitude = ReadDouble(source, prefix + "Amp" + unit, defaultAmplitude);
            double frequency = ReadDouble(source, prefix + "FreqHz", .5);
            if ((shape==TrialWaveShape.Pulse || shape==TrialWaveShape.Sine || shape==TrialWaveShape.Triangle) && frequency<=0)
                throw new ArgumentException("周期波形频率必须大于零。");
            double duty = ReadDouble(source, prefix + "Duty", .5);
            if(shape==TrialWaveShape.Pulse) InRange(duty,0,1,prefix+"Duty");
            if ((shape == TrialWaveShape.Sine || shape == TrialWaveShape.Triangle || shape == TrialWaveShape.Pulse)
                && double.IsInfinity(duration * frequency))
                throw new ArgumentException("波形频率与时长的乘积超出范围 · " + prefix);
            var wave = new TrialWaveform(shape, start, end, amplitude, frequency, duty);
            ValidateBounds(wave, double.MinValue, double.MaxValue, prefix);
            return wave;
        }

        static void ValidateWaveRange(TrialWaveform wave, H723Mode mode)
        {
            // Native ENCOS effort commands encode signed hundredths, rounded away from zero.
            if (mode == H723Mode.Current || mode == H723Mode.Torque)
                ValidateBounds(wave, -327.684, 327.674, mode.ToString());
            else
                ValidateBounds(wave, MinSignedWireValue, MaxSignedWireValue, mode.ToString());
        }

        static void ValidateBounds(TrialWaveform wave, double min, double max, string field)
        {
            InRange(wave.Min, min, max, field);
            InRange(wave.Max, min, max, field);
        }

        internal static ushort DacMilliV(double voltage)
        {
            return (ushort)Math.Round(Math.Max(0, Math.Min(10, voltage)) * 1000);
        }

        static TrialRepeatPolicy ReadRepeatPolicy(string value)
        {
            switch (value)
            {
                case "once": return TrialRepeatPolicy.Once;
                case "count": return TrialRepeatPolicy.Count;
                case "duration": return TrialRepeatPolicy.Duration;
                case "infinite": return TrialRepeatPolicy.Infinite;
                default: throw new ArgumentException("未知的重复策略 · " + value);
            }
        }

        static H723Mode ReadMotorMode(string value)
        {
            switch (value)
            {
                case "rest": return H723Mode.Rest;
                case "speed": return H723Mode.Speed;
                case "position": return H723Mode.Position;
                case "current": return H723Mode.Current;
                case "torque": return H723Mode.Torque;
                case "mit": return H723Mode.Mit;
                default: throw new ArgumentException("未知的电机控制模式 · " + value);
            }
        }

        static TrialBrakeMode ReadBrakeMode(string value)
        {
            switch (value)
            {
                case "off": return TrialBrakeMode.Off;
                case "direct_v": return TrialBrakeMode.DirectVoltage;
                case "closed_nm": return TrialBrakeMode.ClosedTorque;
                case "lock_nm": return TrialBrakeMode.AutoLoad;
                default: throw new ArgumentException("未知的制动器模式 · " + value);
            }
        }

        static TrialWaveShape ReadWaveShape(string value)
        {
            switch (value)
            {
                case "const": return TrialWaveShape.Constant;
                case "ramp": return TrialWaveShape.Ramp;
                case "quarter_sine": return TrialWaveShape.QuarterSine;
                case "sine": return TrialWaveShape.Sine;
                case "triangle": return TrialWaveShape.Triangle;
                case "step":
                case "pulse": return TrialWaveShape.Pulse;
                default: throw new ArgumentException("未知的波形 · " + value);
            }
        }

        static IEnumerable<Dictionary<string, object>> ReadArray(object value, string field)
        {
            var items = value as IList;
            if (items == null) throw new ArgumentException("预期数组 · " + field);
            foreach (var item in items)
            {
                var entry = item as Dictionary<string, object>;
                if (entry == null) throw new ArgumentException("预期对象 · " + field);
                yield return entry;
            }
        }

        static string ReadString(Dictionary<string, object> source, string field, string fallback)
        {
            object value;
            if (!source.TryGetValue(field, out value)) return fallback;
            var text = value as string;
            if (text == null) throw new ArgumentException("预期文本 · " + field);
            return text;
        }

        static bool ReadBool(Dictionary<string, object> source, string field, bool fallback)
        {
            object value;
            if (!source.TryGetValue(field, out value)) return fallback;
            bool parsed;
            if (!bool.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out parsed))
                throw new ArgumentException("预期布尔值 · " + field);
            return parsed;
        }

        static int ReadCount(Dictionary<string, object> source, string field)
        {
            double value = InRange(ReadDouble(source, field, 1), 1, 999999, field);
            if (value != Math.Truncate(value)) throw new ArgumentException("重复次数必须为整数 · " + field);
            return (int)value;
        }

        static double ReadDouble(Dictionary<string, object> source, string field, double fallback)
        {
            object value;
            if (!source.TryGetValue(field, out value)) return fallback;
            double number;
            if (!double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out number) || double.IsNaN(number) || double.IsInfinity(number))
                throw new ArgumentException("预期有限数值 · " + field);
            return number;
        }

        static double Positive(Dictionary<string, object> source, string field, double fallback)
        {
            double number = ReadDouble(source, field, fallback);
            if (number <= 0) throw new ArgumentException("数值必须大于零 · " + field);
            return number;
        }

        static double InRange(double value, double min, double max, string field)
        {
            if (!(value >= min && value <= max))
                throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
                    "计划字段 {0} 输入 {3}，允许范围 {1}–{2}。请核对段参数和单位。", field, min, max, value));
            return value;
        }
    }
}
