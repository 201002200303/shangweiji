using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace MotorWorkbench
{
    internal sealed class ModernTrialExecutor : TrialRun
    {
        readonly CompiledTrialPlan plan;
        readonly Dictionary<string,object> criteria;
        internal ModernTrialExecutor(Dictionary<string,object> request, bool package,Dictionary<string,object> fixture=null)
        {
            inputRecord = request;
            Bench=fixture;
            plan = TrialPlanCompiler.Compile(request,false,fixture);
            Preview = plan.PreviewOnly;
            if (package)
            {

                object value;
                request.TryGetValue("stability",out value);
                criteria = value as Dictionary<string,object>;
            }
            progress = new RunProgress
            {
                TotalS = plan.TotalS,
                GroupName = plan.Groups[0].Name,
                StepName = plan.Groups[0].Steps[0].Name,
                Message = Preview ? "离线演练准备中" : "闭环试验准备中"
            };
        }

        string runningMessage;

        internal override LimitReview Review(H723Connection board, BoardV2Params settings)
        {
            return LimitReview.Inspect(plan, board, settings,Envelope);
        }

        protected override string Analyze(string directory)
        {
            return SegmentAnalysis.Save(directory,journal,plan,criteria);
        }

        protected override string Execute(BoardActivityCoordinator.Lease lease, H723Connection board, BoardV2Params settings)
        {
            runningMessage = Preview ? "离线演练运行中" : board.IsVirtual ? "虚拟板闭环试验运行中" : "实机闭环试验运行中";
            lock (gate) progress.Message=runningMessage;
            uint owner = lease.BeginRun(board);
            var token = lease.Token;
            var clock = Stopwatch.StartNew();
            int maxTorqueAgeMs = AutoLoadController.MaxTorqueAge(settings);
            int stepIndex = 0;
            double baseTime = 0;

            foreach (var visit in TrialScheduler.Visits(plan, () => clock.Elapsed.TotalSeconds, token))
            {
                var group = visit.Group;
                int globalRound = visit.GlobalRound;
                TrialAutoLoadPlan lastLoad = null;
                VoltageConfirmation lastFixed = null;
                ushort lastFixedMv = 0;
                ushort lockedMv = 0;
                TrialSineStallPlan lastSine = null;
                var budget = visit.Budget;
                var sine = new SineStallRun(gate, progress, journal, budget);
                SineStallCalibration sineStallCal = null;
                foreach (var scheduled in visit.Steps())
                {
                    var step = scheduled.Plan;
                    int round = scheduled.Round;
                    double duration = scheduled.Duration;
                    if (board.Capture != null) board.Capture.Event("step", new {
                    globalRound,groupRound=round,stepIndex,group=group.Name,step=step.Name,duration,
                    execution=step.Describe()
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
                    bool newLock = load != null && !load.CanReuse(lastLoad,settings);
                    var fixedOutput = load == null ? step.Confirmation : null;
                    ushort fixedMv = fixedOutput == null ? (ushort)0 : step.Evaluate(0,duration,0).Command.BrakeDirectMv;
                    bool continueFixed = fixedOutput != null && lastFixedMv == fixedMv &&
                        fixedOutput.CanContinue(lastFixed,board,owner,fixedMv,settings);
                    lastFixed = fixedOutput;
                    lastFixedMv = fixedMv;
                    if (sineStall != null)
                    {
                        lastLoad = null;
                        bool needSeek = sineStallCal == null || !sineStall.CanReuse(lastSine,settings);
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
                            lastSine = sineStall;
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
                    lastSine = null;
                    sineStallCal = null;
                    if (newLock)
                    {
                        double start = clock.Elapsed.TotalSeconds;
                        double capRem = budget.Remaining(start) - .005;
                        double timeout = load.TimeoutS>0?Math.Min(load.TimeoutS,capRem):capRem;
                        if (timeout <= 0 || timeout < Math.Max(load.MinimumS,load.StableMs*.001))
                            throw new InvalidOperationException("组合或全局剩余时长不足以完成自动定载，请增加运行时长。");
                        lockedMv = Seek(board, owner, load, settings, clock, start, baseTime, timeout, maxTorqueAgeMs,
                            group.RepeatPolicy != TrialRepeatPolicy.Duration && plan.GlobalRepeatPolicy != TrialRepeatPolicy.Duration,
                            stepIndex, round, token);
                        baseTime += clock.Elapsed.TotalSeconds - start;
                        duration = budget.Duration(step, clock.Elapsed.TotalSeconds);
                        if (duration <= TrialGroupPlan.MinimumRemainingS)
                            throw new InvalidOperationException("自动定载结束时剩余时长不足，已停止试验。");
                        lastLoad = load;
                    }
                    else if (load != null)
                    {
                        SetLocked(load.TargetNm, lockedMv, step.Name);
                    }
                    else
                    {
                        lastLoad = null;
                        ClearLock();
                    }

                    var monitor=step.Limits==null?null:new StallMonitor(step.Limits,step.MaxCurrentA);
                    if(step.Servo!=null || (step.Confirmation!=null && !continueFixed && (load==null || newLock || step.Confirmation.ConfirmOnReuse)))
                    {
                        double preparedAt=clock.Elapsed.TotalSeconds;
                        double remaining=budget.Remaining(preparedAt);
                        if(step.Servo!=null)
                            LockedAxis.Prepare(lease,board,owner,step.Servo,settings,monitor,remaining);
                        else
                        {
                            ushort voltage=step.Evaluate(0,duration,lockedMv).Command.BrakeDirectMv;
                            lock(gate) progress.Message="等待 OUT1 确认 · "+voltage+" mV";
                            step.Confirmation.Wait(board,owner,settings,load,voltage,remaining,token);
                            if(load!=null) SetLocked(load.TargetNm,lockedMv,step.Name);
                            else lock(gate) progress.Message=runningMessage;
                        }
                        double prepared=clock.Elapsed.TotalSeconds-preparedAt;
                        baseTime+=prepared;
                        if(group.RepeatPolicy!=TrialRepeatPolicy.Duration && plan.GlobalRepeatPolicy!=TrialRepeatPolicy.Duration)
                            lock(gate) if(progress.TotalS>=0) progress.TotalS+=prepared;
                        duration=budget.Duration(step,clock.Elapsed.TotalSeconds);
                        if(duration<=TrialGroupPlan.MinimumRemainingS) throw new InvalidOperationException("OUT1 确认后剩余时间不足。");
                    }
                    ExecuteStep(board, owner, step, duration, lockedMv, monitor, settings,
                        clock, baseTime, stepIndex, round, token);
                    stepIndex++;
                    baseTime += duration;
                }
            }
            return Preview ? "离线演练完成 · 可导出报告或切换实机运行" : board.IsVirtual ? "虚拟板试验完成" : "实机试验完成";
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
                progress.LockTimeoutS = double.IsInfinity(timeout)?(double?)null:timeout;
                progress.LockElapsedS = 0;
                progress.Message = string.Format("自动定载中（目标 {0:F2} N·m · 正在恒速寻压…）", load.TargetNm);
            }
            double current = load.EffectiveCurrent(settings);
            return AcquireLoad(board, owner, load, current, clock, start, baseTime, timeout,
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
                dto => {
                    lock (gate) progress.Message=dto.stage=="LowSlip" ? AutoLoadController.LowSlipReason : "自动定载中 · 正在恒速寻压";
                    journal.Publish(dto,true);
                });
        }

        internal static ushort AcquireLoad(H723Connection b, uint owner, TrialAutoLoadPlan plan, double currentA,
            Stopwatch clock, double startTime, double baseTime, double timeout, int maxTorqueAgeMs,
            int stepIndex, int round, CancellationToken token, Action<double> progress, Action<ModernSampleDto> publish)
        {
            var setpoint = new H723Setpoint {
                Mode = H723Mode.Speed, SpeedRpm = plan.SpeedRpm, CurrentA = currentA, BrakeNm = plan.TargetNm
            };
            var window=new AutoLoadController(plan,maxTorqueAgeMs);
            bool matches;
            long age;
            var baseline = b.Snapshot(owner,out matches,out age);
            uint? previousTick = matches ? baseline.Value.TickMs : (uint?)null;
            foreach (double now in TrialScheduler.Ticks(b,clock,token,b.FastForward))
            {
                double elapsed = b.FastForward ? now : now - startTime;
                if (elapsed > timeout) break;
                b.Send(owner, setpoint);
                progress(elapsed);

                var received = b.Snapshot(owner,out matches,out age);
                if (matches && (!previousTick.HasValue || unchecked((int)(received.Value.TickMs - previousTick.Value)) > 0))
                {
                    var sample = received.Value;
                    bool gap = plan.MaxGapMs>0 && previousTick.HasValue && unchecked(sample.TickMs - previousTick.Value) > plan.MaxGapMs;
                    previousTick = sample.TickMs;
                    if (sample.Stage == BoardStage.LiveTrack)
                    {
                        var dto = ModernRunJournal.ToSample(sample, baseTime + elapsed, plan.TargetNm, plan.SpeedRpm, stepIndex, round);
                        dto.stage = sample.LowSlip ? "LowSlip" : "AutoLoad";
                        publish(dto);
                        var voltage=window.Observe(sample,elapsed,gap,b.FastForward ? 0 : age);
                        if (voltage.HasValue) return voltage.Value;
                    }
                    else window.ResetWindow();
                }
            }

            throw new InvalidOperationException(string.Format("自动定载超时（{0:F2} s）。{1}", timeout, window.Diagnosis()));
        }

        void ExecuteStep(H723Connection board, uint owner, TrialStepPlan step, double duration, ushort lockedMv,
            StallMonitor monitor, BoardV2Params settings, Stopwatch clock, double baseTime, int stepIndex, int round, CancellationToken token)
        {
            double start = clock.Elapsed.TotalSeconds;
            long cursor=board.Cursor;
            var rows=new List<BoardSession.Observation>();
            uint? firstTick=null;
            double firstTime=0;
            double? positionAnchorDeg = step.MotorMode == H723Mode.Position ? board.InitialAngleDegrees() : (double?)null;
            var servo=step.Servo==null?null:new CurrentStallLoop(step.Servo,settings,monitor);
            bool first=true;
            foreach (double now in TrialScheduler.Ticks(board,clock,token))
            {
                double elapsed = first?0:now-start;
                first=false;
                if (elapsed >= duration) break;

                var point = step.Evaluate(elapsed, duration, lockedMv);
                var cmd = point.Command;
                if(servo!=null)
                {
                    bool matches;long delay;
                    var feedback=board.Snapshot(owner,out matches,out delay);
                    if(!matches||!feedback.HasValue)throw new InvalidOperationException("电流堵转反馈中断。");
                    cmd=servo.Demand(point.TargetTorqueNm,feedback.Value,board.FastForward?0:delay);
                }
                if (positionAnchorDeg.HasValue && cmd.Mode == H723Mode.Position)
                    cmd.AngleDegrees = positionAnchorDeg.Value + cmd.AngleDegrees;
                board.Send(owner, cmd);
                long receivedAt;
                board.ReadSince(ref cursor,rows,out receivedAt);
                foreach (var row in rows)
                {
                    var sample=row.Sample;
                    if (row.Owner!=owner || (step.AutoLoad!=null && sample.Stage!=BoardStage.LiveTrack)) continue;
                    if (!firstTick.HasValue) { firstTick=sample.TickMs; firstTime=elapsed; }
                    double at=firstTime+unchecked(sample.TickMs-firstTick.Value)*.001;
                    if(monitor!=null && servo==null) monitor.Check(sample,board.FastForward?0:receivedAt-row.ReceivedMs);
                    var dto = ModernRunJournal.ToSample(sample, baseTime + Math.Min(at,duration),
                        point.TargetTorqueNm, point.MotorValue, stepIndex, round);
                    dto.angleOrigin=positionAnchorDeg;
                    if(servo!=null){dto.motorCmd=cmd.CurrentA;dto.stage="CurrentStall";}
                    if (step.AutoLoad != null)
                    {
                        dto.stage="Executing";
                        dto.lockedBrakeV=lockedMv/1000.0;
                        if (sample.DacCommandMilliV == 0)
                            throw new InvalidOperationException("锁压执行期间 OUT1 意外归零，已停止试验。");
                    }
                    journal.Publish(dto, true);
                }
                lock (gate) progress.ElapsedS = baseTime + elapsed;
            }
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
                progress.Message = runningMessage;
            }
        }
    }
}
