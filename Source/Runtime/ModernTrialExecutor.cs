using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace MotorWorkbench
{
    internal sealed class ModernTrialExecutor
    {
        internal sealed class Progress
        {
            public double ElapsedS, TotalS, LockElapsedS;
            public int StepIndex, Round = 1, GlobalRound = 1, GroupRound = 1;
            public string GroupName = "", StepName = "", LockStage, Message;
            public double? LockedV, TargetNm, LockTimeoutS;

            public Progress Copy() { return (Progress)MemberwiseClone(); }
        }

        readonly object gate = new object();
        readonly CompiledTrialPlan plan;
        readonly ModernRunJournal journal;
        readonly Progress progress;

        public ModernTrialExecutor(CompiledTrialPlan plan, ModernRunJournal journal)
        {
            this.plan = plan;
            this.journal = journal;
            progress = new Progress
            {
                TotalS = plan.TotalS,
                GroupName = plan.Groups[0].Name,
                StepName = plan.Groups[0].Steps[0].Name,
                Message = RunningMessage
            };
        }

        public bool Preview { get { return plan.PreviewOnly; } }
        string RunningMessage { get { return Preview ? "离线演练运行中" : "实机闭环试验运行中"; } }

        public Progress Snapshot()
        {
            lock (gate) return progress.Copy();
        }

        public string Execute(BoardActivityCoordinator.Lease lease, H723Connection board)
        {
            var settings = board.ReadParams();
            if (board.Capture != null) board.Capture.Event("settings", settings);
            var limits = LimitReview.Inspect(plan, board, settings);
            if (board.Capture != null) board.Capture.Event("limits", limits);
            limits.Require();
            uint owner = lease.BeginRun(board);
            var token = lease.Token;
            var clock = Stopwatch.StartNew();
            int maxTorqueAgeMs = Math.Min(300, Math.Max(60, settings.DynPollMs * 2));
            int stepIndex = 0;
            double baseTime = 0;

            foreach (var visit in TrialScheduler.Visits(plan, () => clock.Elapsed.TotalSeconds, token))
            {
                var group = visit.Group;
                int globalRound = visit.GlobalRound;
                double? lastLockedTarget = null;
                ushort lockedMv = 0;
                double? lastSineStallPeakNm = null;
                ushort lastSineStallLockMv = 0;
                var budget = visit.Budget;
                var sine = new SineStallController(gate, progress, journal, budget);
                SineStallController.SineStallCalibration sineStallCal = null;
                foreach (var scheduled in visit.Steps())
                {
                    var step = scheduled.Plan;
                    int round = scheduled.Round;
                    double duration = scheduled.Duration;
                    if (board.Capture != null) board.Capture.Event("step", new {
                        globalRound, groupRound = round, stepIndex, group = group.Name, step = step.Name, duration
                    });
                    lock (gate)
                    {
                        progress.StepIndex = stepIndex;
                        progress.GlobalRound = globalRound;
                        progress.GroupRound = round;
                        journal.SetGlobalRound(globalRound);
                        progress.Round = plan.GlobalRepeatPolicy == TrialRepeatPolicy.Once ? round : globalRound;
                        progress.GroupName = group.Name;
                        progress.StepName = step.Name;
                    }

                    var load = step.AutoLoad;
                    var sineStall = step.SineStall;
                    bool newLock = load != null && (!lastLockedTarget.HasValue || Math.Abs(lastLockedTarget.Value - load.TargetNm) > .005 + 1e-9);
                    if (sineStall != null)
                    {
                        lastLockedTarget = null;
                        bool needSeek = sineStallCal == null || !lastSineStallPeakNm.HasValue ||
                            Math.Abs(lastSineStallPeakNm.Value - sineStall.PeakNm) > .01 ||
                            lastSineStallLockMv != sineStall.LockMv;
                        if (needSeek)
                        {
                            double start = clock.Elapsed.TotalSeconds;
                            sineStallCal = sine.AcquireSineStallStiffness(board, owner, sineStall, settings,
                                clock, start, baseTime,
                                group.RepeatPolicy != TrialRepeatPolicy.Duration && plan.GlobalRepeatPolicy != TrialRepeatPolicy.Duration,
                                stepIndex, round, token);
                            baseTime += clock.Elapsed.TotalSeconds - start;
                            duration = budget.Duration(step, clock.Elapsed.TotalSeconds);
                            if (duration <= TrialGroupPlan.MinimumRemainingS)
                                throw new InvalidOperationException("正弦堵转刚度辨识结束时剩余时长不足，已停止试验。");
                            lastSineStallPeakNm = sineStall.PeakNm;
                            lastSineStallLockMv = sineStall.LockMv;
                        }
                        lock (gate)
                        {
                            progress.LockStage = "Executing";
                            progress.TargetNm = sineStall.PeakNm;
                            progress.LockedV = sineStall.LockMv / 1000.0;
                            progress.Message = string.Format("正弦堵转运行中 · 刚度 {0:F2} N·m/°（±{1:F1} N·m · 周期 {2:F1}s）",
                                sineStallCal.StiffnessNmPerDeg, sineStall.PeakNm, sineStall.PeriodS);
                        }
                        sine.ExecuteSineStallStep(board, owner, sineStall, sineStallCal, settings, duration,
                            clock, baseTime, stepIndex, round, token);
                        stepIndex++;
                        baseTime += duration;
                        continue;
                    }
                    else if (newLock)
                    {
                        lastSineStallPeakNm = null;
                        sineStallCal = null;
                        double start = clock.Elapsed.TotalSeconds;
                        double capRem = budget.Remaining(start) - .005;
                        double timeout = Math.Min(load.TimeoutS, capRem);
                        if (timeout < .8)
                            throw new InvalidOperationException("组合或全局剩余时长不足以完成自动定载，请增加运行时长。");
                        lockedMv = Seek(board, owner, load, settings, clock, start, baseTime, timeout, maxTorqueAgeMs,
                            group.RepeatPolicy != TrialRepeatPolicy.Duration && plan.GlobalRepeatPolicy != TrialRepeatPolicy.Duration,
                            stepIndex, round, token);
                        baseTime += clock.Elapsed.TotalSeconds - start;
                        duration = budget.Duration(step, clock.Elapsed.TotalSeconds);
                        if (duration <= TrialGroupPlan.MinimumRemainingS)
                            throw new InvalidOperationException("自动定载结束时剩余时长不足，已停止试验。");
                        lastLockedTarget = load.TargetNm;
                    }
                    else if (load != null)
                    {
                        lastSineStallPeakNm = null;
                        sineStallCal = null;
                        SetLocked(load.TargetNm, lockedMv, step.Name);
                    }
                    else
                    {
                        lastLockedTarget = null;
                        lastSineStallPeakNm = null;
                        sineStallCal = null;
                        ClearLock();
                    }

                    ExecuteStep(board, owner, step, duration, lockedMv, newLock, settings.DacSlewMilliVPerS,
                        clock, baseTime, stepIndex, round, token);
                    stepIndex++;
                    baseTime += duration;
                }
            }
            return Preview ? "离线演练完成 · 可导出报告或切换实机运行" : "实机试验完成";
        }

        ushort Seek(H723Connection board, uint owner, TrialAutoLoadPlan load, BoardV2Params settings,
            Stopwatch clock, double start, double baseTime, double timeout, int maxTorqueAge,
            bool addToTotal, int stepIndex, int round, CancellationToken token)
        {
            double startingTotal;
            lock (gate)
            {
                startingTotal = progress.TotalS;
                progress.LockStage = "CalibratingLoad";
                progress.TargetNm = load.TargetNm;
                progress.LockedV = null;
                progress.LockTimeoutS = timeout;
                progress.LockElapsedS = 0;
                progress.Message = string.Format("自动定载中（目标 {0:F2} N·m · 正在恒速寻压…）", load.TargetNm);
            }
            double current = Math.Min(load.CurrentA, settings.MotorLimitMilliA / 1000.0);
            return AutoLoadController.AcquireLoad(board, owner, load, current, clock, start, baseTime, timeout,
                maxTorqueAge, stepIndex, round, token,
                elapsed =>
                {
                    lock (gate)
                    {
                        progress.LockElapsedS = elapsed;
                        progress.ElapsedS = baseTime + elapsed;
                        if (addToTotal && startingTotal >= 0) progress.TotalS = startingTotal + elapsed;
                    }
                },
                dto => journal.Publish(dto, true));
        }

        void ExecuteStep(H723Connection board, uint owner, TrialStepPlan step, double duration, ushort lockedMv,
            bool awaitingLock, uint slewPerS, Stopwatch clock, double baseTime, int stepIndex, int round, CancellationToken token)
        {
            double start = clock.Elapsed.TotalSeconds;
            var baseline = board.Latest;
            uint? lastTick = baseline.HasValue ? baseline.Value.TickMs : (uint?)null;
            double? positionAnchorDeg = step.MotorMode == H723Mode.Position ? board.InitialAngleDegrees() : (double?)null;
            double slewSeconds = slewPerS == 0 || !baseline.HasValue ? 0 :
                Math.Abs(baseline.Value.DacCommandMilliV - lockedMv) / (double)slewPerS;
            double deadline = start + slewSeconds + .3;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                double elapsed = clock.Elapsed.TotalSeconds - start;
                if (elapsed >= duration) break;

                var point = step.Evaluate(elapsed, duration, lockedMv);
                var cmd = point.Command;
                if (positionAnchorDeg.HasValue && cmd.Mode == H723Mode.Position)
                    cmd.AngleDegrees = positionAnchorDeg.Value + cmd.AngleDegrees;
                board.Send(owner, cmd);
                var sample = board.Latest;
                if (sample.HasValue && (step.AutoLoad == null ||
                    (sample.Value.Stage == BoardStage.LiveTrack && sample.Value.TickMs != lastTick)))
                {
                    var dto = ModernRunJournal.ToSample(sample.Value, baseTime + elapsed,
                        point.TargetTorqueNm, point.MotorValue, stepIndex, round);
                    if (step.SineStall != null)
                    {
                        dto.stage = "Executing";
                        dto.lockedBrakeV = step.SineStall.LockMv / 1000.0;
                    }
                    else if (step.AutoLoad != null)
                    {
                        lastTick = sample.Value.TickMs;
                        if (awaitingLock && sample.Value.DacCommandMilliV == lockedMv)
                        {
                            awaitingLock = false;
                            SetLocked(step.AutoLoad.TargetNm, lockedMv, step.Name);
                        }
                        dto.stage = awaitingLock ? "AutoLoad" : "Executing";
                        if (!awaitingLock) dto.lockedBrakeV = lockedMv / 1000.0;
                        if (sample.Value.DacCommandMilliV == 0)
                            throw new InvalidOperationException("锁压执行期间 OUT1 意外归零，已停止试验。");
                    }
                    journal.Publish(dto, true);
                }
                lock (gate) progress.ElapsedS = baseTime + elapsed;
                if (awaitingLock && clock.Elapsed.TotalSeconds >= deadline) break;
                token.WaitHandle.WaitOne(board.PeriodMs);
            }
            if (awaitingLock)
                throw new InvalidOperationException("锁压执行期间未收到与锁定电压一致的 OUT1 指令反馈，已停止试验。");
        }

        void SetLocked(double target, ushort mv, string waveform)
        {
            lock (gate)
            {
                progress.LockStage = "Executing";
                progress.LockElapsedS = 0;
                progress.LockTimeoutS = null;
                progress.TargetNm = target;
                progress.LockedV = mv / 1000.0;
                progress.Message = string.Format("已锁定 {0:F2} N·m @ {1:F2} V · 正在运行 {2}", target, progress.LockedV, waveform);
            }
        }

        void ClearLock()
        {
            lock (gate)
            {
                if (progress.LockStage == null) return;
                progress.LockStage = null;
                progress.LockElapsedS = 0;
                progress.TargetNm = progress.LockedV = progress.LockTimeoutS = null;
                progress.Message = RunningMessage;
            }
        }
    }
}
