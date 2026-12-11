using System;
using System.Diagnostics;
using System.Threading;

namespace MotorWorkbench
{
    internal sealed class SineStallRun
    {
        readonly object gate;
        readonly RunProgress progress;
        readonly ModernRunJournal journal;
        readonly StageBudget budget;

        internal SineStallRun(object gate, RunProgress progress, ModernRunJournal journal, StageBudget budget)
        {
            this.gate = gate;
            this.progress = progress;
            this.journal = journal;
            this.budget = budget;
        }

        static void SendPosition(H723Connection board,uint owner,double angle,double speed,double current,ushort voltage)
        {
            board.Send(owner,new H723Setpoint {
                Mode=H723Mode.Position,AngleDegrees=angle,SpeedLimitRpm=speed,
                CurrentA=current,BrakeDirect=true,BrakeDirectMv=voltage
            });
        }

        internal SineStallCalibration AcquireSineStallStiffness(H723Connection board, uint owner, TrialSineStallPlan sp, BoardV2Params settings,
            Stopwatch clock, double start, double baseTime, bool addToTotal, int stepIndex, int round, CancellationToken token)
        {
            double startingTotal;
            double maxA = Math.Min(sp.MaxCurrentA,settings.MotorLimitMilliA/1000.0);
            const double PreLockS = 0.60;
            const double HoldConfirmS = 0.25;
            double anchorDeg = board.InitialAngleDegrees();
            double cmdAngleDeg = anchorDeg;

            lock (gate)
            {
                startingTotal = progress.TotalS;
                progress.LockStage = "CalibratingLoad";
                progress.TargetNm = sp.PeakNm;
                progress.LockedV = sp.LockMv / 1000.0;
                progress.LockTimeoutS = null;
                progress.LockElapsedS = 0;
                progress.Message = string.Format("正弦堵转准备中 · 抱闸稳压 {0:F1} V…", sp.LockMv / 1000.0);
            }

            Action<double> advance=elapsedSeconds=>{
                lock (gate)
                {
                    progress.LockElapsedS=elapsedSeconds;
                    progress.ElapsedS=baseTime+elapsedSeconds;
                    if (addToTotal && startingTotal>=0) progress.TotalS=startingTotal+elapsedSeconds;
                }
            };
            // Both flanks use the same dwell, sampling and publication rules.
            Action<int,Action<double,double>> holdPeak=(sign,accept)=>{
                double began=clock.Elapsed.TotalSeconds;
                foreach (double tick in TrialScheduler.Ticks(board,clock,token))
                {
                    if (tick-began>=HoldConfirmS) break;
                    budget.CheckPreparation(tick);
                    SendPosition(board,owner,cmdAngleDeg,4,maxA,sp.LockMv);
                    var feedback=board.Latest;
                    if (feedback.HasValue)
                    {
                        double torque=feedback.Value.TorqueMilliNm/1000.0;
                        if (Math.Abs(torque)>sp.SeekTripNm)
                            throw new InvalidOperationException("寻峰保持扭矩 "+torque+" N·m 超过 "+sp.SeekTripNm+" N·m");
                        if (feedback.Value.AngleAgeMs<=250 && sign*torque>sp.PeakNm*.65)
                            accept(feedback.Value.AngleMilliDegrees/1000.0,torque);
                        var row=ModernRunJournal.ToSample(feedback.Value,baseTime+tick-start,sign*sp.PeakNm,cmdAngleDeg-anchorDeg,stepIndex,round);
                        row.stage="AutoLoad";
                        journal.Publish(row,true);
                    }
                    advance(tick-start);
                }
            };

            // Phase 1: Pre-lock magnetic powder brake for 0.60 s while holding current shaft angle stationary
            foreach (double now in TrialScheduler.Ticks(board,clock,token))
            {
                budget.CheckPreparation(now);
                double elapsed = now - start;
                if (elapsed >= PreLockS) break;
                SendPosition(board,owner,anchorDeg,3.0,maxA,sp.LockMv);
                var sample = board.Latest;
                if (sample.HasValue)
                {
                    var dto = ModernRunJournal.ToSample(sample.Value, baseTime + elapsed, 0, 0, stepIndex, round);
                    dto.stage = "AutoLoad";
                    journal.Publish(dto, true);
                }
                advance(elapsed);
            }

            var posUnload=new SineStallCalibration.UnloadingCurve();
            var negUnload=new SineStallCalibration.UnloadingCurve();
            PeakSearch positive=null, negative=null;
            for (int side=0; side<2; side++)
            {
                var search=new PeakSearch(sp,anchorDeg,maxA,positive);
                if (side==0) positive=search; else negative=search;
                lock (gate) progress.Message=string.Format("正弦堵转双向辨识 ({0}/2) · 寻峰 {1:F2} N·m",side+1,search.Target);
                double last=clock.Elapsed.TotalSeconds;
                uint? lastTorqueTick=null;
                foreach (double now in TrialScheduler.Ticks(board,clock,token))
                {
                    budget.CheckPreparation(now);
                    var sample=board.Latest;
                    double torque=0;
                    double? angle=null;
                    if (sample.HasValue)
                    {
                        var value=sample.Value;
                        torque=value.TorqueMilliNm/1000.0;
                        if (value.AngleAgeMs<=250) angle=value.AngleMilliDegrees/1000.0;
                        if (side==1 && angle.HasValue && value.TorqueAgeMs<=250)
                            posUnload.Observe(torque,angle.Value,sp.PeakNm,1);
                        uint stamp=unchecked(value.TickMs-value.TorqueAgeMs);
                        bool fresh=value.TorqueAgeMs<=250 && (!lastTorqueTick.HasValue || (int)unchecked(stamp-lastTorqueTick.Value)>0);
                        if (fresh) lastTorqueTick=stamp;
                        if (search.Observe(now,cmdAngleDeg,angle,torque,value.MotorCurrentMilliA/1000.0,value.SpeedMilliRpm/1000.0,fresh))
                            break;
                    }
                    double speed;
                    cmdAngleDeg=search.Advance(cmdAngleDeg,angle,torque,now-last,out speed);
                    last=now;
                    SendPosition(board,owner,cmdAngleDeg,speed,maxA,sp.LockMv);
                    if (sample.HasValue)
                    {
                        var dto=ModernRunJournal.ToSample(sample.Value,baseTime+now-start,search.Target,cmdAngleDeg-anchorDeg,stepIndex,round);
                        dto.stage="AutoLoad";
                        journal.Publish(dto,true);
                    }
                    advance(now-start);
                }
                holdPeak(side==0?1:-1,search.RecordPeak);
            }
            double posContactDeg=positive.Contact, negContactDeg=negative.Contact;
            double kPos=positive.Stiffness, kNeg=negative.Stiffness;
            if (negContactDeg > posContactDeg)
            {
                double mid = 0.5 * (posContactDeg + negContactDeg);
                posContactDeg = negContactDeg = mid;
            }
            double centerDeg = 0.5 * (posContactDeg + negContactDeg);
            double returnStartDeg = cmdAngleDeg;
            double avgK = 0.5 * (kPos + kNeg);

            double[] posTqTable, posAngTable, negTqTable, negAngTable;
            positive.Table(posContactDeg,out posTqTable,out posAngTable);
            negative.Table(negContactDeg,out negTqTable,out negAngTable);

            lock (gate)
            {
                progress.Message = string.Format("双向辨识完成（K+={0:F1} / K-={1:F1} N·m/° · 行程 +{2:F1}°/-{3:F1}°）· 回中启动正弦…",
                    kPos, kNeg, Math.Max(0, positive.PeakAngle - posContactDeg), Math.Max(0, negContactDeg - negative.PeakAngle));
            }

            double retStart = clock.Elapsed.TotalSeconds;
            double returnDist = Math.Abs(centerDeg - returnStartDeg);
            double centerGlideS = Math.Max(.55,returnDist/40.0);
            double centerSpeedRpm = SineStallCalibration.Clamp(returnDist / centerGlideS / 6.0 * 2.2 + 4.0, 6.0, 45.0);
            foreach (double now in TrialScheduler.Ticks(board,clock,token))
            {
                budget.CheckPreparation(now);
                double phaseT = now - retStart;
                if (phaseT >= centerGlideS) break;
                double u = SineStallCalibration.Clamp(phaseT / centerGlideS, 0.0, 1.0);
                cmdAngleDeg = returnStartDeg + (centerDeg - returnStartDeg) * u;
                SendPosition(board,owner,cmdAngleDeg,centerSpeedRpm,maxA,sp.LockMv);
                var sample = board.Latest;
                double elapsed = now - start;
                if (sample.HasValue)
                {
                    if (sample.Value.AngleAgeMs<=250 && sample.Value.TorqueAgeMs<=250)
                        negUnload.Observe(sample.Value.TorqueMilliNm/1000.0,sample.Value.AngleMilliDegrees/1000.0,sp.PeakNm,-1);
                    var dto = ModernRunJournal.ToSample(sample.Value, baseTime + elapsed, -sp.PeakNm * (1.0 - u), cmdAngleDeg - anchorDeg, stepIndex, round);
                    dto.stage = "AutoLoad";
                    journal.Publish(dto, true);
                }
                advance(elapsed);
            }

            return new SineStallCalibration
            {
                PosUnload=posUnload, NegUnload=negUnload,
                StiffnessNmPerDeg = avgK,
                PosStiffnessNmPerDeg = kPos,
                NegStiffnessNmPerDeg = kNeg,
                PosContactDeg = posContactDeg,
                NegContactDeg = negContactDeg,
                AnchorAngleDeg = anchorDeg,
                CmdAngleDeg = centerDeg,
                TrimPosDeg = 0,
                TrimNegDeg = 0,
                PosTqTable = posTqTable,
                PosAngTable = posAngTable,
                NegTqTable = negTqTable,
                NegAngTable = negAngTable
            };
        }

