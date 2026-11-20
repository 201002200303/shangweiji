using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace MotorWorkbench
{
    internal sealed class BoardReading
    {
        public readonly BoardSample Point;
        public readonly double? SpeedRpm, TorqueNm, DacMeasuredMv;
        public readonly double TargetTorqueNm;

        public BoardReading(BoardSample point, BoardConfig config, double targetTorqueNm)
        {
            Point = point;
            TargetTorqueNm = targetTorqueNm;
            if (point.MotorAgeMs <= config.MotorMaxAgeMs) SpeedRpm = point.SpeedMilliRpm / 1000.0;
            if (point.TorqueAgeMs <= config.TorqueMaxAgeMs) TorqueNm = point.TorqueMilliNm / 1000.0;
            if (point.DacAgeMs <= 160) DacMeasuredMv = point.DacMeasuredMilliV;
        }
    }

    internal sealed class BoardTrialCoordinator
    {
        private readonly BoardSession board;
        private readonly TelemetrySink sink;
        private readonly Stopwatch clock;
        private readonly BoardConfig config;
        private readonly TrialSchedule schedule;
        private readonly BoardStepPlan?[] plans;
        private long samples;
        private uint runId;

        public static void Validate(TrialSchedule schedule, WorkbenchSettings settings)
        {
            var config = Configuration(schedule, 1);
            foreach (var step in schedule.Waves)
                if (!IsRestStep(step)) Plan(step, config, settings);
            foreach (var block in schedule.Document.Blocks)
                if (block.Repeat == TrialRepeat.Duration)
                    throw new ArgumentException("主控板模式支持执行一次、指定轮数或持续循环。");
        }

        public BoardTrialCoordinator(BoardSession board, TrialSchedule schedule, WorkbenchSettings settings,
            Stopwatch clock, TextWriter log, Action<RunProgress> progress)
        {
            this.board = board;
            this.schedule = schedule;
            this.clock = clock;
            Validate(schedule, settings);
            config = Configuration(schedule, board.Identity.BootId);
            plans = new BoardStepPlan?[schedule.Waves.Length];
            uint nextId = 1;
            for (int i = 0; i < schedule.Waves.Length; i++)
            {
                if (IsRestStep(schedule.Waves[i])) continue;
                var plan = Plan(schedule.Waves[i], config, settings);
                plan.PlanId = nextId++;
                plans[i] = plan;
            }
            sink = new TelemetrySink(log, clock, true, 0, progress, true);
        }

        private static BoardConfig Configuration(TrialSchedule schedule, uint bootId)
        {
            var limits = schedule.Document.CoupledSafety;
            if (limits == null) throw new ArgumentException("请填写本次试验的传感器量程、负载上限和过载阈值。");
            var config = new BoardConfig {
                BootId = bootId, SensorRangeMilliNm = Milli(limits.SensorRangeNm),
                CoupledMaxMilliNm = Milli(limits.CoupledMaxTorqueNm), TripMilliNm = Milli(limits.OverloadTripNm),
                MotorMaxAgeMs = 50, TorqueMaxAgeMs = 160, HoldTrigger = 1
            };
            if (!config.IsSafe) throw new ArgumentException("协同安全限值超出协议范围或精度。");
            return config;
        }

        private static uint Milli(double value) { return checked((uint)Math.Round(value * 1000)); }

        private static bool IsRestStep(Segment step)
        {
            return step != null && step.CoupledLoad == null && !step.JoinPrevious &&
                step.Times == null && !step.Infinite && step.Action == StepAction.Wave &&
                step.Shape == "恒值" && Math.Abs(step.Offset) <= 1e-9 &&
                (step.Mode == ControlMode.Velocity || step.Mode == ControlMode.Current);
        }

        private static BoardStepPlan Plan(Segment step, BoardConfig cfg, WorkbenchSettings settings)
        {
            if (step.Mode != ControlMode.Velocity || step.Shape != "恒值" || step.JoinPrevious ||
                step.Times != null || step.Infinite || (step.Action != StepAction.Wave && step.Action != StepAction.SpeedHold))
                throw new ArgumentException(step.Name + "：主控板模式仅支持独立的恒定转速段，或 0 rpm / 0 A 停留段。");
            if ((settings.MaxSpeed > 0 && Math.Abs(step.Offset) > settings.MaxSpeed) ||
                (settings.MaxCurrent > 0 && step.EffectiveCurrent > settings.MaxCurrent))
                throw new ArgumentException(step.Name + "：转速或限流超过设备档案上限。");
            var load = step.CoupledLoad;
            uint torque = load == null ? 0 : Milli(load.TargetTorqueNm);
            uint ramp = load == null ? 0 : Milli(load.RampNmPerSecond);
            if (load != null && (torque == 0 || ramp == 0))
                throw new ArgumentException(step.Name + "：负载或加载斜率低于协议分辨率。");
            uint configuredTol = Math.Max(1u, Milli(settings.CoupledTorqueTolerance));
            uint tolerance = torque == 0 ? configuredTol : Math.Min(configuredTol, Math.Max(1u, torque - 1u));
            var plan = new BoardStepPlan {
                BootId = cfg.BootId, PlanId = 1, SpeedMilliRpm = checked((int)Math.Round(step.Offset * 1000)),
                CurrentLimitMilliA = Milli(step.EffectiveCurrent) / 100 * 100,
                TorqueMilliNm = torque, RampMilliNmPerSecond = ramp,
                SpeedToleranceMilliRpm = Milli(settings.SpeedTolerance), TorqueToleranceMilliNm = tolerance,
                StableMs = Milli(settings.StableSeconds), HoldMs = Milli(step.Duration),
                AcquireTimeoutMs = Milli(step.ArrivalTimeout > 0 ? step.ArrivalTimeout : 30),
                UnloadToleranceMilliNm = Math.Min(125u, tolerance), UnloadTimeoutMs = 1000, StopTimeoutMs = 1500
            };
            if (!plan.IsSafe(cfg)) throw new ArgumentException(step.Name + "：转速、扭矩、容差或时长超出板卡协议范围。");
            return plan;
        }

        public string Run(CancellationToken token)
        {
            lock (board.TrialGate)
            {
                sink.WriteHeader();
                sink.Record("start", 0, null, null, "", "主控板模式已锁定");
                string result, stop;
                try
                {
                    token.ThrowIfCancellationRequested();
                    board.Configure(config);
                    int index = 0;
                    foreach (var block in schedule.Document.Blocks)
                    {
                        long count = block.Repeat == TrialRepeat.Forever ? long.MaxValue : block.Repeat == TrialRepeat.Count ? block.Count : 1;
                        for (long round = 1; round <= count; round++)
                        {
                            for (int step = 0; step < block.Steps.Count; step++)
                                RunStep(index + step, round, block.Name, token);
                            if (round == long.MaxValue) break;
                        }
                        index += block.Steps.Count;
                    }
                    result = "完成板卡试验";
                    stop = "主控板已确认卸载并停稳";
                }
                catch (OperationCanceledException)
                {
                    result = "手动停止";
                    stop = "本次未开始新步骤，已启动的步骤均由主控板确认停稳";
                }
                catch (Exception error)
                {
                    if (runId != 0 && board.Failure == null)
                    {
                        try
                        {
                            var latest = board.Latest;
                            if (!latest.HasValue || latest.Value.Stage != BoardStage.FaultLatched)
                                board.Control(BoardAction.EmergencyStop, runId);
                        }
                        catch (IOException) { }
                    }
                    result = "中止 · " + error.Message;
                    stop = "请检查主控板故障及停机状态";
                    sink.Record("fault", 0, null, null, "", error.Message);
                }
                finally { board.FinishRun(runId); }
                sink.Record("execution_result", 0, null, null, "", result);
                sink.Record("stop_result", 0, null, null, "", stop);
                sink.Record("end", 0, null, null, "", result + " · " + stop);
                return result + " · " + stop;
            }
        }

        private void RunStep(int index, long round, string group, CancellationToken token)
        {
            var maybePlan = plans[index];
            var step = schedule.Waves[index];
            if (!maybePlan.HasValue)
            {
                RunRestStep(index, round, group, step, token);
                return;
            }
            var plan = maybePlan.Value;
            token.ThrowIfCancellationRequested();
            board.Plan(plan);
            token.ThrowIfCancellationRequested();
            runId = board.Control(BoardAction.Start, plan.PlanId);
            bool stopping = false;
            uint? firstTick = null, lastTick = null;
            while (true)
            {
                if (token.IsCancellationRequested && !stopping)
                {
                    try { board.Control(BoardAction.Stop, runId); }
                    catch (IOException)
                    {
                        var latest = board.Latest;
                        if (!latest.HasValue || latest.Value.Stage != BoardStage.Complete) throw;
                    }
                    stopping = true;
                }
                var batch = board.Take();
                if (batch == null || batch.RunId != runId) continue;
                foreach (var point in batch.Samples)
                {
                    if (lastTick.HasValue && unchecked((int)(point.TickMs - lastTick.Value)) < 0) continue;
                    lastTick = point.TickMs;
                    if (!firstTick.HasValue) firstTick = point.TickMs;
                    double time = unchecked(point.TickMs - firstTick.Value) / 1000.0;
                    Record(index, round, group, step, point, plan.TorqueMilliNm / 1000.0, time);
                    if (point.Stage == BoardStage.FaultLatched) throw new IOException("主控板故障锁存 · " + point.Fault);
                    if (point.Stage == BoardStage.Complete)
                    {
                        board.FinishRun(runId);
                        runId = 0;
                        token.ThrowIfCancellationRequested();
                        return;
                    }
                    if (point.Stage >= BoardStage.SpinUp && point.Stage <= BoardStage.Stopping &&
                        (point.TorqueAgeMs > config.TorqueMaxAgeMs || point.MotorAgeMs > config.MotorMaxAgeMs))
                        throw new IOException("主控板运行反馈已过期。");
                }
            }
        }

        private void RunRestStep(int index, long round, string group, Segment step, CancellationToken token)
        {
            var stepClock = Stopwatch.StartNew();
            long nextCapsMs = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (board.Failure != null) throw new IOException(board.Failure);
                long elapsedMs = stepClock.ElapsedMilliseconds;
                if (elapsedMs >= nextCapsMs)
                {
                    var currentCaps = board.QueryCaps();
                    if (currentCaps.Stage == BoardStage.FaultLatched || currentCaps.Fault != BoardFault.None)
                        throw new IOException("主控板故障锁存 · " + currentCaps.Fault);
                    nextCapsMs = elapsedMs + BoardProtocol.HeartbeatMs;
                }
                double time = Math.Min(step.Duration, stepClock.Elapsed.TotalSeconds);
                var latest = board.Latest;
                if (latest.HasValue)
                {
                    if (latest.Value.Stage == BoardStage.FaultLatched || latest.Value.Fault != BoardFault.None)
                        throw new IOException("主控板故障锁存 · " + latest.Value.Fault);
                    Record(index, round, group, step, latest.Value, 0, time, "Dwell", "停留");
                }
                if (time >= step.Duration - 1e-6) return;
                int waitMs = Math.Max(1, Math.Min(20, (int)Math.Ceiling((step.Duration - time) * 1000)));
                if (token.WaitHandle.WaitOne(waitMs)) token.ThrowIfCancellationRequested();
            }
        }

        private void Record(int index, long round, string group, Segment step, BoardSample point, double load, double time,
            string motionState = null, string stageNotice = null)
        {
            var reading = new BoardReading(point, config, load);
            double elapsed = clock.Elapsed.TotalSeconds;
            double target = motionState == "Dwell" ? 0 : step.Offset;
            var sample = new RunSample {
                Segment = index, LocalTime = time, PlannedTime = time, GroupName = group, Iteration = round,
                Target = target, Speed = reading.SpeedRpm, Measured = reading.SpeedRpm, MotionState = motionState ?? point.Stage.ToString(),
                MeasurementTime = reading.SpeedRpm.HasValue ? (double?)Math.Max(0, elapsed - point.MotorAgeMs / 1000.0) : null,
                SentTarget = target, PeriodSeconds = 0
            };
            sink.Record("sample", round, sample, step, "", "", board: reading);
            sink.Publish(new RunProgress {
                Round = round, Segment = index + 1, SegmentTime = time, SegmentDuration = step.Duration,
                Target = target, Planned = time, Elapsed = elapsed, Samples = ++samples,
                Measured = sample.Measured, TrackingError = sample.TrackingError, HasSentTarget = true,
                MotionState = sample.MotionState, Board = reading, Notice = stageNotice ?? BoardStageText.Name(point.Stage)
            });
        }
    }

    internal static class BoardStageText
    {
        public static string Name(BoardStage stage)
        {
            switch (stage)
            {
                case BoardStage.SpinUp: return "起转";
                case BoardStage.Stabilizing: return "稳速";
                case BoardStage.Loading: return "加载";
                case BoardStage.Holding: return "保持";
                case BoardStage.Unloading: return "卸载";
                case BoardStage.Stopping: return "停机确认";
                case BoardStage.Complete: return "完成";
                case BoardStage.FaultLatched: return "故障锁存";
                default: return "待机";
            }
        }
    }
}
