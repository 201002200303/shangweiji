using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace MotorWorkbench
{
    internal interface IMotionRunChannel
    {
        bool HasDispatched { get; }
        bool Type3Current { get; }
        bool Type3Velocity { get; }
        long ReplyTimeouts { get; }
        long AngleTimeouts { get; }
        double? DispatchTime { get; }
        double? CommandedAngle { get; }
        void ResetDispatch();
        void Initialize(Segment[] queue, CancellationToken token, Action<string> trace, StringBuilder frames,
            Action<string, Segment, string, string> record);
        double SendZeroCurrent(Action<string> trace);
        double ReadParameter(byte code, Action<string> trace, int? timeout = null);
        double ReadPosition(Action<string> trace, int timeout);
        void ValidateMixedPosition(double angle, Segment segment, double origin, int positionCycle);
        double? Exchange(RunSample sample, Segment segment, double? samplePositionOrigin, Stopwatch clock,
            Action<string> trace, Action<double> positionSent, Action<MotorFeedback, Action<string>> inspect, Action commandReady);
    }

    internal sealed class UsbCanMotionRunChannel : IMotionRunChannel
    {
        private readonly ICanLink adapter;
        private readonly int id;
        private readonly WorkbenchSettings settings;
        private readonly bool trial;
        private readonly ReplyMonitor monitor;
        private readonly PositionContinuity positionContinuity = new PositionContinuity();
        private EncosMixedPosition mixed;
        private EncosMixedPosition.Range phaseCurrentRange;
        private int positionTimeouts;
        private double nextCurrentQuery;

        public bool HasDispatched { get; private set; }
        public bool Type3Current { get; private set; }
        public bool Type3Velocity { get; private set; }
        public long ReplyTimeouts { get { return monitor.Timeouts; } }
        public long AngleTimeouts { get; private set; }
        public double? DispatchTime { get; private set; }
        public double? CommandedAngle { get; private set; }

        public UsbCanMotionRunChannel(ICanLink adapter, int id, WorkbenchSettings settings, bool trial)
        {
            this.adapter = adapter;
            this.id = id;
            this.settings = settings;
            this.trial = trial;
            monitor = new ReplyMonitor(settings);
            // Type 3 omits the driver temperature needed by the legacy monitor.
            Type3Current = trial && settings.UseType3CurrentFeedback && settings.TemperatureAction == MonitorAction.关闭;
            Type3Velocity = trial && settings.UseType3VelocityFeedback && settings.TemperatureAction == MonitorAction.关闭;
        }

        public void ResetDispatch()
        {
            DispatchTime = CommandedAngle = null;
        }

        public void Initialize(Segment[] queue, CancellationToken token, Action<string> trace, StringBuilder frames,
            Action<string, Segment, string, string> record)
        {
            if (queue.Any(step => step.MixedPosition))
            {
                var mixedSteps = queue.Where(step => step.MixedPosition).ToArray();
                mixed = EncosMixedPosition.Read(adapter, id, trace, settings.ControlTimeout, token);
                phaseCurrentRange = mixed.CurrentRange;
                foreach (var step in mixedSteps)
                {
                    mixed.ValidateParameters(step);
                    mixed.ValidateTrajectorySpeed(step);
                }
                record("mixed_ranges", mixedSteps[0], frames.ToString(), "已读取驱动器混控量程");
                frames.Clear();
            }
            if (trial && settings.UseType3CurrentFeedback && !Type3Current &&
                queue.Any(step => step.Mode == ControlMode.Current))
                record("current_feedback", null, "", "温度监控已开启，电流段使用带驱动温度的类型 1 回包。");
            if (trial && phaseCurrentRange == null &&
                (!Type3Current || queue.Any(step => step.Mode != ControlMode.Current)))
            {
                string rangeMessage = "已读取节点相电流量程。";
                try { phaseCurrentRange = EncosMixedPosition.ReadCurrentRange(adapter, id, trace, settings.ControlTimeout, token); }
                catch (InvalidDataException error) { rangeMessage = "类型 1 相电流量程不可用：" + error.Message; }
                catch (TimeoutException error) { rangeMessage = "类型 1 相电流量程不可用：" + error.Message; }
                record("current_range", null, frames.ToString(), rangeMessage);
                frames.Clear();
            }
        }

        public double ReadPosition(Action<string> trace, int timeout)
        {
            return positionContinuity.Read(adapter, id, trace, timeout);
        }

        public void ValidateMixedPosition(double angle, Segment segment, double origin, int positionCycle)
        {
            mixed.ValidatePosition(angle, "当前累计角度");
            mixed.ValidateTravel(segment, origin, positionCycle);
        }

        public double? Exchange(RunSample sample, Segment segment, double? samplePositionOrigin, Stopwatch clock,
            Action<string> trace, Action<double> positionSent, Action<MotorFeedback, Action<string>> inspect, Action commandReady)
        {
            ControlMode mode = segment.Mode;
            bool useType3 = (Type3Current && mode == ControlMode.Current) || (Type3Velocity && mode == ControlMode.Velocity);
            CanFrame command;
            switch (mode)
            {
                case ControlMode.Current: command = Encos.Current(id, sample.Target, useType3); break;
                case ControlMode.Position:
                    double desired = samplePositionOrigin.Value + sample.Target;
                    if (segment.MixedPosition)
                    {
                        double encoded, rpm;
                        double velocity = segment.IsPositionPair ? sample.PositionVelocity : segment.PositionVelocity(sample.LocalTime);
                        command = mixed.Command(id, segment, desired, velocity, out encoded, out rpm);
                        CommandedAngle = encoded;
                        sample.MixedVelocity = rpm;
                    }
                    else
                    {
                        CommandedAngle = desired;
                        command = Encos.Position(id, (float)desired, Encos.PositionCommandRpm, segment.EffectiveCurrent);
                    }
                    break;
                case ControlMode.Velocity: command = Encos.Velocity(id, (float)sample.Target, segment.EffectiveCurrent, useType3); break;
                default: command = Encos.Torque(id, sample.Target); break;
            }
            HasDispatched = true;
            commandReady();
            double? encodedPosition = segment.MixedPosition || !CommandedAngle.HasValue
                ? CommandedAngle : (float)CommandedAngle.Value;
            double sentTarget = mode == ControlMode.Position ? encodedPosition.Value - samplePositionOrigin.Value :
                mode == ControlMode.Velocity ? (float)sample.Target :
                unchecked((short)((command.Data[1] << 8) | command.Data[2])) / 100.0;
            MotorFeedback feedback;
            try { feedback=monitor.Send(adapter,command,frame=>{
                if(frame.StartsWith("TX ",StringComparison.Ordinal))
                {
                    DispatchTime=clock.Elapsed.TotalSeconds;
                    sample.SentTarget=sentTarget;
                    if (CommandedAngle.HasValue)
                    {
                        positionSent(encodedPosition.Value);
                    }
                }
                trace(frame);
            }, segment.MixedPosition ? mixed : null, phaseCurrentRange, useType3 ? 3 : 1); }
            catch (TimeoutException)
            {
                sample.Event = "reply_timeout";
                throw;
            }
            if (feedback != null) sample.ControlReplyTime = clock.Elapsed.TotalSeconds;
            if (feedback != null)
            {
                sample.SentTarget = sentTarget;
                if (CommandedAngle.HasValue)
                {
                    positionSent(encodedPosition.Value);
                }
            }
            sample.Feedback=feedback;
            inspect(feedback, trace);
            if(feedback==null)sample.Event="reply_timeout";
            else if(mode==ControlMode.Position) {
                try {
                    double angle = ReadPosition(trace, settings.ControlTimeout);
                    sample.Measured = angle - samplePositionOrigin.Value;
                    positionTimeouts=0;
                }
                catch(TimeoutException) {
                    sample.Event="position_timeout";
                    AngleTimeouts++;
                    if(++positionTimeouts>=settings.LostReplyCount)throw new IOException("累计角度反馈连续超时。");
                }
            }
            else if(mode==ControlMode.Velocity) sample.Measured=feedback.Speed;
            else if(mode==ControlMode.Current && trial)
            {
                sample.Measured = feedback.PhaseCurrent;
                if (sample.Measured.HasValue) sample.MeasurementTime = sample.ControlReplyTime;
                double elapsed = clock.Elapsed.TotalSeconds;
                if (!useType3 && elapsed >= nextCurrentQuery)
                {
                    nextCurrentQuery = elapsed + .05;
                    int budget = (int)Math.Floor((sample.PeriodSeconds - sample.LatenessSeconds -
                        (elapsed - sample.SentTime)) * 1000 - .5);
                    if (budget >= 2)
                    {
                        try
                        {
                            sample.PhaseCurrentQuery = ReadParameter(3, trace, Math.Min(3, budget));
                            sample.PhaseCurrentQueryTime = clock.Elapsed.TotalSeconds;
                        }
                        catch (TimeoutException) { trace("E0/03 查询超出本拍时间预算。"); }
                        catch (InvalidDataException) { trace("E0/03 查询返回无效数值。"); }
                    }
                }
            }
            if (sample.Measured.HasValue && !sample.MeasurementTime.HasValue)
                sample.MeasurementTime = clock.Elapsed.TotalSeconds;
            return feedback==null?(double?)null:feedback.Speed;

        }

        public double SendZeroCurrent(Action<string> trace)
        {
            CanFrame command = Encos.Current(id, 0);
            MotorFeedback feedback = Encos.Feedback(adapter.Query(command, frame =>
                frame.Id == command.Id && frame.Data.Length == 8 && frame.Data[0] >> 5 == 1, trace, SettingsStore.Current.ControlTimeout));
            return feedback.Speed;
        }

        public double ReadParameter(byte code, Action<string> trace, int? timeout = null)
        {
            double value=Encos.Value(adapter.Query(Encos.ReadValue(id, code), frame =>
                frame.Id == id && frame.Data.Length == 6 && frame.Data[0] >> 5 == 5 && frame.Data[1] == code, trace, timeout??SettingsStore.Current.ReadTimeout));
            if(!TrialDocument.Finite(value))throw new IOException("电机反馈不是有效数值。");
            return value;
        }

    }

}
