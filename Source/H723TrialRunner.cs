using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace MotorWorkbench
{
    internal static class H723TrialRunner
    {
        internal static H723Mode Mode(Segment step)
        {
            if (step.Rest) return H723Mode.Rest;
            switch (step.Mode)
            {
                case ControlMode.Velocity: return H723Mode.Speed;
                case ControlMode.Position: return step.MixedPosition ? H723Mode.Mit : H723Mode.Position;
                case ControlMode.Current: return H723Mode.Current;
                case ControlMode.Torque: return H723Mode.Torque;
                default: throw new ArgumentOutOfRangeException("step");
            }
        }

        private static void Wait(Stopwatch clock, double due, CancellationToken token)
        {
            while (clock.Elapsed.TotalSeconds < due)
            {
                token.ThrowIfCancellationRequested();
                if (due - clock.Elapsed.TotalSeconds > .002) token.WaitHandle.WaitOne(1);
                else Thread.SpinWait(64);
            }
        }

        private static ushort AdvanceAge(ushort age, double seconds)
        {
            return (ushort)Math.Min(ushort.MaxValue, age + Math.Max(0, seconds) * 1000);
        }

        private static BoardSample Age(BoardSample sample, double seconds)
        {
            sample.MotorAgeMs = AdvanceAge(sample.MotorAgeMs, seconds);
            sample.AngleAgeMs = AdvanceAge(sample.AngleAgeMs, seconds);
            sample.TorqueAgeMs = AdvanceAge(sample.TorqueAgeMs, seconds);
            sample.DacAgeMs = AdvanceAge(sample.DacAgeMs, seconds);
            sample.PowerAgeMs = AdvanceAge(sample.PowerAgeMs, seconds);
            sample.NtcAgeMs = AdvanceAge(sample.NtcAgeMs, seconds);
            return sample;
        }

        public static string Run(H723Connection board, TrialSchedule schedule, CancellationToken token,
            Stopwatch clock, TextWriter writer, Action<RunProgress> progress)
        {
            var sink = new TelemetrySink(writer, clock, true, 0, progress, true, board.IsVirtual);
            sink.WriteHeader();
            long count = 0, skipped = 0;
            double? firstOrigin = null, lastAngle = null;
            double? limitedEndpointError = null;
            double anchor = 0, lastPlan = -1, lastDispatch = -1, receivedAt = -1;
            uint? latestTick = null;
            int previousSegment = -1, previousCycle = 0;
            long previousRound = -1;
            bool running = false;
            string outcome = "完成";
            try
            {
                foreach (var step in schedule.Waves)
                    if (!board.Supports(Mode(step))) throw new InvalidOperationException(step.Name + " 的模式超出板卡声明的能力。");
                var parameters = board.ReadParams();
                var config = new BoardConfig { MotorMaxAgeMs = parameters.MotorMaxAgeMs, TorqueMaxAgeMs = parameters.TorqueMaxAgeMs };
                token.ThrowIfCancellationRequested();
                board.BeginRun();
                running = true;
                sink.Record("start", 1, null, null, "", "H723 · " + board.PeriodMs + " ms");
                double epoch = clock.Elapsed.TotalSeconds;
                using (WaveRunner.PreciseTimer(!board.FastForward))
                foreach (var point in schedule.Plan(false, board.PeriodMs))
                {
                    token.ThrowIfCancellationRequested();
                    var step = schedule.Waves[point.Segment];
                    bool newStep = previousSegment != point.Segment || previousRound != point.Iteration;
                    if (newStep && limitedEndpointError.GetValueOrDefault() > 0)
                        throw new InvalidOperationException(schedule.Waves[previousSegment].Name + " 在计划时长内无法按速度上限到达末点。");
                    bool newCycle = newStep || previousCycle != point.PositionCycle;
                    var mode = Mode(step);
                    bool position = step.Mode == ControlMode.Position;
                    if (position && newCycle)
                    {
                        double actual = board.ReadAngleMilliDegrees() / 1000.0;
                        if (!lastAngle.HasValue) lastAngle = actual;
                        if (!firstOrigin.HasValue) firstOrigin = actual;
                        if (step.IsPositionPair)
                            anchor = !newStep && lastAngle.HasValue && step.Action == StepAction.PositionTimed ? lastAngle.Value : actual;
                        else if (newStep && previousSegment >= 0 && schedule.Waves[previousSegment].IsPositionPair && lastAngle.HasValue)
                            anchor = lastAngle.Value - point.Target;
                        else anchor = firstOrigin.Value;
                    }
                    double time = point.PlannedTime;
                    if (!board.FastForward)
                    {
                        double due = epoch + time;
                        double now = clock.Elapsed.TotalSeconds;
                        // Discard overdue intermediate waves rather than replaying a burst after a delayed wakeup.
                        if (!newCycle && point.Event == "sample" && step.CoupledLoad == null && !step.WaitsForFeedback && now - due > point.PeriodSeconds * 2)
                        {
                            skipped++;
                            continue;
                        }
                        Wait(clock, Math.Max(due, lastDispatch + point.PeriodSeconds * .5), token);
                        time = clock.Elapsed.TotalSeconds;
                        point.LatenessSeconds = Math.Max(0, time - due);
                    }
                    token.ThrowIfCancellationRequested();
                    point.SentTime = time;
                    var command = new H723Setpoint { Mode = mode, BrakeNm = step.BrakeTargetNm };
                    if (point.BrakeDemand.HasValue) command.BrakeNm = point.BrakeDemand.Value;
                    if (mode == H723Mode.Speed) { command.SpeedRpm = point.Target; command.CurrentA = step.EffectiveCurrent; }
                    if (mode == H723Mode.Current) command.CurrentA = point.Target;
                    if (mode == H723Mode.Torque) command.FeedTorqueNm = point.Target;
                    if (position)
                    {
                        command.AngleDegrees = anchor + point.Target;
                        if (mode == H723Mode.Position)
                        {
                            double allowance = step.SpeedLimitRpm * 6 * (newCycle ? 0 : Math.Max(0, point.PlannedTime - lastPlan));
                            double previousAngle = lastAngle.Value;
                            command.AngleDegrees = previousAngle + Math.Max(-allowance, Math.Min(allowance, command.AngleDegrees - previousAngle));
                            double remainingTime = step.IsPositionPair ? step.ScheduledDuration - point.LocalTime : point.WindowEnd - point.LocalTime;
                            double remainingTravel = Math.Max(0, remainingTime) * step.SpeedLimitRpm * 6;
                            double endpoint = step.IsPositionPair ? step.Offset + step.Amplitude : step.RepeatedValueAt(point.WindowEnd);
                            limitedEndpointError = Math.Abs(anchor + endpoint - command.AngleDegrees) - remainingTravel - .001;
                            if (!step.WaitsForFeedback && limitedEndpointError.Value > .001 && point.Event == "terminal")
                                throw new InvalidOperationException(step.Name + " 在计划时长内无法按速度上限到达末点。");
                            if (step.WaitsForFeedback) limitedEndpointError = null;
                        }
                        command.SpeedLimitRpm = step.SpeedLimitRpm;
                        command.CurrentA = step.EffectiveCurrent;
                        if (step.MixedPosition)
                        {
                            command.Kp = step.MixedKp; command.Kd = step.MixedKd; command.FeedTorqueNm = step.MixedTorque;
                            command.SpeedRpm = step.IsPositionPair ? point.PositionVelocity / 6 :
                                !newStep && lastAngle.HasValue && point.PlannedTime > lastPlan ?
                                (command.AngleDegrees-lastAngle.Value)/(point.PlannedTime-lastPlan)/6 : 0;
                            point.MixedVelocity = command.SpeedRpm;
                        }
                    }
                    board.Send(command);
                    lastDispatch = time;
                    lastAngle = position ? (double?)command.AngleDegrees : null;
                    lastPlan = point.PlannedTime; previousSegment = point.Segment; previousRound = point.Iteration; previousCycle = point.PositionCycle;
                    point.SentTarget = position ? command.AngleDegrees - anchor : point.Target;
                    var sample = board.Latest;
                    BoardReading reading = null;
                    if (sample.HasValue)
                    {
                        var s = sample.Value;
                        if (latestTick != s.TickMs) { receivedAt = time; latestTick = s.TickMs; }
                        s = Age(s, time - receivedAt);
                        reading = new BoardReading(s, config, command.BrakeNm);
                        point.BrakeMeasured = reading.TorqueNm;
                        if (s.MotorAgeMs <= config.MotorMaxAgeMs)
                        {
                            point.Speed = reading.SpeedRpm;
                            point.Feedback = new MotorFeedback { Speed = s.SpeedMilliRpm / 1000.0,
                                MotorTemperature = s.MotorCentiC / 100.0, PhaseCurrent = s.MotorCurrentMilliA / 1000.0 };
                            if (mode == H723Mode.Current || mode == H723Mode.Rest) point.Measured = point.Feedback.PhaseCurrent;
                            if (mode == H723Mode.Speed) point.Measured = point.Speed;
                        }
                        if (s.AngleAgeMs <= config.MotorMaxAgeMs)
                        {
                            if (point.Feedback != null) point.Feedback.Position = s.AngleMilliDegrees / 1000.0;
                            if (position) point.Measured = s.AngleMilliDegrees / 1000.0 - anchor;
                        }
                        if (point.Measured.HasValue) point.MeasurementTime = point.FeedbackTime =
                            Math.Max(0, time - (position ? s.AngleAgeMs : s.MotorAgeMs) / 1000.0);
                    }
                    sink.Record(point.Event, point.Iteration, point, step, "", "", time,
                        position ? (double?)anchor : null, lastAngle, reading);
                    sink.Publish(new RunProgress { Board=reading, Feedback=point.Feedback, Elapsed=time, Round=point.Iteration,
                        Segment=point.Segment+1, Planned=point.PlannedTime, SegmentTime=point.LocalTime, SegmentDuration=point.WindowEnd,
                        Samples=++count, Skipped=skipped, Target=point.SentTarget.Value+point.PlotOffset, HasSentTarget=true, Measured=point.Measured+point.PlotOffset,
                        TrackingError=point.TrackingError, DispatchTime=time, MeasurementTime=point.MeasurementTime, MotionState=point.MotionState,
                        Event=point.Event, Leg=point.Leg });
                }
                if (limitedEndpointError.GetValueOrDefault() > .001)
                    throw new InvalidOperationException("计划结束时位置给定尚未到达末点，请延长时长或调整速度上限。");
            }
            catch (OperationCanceledException) { outcome = "手动停止"; }
            catch (Exception error) { outcome = "中止 · " + error.Message; sink.Record("fault", 0, null, null, "", error.Message); }
            finally
            {
                string stopped = "启动前结束";
                if (running)
                {
                    try { board.Stop(); board.ConfirmIdle(); stopped = "已确认 Idle · 零电流 / OUT1 归零";
                        if (board.StreamRejection != null) outcome = "中止 · " + board.StreamRejection; }
                    catch (Exception error) { stopped = "零电流未确认 · " + error.Message; outcome = "中止 · " + stopped; }
                }
                sink.Record("execution_result", 0, null, null, "", outcome);
                sink.Record("stop_result", 0, null, null, "", stopped);
                sink.Record("end", 0, null, null, "", outcome);
            }
            return outcome;
        }
    }
}