        internal void ExecuteSineStallStep(H723Connection board, uint owner, TrialSineStallPlan sp, SineStallCalibration cal,
            BoardV2Params settings, double duration, Stopwatch clock, double baseTime, int stepIndex, int round, CancellationToken token)
        {
            double start = clock.Elapsed.TotalSeconds;
            double lastLoopT = start;
            double maxA = Math.Min(sp.MaxCurrentA,settings.MotorLimitMilliA/1000.0);
            double tripNm = sp.RunTripNm;
            foreach (double now in TrialScheduler.Ticks(board,clock,token))
            {
                double elapsed = now - start;
                if (elapsed >= duration) break;
                double dt = SineStallCalibration.Clamp(now - lastLoopT, 0.002, 0.05);
                lastLoopT = now;

                var sample = board.Latest;
                double tq = sample.HasValue ? sample.Value.TorqueMilliNm / 1000.0 : 0;

                if (sample.HasValue)
                {
                    if (Math.Abs(tq) > tripNm)
                        throw new InvalidOperationException(string.Format("正弦堵转运行超矩保护（实测 {0:F2} N·m > 阈值 {1:F1} N·m），已立即停机。", tq, tripNm));
                    if (sp.LockMv > 0 && sample.Value.DacCommandMilliV == 0)
                        throw new InvalidOperationException("正弦堵转期间 OUT1 抱死电压意外归零，已停止试验。");
                }

                double targetNm,spdRpm;
                double cmdAngleDeg=cal.Next(sp,elapsed,dt,sample.HasValue?(double?)tq:null,out targetNm,out spdRpm);
                SendPosition(board,owner,cmdAngleDeg,spdRpm,maxA,sp.LockMv);

                if (sample.HasValue)
                {
                    var dto = ModernRunJournal.ToSample(sample.Value, baseTime + elapsed, targetNm, cmdAngleDeg - cal.AnchorAngleDeg, stepIndex, round);
                    dto.stage = "Executing";
                    dto.lockedBrakeV = sp.LockMv / 1000.0;
                    journal.Publish(dto, true);
                }
                lock (gate) progress.ElapsedS = baseTime + elapsed;
            }
        }
    }
}
