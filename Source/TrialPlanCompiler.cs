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
        public readonly double TargetNm, SpeedRpm, CurrentA, TimeoutS;

        public TrialAutoLoadPlan(double targetNm, double speedRpm, double currentA, double timeoutS)
        {
            TargetNm = targetNm;
            SpeedRpm = speedRpm;
            CurrentA = currentA;
            TimeoutS = timeoutS;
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
        readonly TrialWaveform motor, brake;
        readonly double currentA, speedLimitRpm, kp, kd;
        readonly ushort stallMv;

        public TrialStepPlan(string name, double durationS, H723Mode mode, TrialWaveform motor, double currentA = 0,
            double speedLimitRpm = 0, double kp = 0, double kd = 0, ushort stallMv = 0,
            TrialBrakeMode brakeMode = TrialBrakeMode.Off, TrialWaveform brake = default(TrialWaveform),
            TrialAutoLoadPlan autoLoad = null)
        {
            Name = name;
            DurationS = durationS;
            MotorMode = mode;
            BrakeMode = brakeMode;
            AutoLoad = autoLoad;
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

        internal void ValidateBoard(H723Connection board, BoardV2Params settings)
        {
            if (!board.Supports(MotorMode))
                throw new InvalidOperationException("当前板卡不支持试验段的电机模式 · " + Name + " · " + MotorMode);
            if (AutoLoad != null && (!board.Supports(H723Mode.Speed) || settings.MotorLimitMilliA < 100))
                throw new InvalidOperationException("自动定载需要板卡支持速度模式及至少 0.1 A 的寻压限流 · " + Name);
            double peakCurrent = MotorMode == H723Mode.Current
                ? Math.Max(Math.Abs(motor.Min), Math.Abs(motor.Max))
                : currentA;
            if (H723Setpoint.Milli(peakCurrent) > settings.MotorLimitMilliA)
                throw new InvalidOperationException("试验段的电流给定或限流超过当前板卡上限 · " + Name);
        }
    }

    internal sealed class TrialGroupPlan
    {
        internal const double MinimumRemainingS = .005;
        public readonly string Name;
        public readonly TrialRepeatPolicy RepeatPolicy;
        public readonly int RepeatCount;
        public readonly double RepeatDurationS;
        public readonly TrialStepPlan[] Steps;

        public TrialGroupPlan(string name, TrialRepeatPolicy repeatPolicy, int repeatCount, double repeatDurationS, TrialStepPlan[] steps)
        {
            Name = name;
            RepeatPolicy = repeatPolicy;
            RepeatCount = repeatCount;
            RepeatDurationS = repeatDurationS;
            Steps = steps;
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
        public double totalS;
        public int activeStepCount;
        public bool hasInfinite, hasAutoLoad;
    }

    internal sealed class CompiledTrialPlan
    {
        public readonly TrialGroupPlan[] Groups;
        public readonly double TotalS;
        public readonly bool PreviewOnly, HasAutoLoad;

        public CompiledTrialPlan(TrialGroupPlan[] groups, bool previewOnly)
        {
            Groups = groups;
            PreviewOnly = previewOnly;
            HasAutoLoad = groups.Any(group => group.Steps.Any(step => step.AutoLoad != null));
            TotalS = groups.Any(group => group.RepeatPolicy == TrialRepeatPolicy.Infinite)
                ? -1
                : groups.Sum(group => group.PlannedDurationS);
            if (double.IsInfinity(TotalS))
                throw new ArgumentException("试验计划总时长超出范围。");
        }

        public void ValidateBoard(H723Connection board, BoardV2Params settings)
        {
            foreach (var group in Groups)
                foreach (var step in group.Steps)
                    step.ValidateBoard(board, settings);
        }

        public TrialPlanPreview BuildPreview()
        {
            var time = new List<double>();
            var motor = new List<double?>();
            var torque = new List<double?>();
            var voltage = new List<double?>();
            double displayElapsed = 0;

            foreach (var group in Groups)
            {
                double groupElapsed = 0;
                int maxRounds = group.RepeatPolicy == TrialRepeatPolicy.Infinite ? 1 : 5;
                for (int round = 1; round <= maxRounds && group.HasRound(round, groupElapsed); round++)
                {
                    foreach (var step in group.Steps)
                    {
                        double duration = group.StepDuration(step, groupElapsed);
                        if (duration == 0) break;

                        int divisions = Math.Max(16, Math.Min(160, (int)Math.Round(Math.Min(duration, 10) * 20)));
                        for (int i = 0; i <= divisions; i++)
                        {
                            double offset = duration * (i / (double)divisions);
                            var point = step.Evaluate(offset, duration, 0);
                            bool stall = point.Command.Mode == H723Mode.StallTorque;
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
            }

            return new TrialPlanPreview
            {
                time = time.ToArray(), motor = motor.ToArray(), brakeNm = torque.ToArray(), brakeV = voltage.ToArray(),
                totalS = TotalS, activeStepCount = Groups.Sum(group => group.Steps.Length),
                hasInfinite = TotalS < 0, hasAutoLoad = HasAutoLoad
            };
        }
    }

    internal static class TrialPlanCompiler
    {
        const double MinSignedWireValue = int.MinValue / 1000.0;
        const double MaxSignedWireValue = int.MaxValue / 1000.0;
        const double MaxBrakeNm = (H723Setpoint.BrakeDirectMvFlag - 1) / 1000.0;

        public static CompiledTrialPlan Compile(Dictionary<string, object> request, bool allowEmpty = false)
        {
            var groups = new List<TrialGroupPlan>();
            object value;
            if (request.TryGetValue("groups", out value))
            {
                foreach (var item in ReadArray(value, "groups"))
                {
                    if (!ReadBool(item, "enabled", true)) continue;
                    var steps = ReadSteps(item);
                    if (steps.Length == 0) continue;
                    var policy = ReadRepeatPolicy(ReadString(item, "repeatPolicy", "once"));
                    var count = policy == TrialRepeatPolicy.Count ? ReadCount(item, "repeatCount") : 1;
                    var duration = policy == TrialRepeatPolicy.Duration ? Math.Max(.1, Positive(item, "repeatDurationS", 10)) : 0;
                    groups.Add(new TrialGroupPlan(ReadString(item, "name", "组合"), policy, count, duration, steps));
                }
            }
            else
            {
                var steps = ReadSteps(request);
                if (steps.Length != 0)
                {
                    int count = ReadCount(request, "rounds");
                    groups.Add(new TrialGroupPlan("默认组合", count > 1 ? TrialRepeatPolicy.Count : TrialRepeatPolicy.Once, count, 0, steps));
                }
            }
            if (!allowEmpty && groups.Count == 0)
                throw new ArgumentException("请至少勾选一个包含有效段的组合。");
            return new CompiledTrialPlan(groups.ToArray(), ReadBool(request, "previewOnly", false));
        }

        static TrialStepPlan[] ReadSteps(Dictionary<string, object> group)
        {
            object value;
            if (!group.TryGetValue("steps", out value)) return new TrialStepPlan[0];
            var steps = new List<TrialStepPlan>();
            int index = 0;
            foreach (var step in ReadArray(value, "steps"))
            {
                index++;
                if (ReadBool(step, "enabled", true))
                    steps.Add(ReadStep(step, index));
            }
            return steps.ToArray();
        }

        static TrialStepPlan ReadStep(Dictionary<string, object> step, int index)
        {
            string name = ReadString(step, "name", "段 " + index);
            double duration = Math.Max(.01, Positive(step, "durationS", 2));
            string mode = ReadString(step, "mode", "dual");
            if (mode == "stall")
            {
                var stall = ReadWave(step, "stall", "Nm", "ramp", .5, 2, .5, duration);
                ValidateBounds(stall, MinSignedWireValue, MaxSignedWireValue, "stallTorque");
                double current = InRange(ReadDouble(step, "stallMaxCurrentA", 1), .1, 6553.5, "stallMaxCurrentA");
                return new TrialStepPlan(name, duration, H723Mode.StallTorque, stall, currentA: current,
                    stallMv: DacMilliV(ReadDouble(step, "stallLockV", 6)));
            }
            if (mode != "dual") throw new ArgumentException("未知的试验段模式 · " + mode);

            var motorMode = ReadMotorMode(ReadString(step, "motorMode", "speed"));
            if (motorMode == H723Mode.Rest)
                return new TrialStepPlan(name, duration, motorMode, default(TrialWaveform));

            double currentA = 0, speed = 0, kp = 0, kd = 0;
            switch (motorMode)
            {
                case H723Mode.Speed:
                    currentA = InRange(ReadDouble(step, "motorCurrentA", 1), .1, 6553.5, "motorCurrentA");
                    break;
                case H723Mode.Position:
                    currentA = InRange(ReadDouble(step, "motorCurrentA", 1), .1, 409.5, "motorCurrentA");
                    speed = Math.Max(1, InRange(ReadDouble(step, "motorSpeedLimitRpm", 60), .1, 3276.7, "motorSpeedLimitRpm"));
                    break;
                case H723Mode.Mit:
                    kp = InRange(ReadDouble(step, "mitKp", 10), 0, uint.MaxValue / 1000.0, "mitKp");
                    kd = InRange(ReadDouble(step, "mitKd", .5), 0, uint.MaxValue / 1000.0, "mitKd");
                    break;
            }
            var motorWave = ReadWave(step, "motor", "", "const", 20, null, 0, duration);
            ValidateWaveRange(motorWave, motorMode);
            var brakeMode = ReadBrakeMode(ReadString(step, "brakeMode", "off"));
            TrialWaveform brake = default(TrialWaveform);
            TrialAutoLoadPlan autoLoad = null;
            if (brakeMode == TrialBrakeMode.AutoLoad)
            {
                autoLoad = new TrialAutoLoadPlan(
                    InRange(ReadDouble(step, "brakeStart", 0), .001, MaxBrakeNm, "brakeStart"),
                    InRange(ReadDouble(step, "lockSpeedRpm", 20), 3, 3276.7, "lockSpeedRpm"),
                    InRange(ReadDouble(step, "lockCurrentA", 1.5), .1, 6553.5, "lockCurrentA"),
                    InRange(ReadDouble(step, "lockTimeoutS", 5), .8, double.MaxValue, "lockTimeoutS"));
            }
            else if (brakeMode == TrialBrakeMode.DirectVoltage || brakeMode == TrialBrakeMode.ClosedTorque)
            {
                brake = ReadWave(step, "brake", "", "const", 0, null, 0, duration);
                if (brakeMode == TrialBrakeMode.ClosedTorque)
                    InRange(brake.Max, double.MinValue, MaxBrakeNm, "brakeTorque");
            }
            return new TrialStepPlan(name, duration, motorMode, motorWave, currentA, speed, kp, kd,
                brakeMode: brakeMode, brake: brake, autoLoad: autoLoad);
        }

        static TrialWaveform ReadWave(Dictionary<string, object> source, string prefix, string unit, string defaultShape,
            double defaultStart, double? defaultEnd, double defaultAmplitude, double duration)
        {
            var shape = ReadWaveShape(ReadString(source, prefix + "Shape", defaultShape));
            double start = ReadDouble(source, prefix + "Start" + unit, defaultStart);
            double end = ReadDouble(source, prefix + "End" + unit, defaultEnd ?? start);
            double amplitude = ReadDouble(source, prefix + "Amp" + unit, defaultAmplitude);
            double frequency = Math.Max(.0001, ReadDouble(source, prefix + "FreqHz", .5));
            double duty = Math.Max(.05, Math.Min(.95, ReadDouble(source, prefix + "Duty", .5)));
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
                    "数值超出范围 · {0}（{1}–{2}）", field, min, max));
            return value;
        }
    }
}
