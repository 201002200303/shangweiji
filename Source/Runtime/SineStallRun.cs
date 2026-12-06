using System;
using System.Collections.Generic;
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

        internal SineStallCalibration AcquireSineStallStiffness(H723Connection board, uint owner, TrialSineStallPlan sp, BoardV2Params settings,
            Stopwatch clock, double start, double baseTime, bool addToTotal, int stepIndex, int round, CancellationToken token)
        {
            double startingTotal;
            double maxA = Math.Max(0.2, Math.Min(Math.Min(sp.MaxCurrentA, 409.5), settings.MotorLimitMilliA / 1000.0));
            const double PreLockS = 0.60;
            const double HoldConfirmS = 0.25;
            double speedScale = SineStallCalibration.Clamp(sp.RampAps / 1.5, 0.5, 4.0);
            double sampleStepNm = Math.Max(0.15, sp.PeakNm * 0.015);
            double progressStepNm = Math.Max(0.4, sp.PeakNm * 0.008);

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

            // Phase 1: Pre-lock magnetic powder brake for 0.60 s while holding current shaft angle stationary
            foreach (double now in TrialScheduler.Ticks(board,clock,token))
            {
                budget.CheckPreparation(now);
                double elapsed = now - start;
                if (elapsed >= PreLockS) break;
                board.Send(owner, new H723Setpoint
                {
                    Mode = H723Mode.Position,
                    AngleDegrees = anchorDeg,
                    SpeedLimitRpm = 3.0,
                    CurrentA = maxA,
                    BrakeDirect = true,
                    BrakeDirectMv = sp.LockMv
                });
                var sample = board.Latest;
                if (sample.HasValue)
                {
                    var dto = ModernRunJournal.ToSample(sample.Value, baseTime + elapsed, 0, 0, stepIndex, round);
                    dto.stage = "AutoLoad";
                    journal.Publish(dto, true);
                }
                lock (gate)
                {
                    progress.LockElapsedS = elapsed;
                    progress.ElapsedS = baseTime + elapsed;
                    if (addToTotal && startingTotal >= 0) progress.TotalS = startingTotal + elapsed;
                }
            }

            // Phase 2: Positive flank nonlinear curve & tooth-wall calibration (+PeakNm, no timeout, no slip cutoff, adaptive unrestricted speed)
            double seekStart = clock.Elapsed.TotalSeconds;
            double lastLoopT = seekStart;
            double maxObservedNm = 0;
            double posSatStart = -1;
            double revStart = -1;
            double revThreshNm = Math.Max(2.0, 0.15 * sp.PeakNm);
            double tripNm = sp.PeakNm * 1.30 + 3.0;
            bool hasPosLow = false;
            double posThetaLow = anchorDeg, posTqLow = 0;
            double posSlopeRefAng = anchorDeg, posSlopeRefTq = 0;
            bool hasPosSlopeRef = false;
            double localPosK = 0;
            double kPos = 10.0;
            double posPeakDeg = anchorDeg, posPeakTq = sp.PeakNm;
            double lastPosTableTq = 0;
            var posCurveRaw = new List<KeyValuePair<double, double>>();
            bool foundPos = false;

            lock (gate)
            {
                progress.Message = string.Format("正弦堵转双向辨识 (1/2) · 校验正峰 +{0:F1} N·m…", sp.PeakNm);
            }

            foreach (double now in TrialScheduler.Ticks(board,clock,token))
            {
                budget.CheckPreparation(now);
                double dt = SineStallCalibration.Clamp(now - lastLoopT, 0.002, 0.05);
                lastLoopT = now;
                double elapsed = now - start;

                var sample = board.Latest;
                double tq = 0;
                double measAngleDeg = cmdAngleDeg;
                bool hasSample = sample.HasValue;
                bool hasAngle = hasSample && sample.Value.AngleAgeMs <= 250;
                if (hasSample)
                {
                    tq = sample.Value.TorqueMilliNm / 1000.0;
                    if (hasAngle) measAngleDeg = sample.Value.AngleMilliDegrees / 1000.0;
                    if (tq > maxObservedNm + progressStepNm)
                    {
                        maxObservedNm = tq;
                        posSatStart = -1;
                    }
                    else if (tq > maxObservedNm)
                    {
                        maxObservedNm = tq;
                    }

                    if (Math.Abs(tq) > tripNm)
                        throw new InvalidOperationException(string.Format("正弦堵转刚度辨识超矩保护（实测 {0:F2} N·m > 阈值 {1:F1} N·m），已立即停机。", tq, tripNm));

                    if (cmdAngleDeg - anchorDeg > 2.0 && tq < -revThreshNm)
                    {
                        if (revStart < 0) revStart = now;
                        else if (now - revStart >= 0.15)
                            throw new InvalidOperationException(string.Format(
                                "正弦堵转寻峰中止：扭矩方向与电机正向相反（实测 {0:F2} N·m），请先在「标定向导」或「设备与安全」将 DYN-200 扭矩方向切换为反向 (-1)。", tq));
                    }
                    else revStart = -1;

                    // Current-ceiling stall check: only trips if hitting maxA with zero speed & no torque progress for 3.5 s
                    double phaseA = Math.Abs(sample.Value.MotorCurrentMilliA) / 1000.0;
                    double speedRpm = Math.Abs(sample.Value.SpeedMilliRpm) / 1000.0;
                    if (phaseA >= maxA * 0.95 && speedRpm < 0.3 && maxObservedNm < sp.PeakNm * 0.94)
                    {
                        if (posSatStart < 0) posSatStart = now;
                        else if (now - posSatStart >= 3.5)
                            throw new InvalidOperationException(string.Format(
                                "正弦堵转正向寻峰受限：相电流已持续触及上限 {0:F1} A，最高实测 {1:F2} N·m（目标 +{2:F1} N·m），请提高相电流上限。",
                                maxA, maxObservedNm, sp.PeakNm));
                    }
                    else posSatStart = -1;

                    // Online sliding local stiffness estimator + monotone curve recorder
                    if (hasAngle && tq > 0)
                    {
                        if (!hasPosSlopeRef && tq >= sp.PeakNm * 0.04)
                        {
                            hasPosSlopeRef = true;
                            posSlopeRefAng = measAngleDeg;
                            posSlopeRefTq = tq;
                        }
                        else if (hasPosSlopeRef && (measAngleDeg - posSlopeRefAng >= 0.35) && (tq - posSlopeRefTq >= Math.Max(0.3, sp.PeakNm * 0.02)))
                        {
                            double slope = SineStallCalibration.Clamp((tq - posSlopeRefTq) / (measAngleDeg - posSlopeRefAng), 0.3, 200.0);
                            localPosK = localPosK <= 0 ? slope : localPosK + 0.35 * (slope - localPosK);
                            posSlopeRefAng = measAngleDeg;
                            posSlopeRefTq = tq;
                        }
                        if (tq >= lastPosTableTq + sampleStepNm)
                        {
                            posCurveRaw.Add(new KeyValuePair<double, double>(tq, measAngleDeg));
                            lastPosTableTq = tq;
                        }
                    }

                    if (!hasPosLow && tq >= sp.PeakNm * 0.25)
                    {
                        hasPosLow = true;
                        posThetaLow = measAngleDeg;
                        posTqLow = tq;
                    }

                    if (tq >= sp.PeakNm * 0.96)
                    {
                        posPeakDeg = measAngleDeg;
                        posPeakTq = tq;
                        if (hasPosLow && (measAngleDeg - posThetaLow) > 0.12)
                            kPos = SineStallCalibration.Clamp((tq - posTqLow) / (measAngleDeg - posThetaLow), 0.3, 200.0);
                        else if (localPosK > 0)
                            kPos = SineStallCalibration.Clamp(localPosK, 0.3, 200.0);
                        foundPos = true;
                        break;
                    }
                }

                double rateDegS;
                if (!hasSample || tq < sp.PeakNm * 0.06)
                {
                    rateDegS = SineStallCalibration.Clamp(18.0 * speedScale, 12.0, 90.0);
                }
                else
                {
                    double remainFrac = SineStallCalibration.Clamp((sp.PeakNm - tq) / sp.PeakNm, 0.08, 1.0);
                    double targetRampNmS = sp.PeakNm * SineStallCalibration.Clamp(0.55 * remainFrac, 0.12, 0.55) * speedScale;
                    double effK = localPosK > 0.2 ? localPosK : Math.Max(1.0, sp.PeakNm / 25.0);
                    rateDegS = SineStallCalibration.Clamp(targetRampNmS / effK, 0.5, 90.0);
                }

                cmdAngleDeg += rateDegS * dt;
                if (hasAngle)
                {
                    double maxLead = SineStallCalibration.Clamp(rateDegS * 0.28 + 1.8, 2.0, 15.0);
                    cmdAngleDeg = SineStallCalibration.Clamp(cmdAngleDeg, measAngleDeg - maxLead, measAngleDeg + maxLead);
                }

                board.Send(owner, new H723Setpoint
                {
                    Mode = H723Mode.Position,
                    AngleDegrees = cmdAngleDeg,
                    SpeedLimitRpm = SineStallCalibration.Clamp(rateDegS / 6.0 * 2.5 + 4.0, 4.0, 60.0),
                    CurrentA = maxA,
                    BrakeDirect = true,
                    BrakeDirectMv = sp.LockMv
                });

                if (hasSample)
                {
                    var dto = ModernRunJournal.ToSample(sample.Value, baseTime + elapsed, sp.PeakNm, cmdAngleDeg - anchorDeg, stepIndex, round);
                    dto.stage = "AutoLoad";
                    journal.Publish(dto, true);
                }
                lock (gate)
                {
                    progress.LockElapsedS = elapsed;
                    progress.ElapsedS = baseTime + elapsed;
                    if (addToTotal && startingTotal >= 0) progress.TotalS = startingTotal + elapsed;
                }
            }

            if (!foundPos)
                throw new InvalidOperationException("正弦堵转正向辨识失败，未达到目标峰值扭矩。");

            // Settle +PeakNm for 0.25 s to capture exact static posPeakDeg & posPeakTq
            double posHoldStart = clock.Elapsed.TotalSeconds;
            foreach (double now in TrialScheduler.Ticks(board,clock,token))
            {
                if (now - posHoldStart >= HoldConfirmS) break;
                budget.CheckPreparation(now);
                double elapsed = now - start;
                board.Send(owner, new H723Setpoint
                {
                    Mode = H723Mode.Position,
                    AngleDegrees = cmdAngleDeg,
                    SpeedLimitRpm = 4.0,
                    CurrentA = maxA,
                    BrakeDirect = true,
                    BrakeDirectMv = sp.LockMv
                });
                var sample = board.Latest;
                if (sample.HasValue)
                {
                    double tq = sample.Value.TorqueMilliNm / 1000.0;
                    if (sample.Value.AngleAgeMs <= 250 && tq > sp.PeakNm * 0.65)
                    {
                        posPeakDeg = sample.Value.AngleMilliDegrees / 1000.0;
                        posPeakTq = tq;
                        if (hasPosLow && (posPeakDeg - posThetaLow) > 0.12)
                            kPos = SineStallCalibration.Clamp((posPeakTq - posTqLow) / (posPeakDeg - posThetaLow), 0.3, 200.0);
                    }
                    var dto = ModernRunJournal.ToSample(sample.Value, baseTime + elapsed, sp.PeakNm, cmdAngleDeg - anchorDeg, stepIndex, round);
                    dto.stage = "AutoLoad";
                    journal.Publish(dto, true);
                }
                lock (gate)
                {
                    progress.LockElapsedS = elapsed;
                    progress.ElapsedS = baseTime + elapsed;
                    if (addToTotal && startingTotal >= 0) progress.TotalS = startingTotal + elapsed;
                }
            }
            double posContactDeg = posCurveRaw.Count > 0 ? posCurveRaw[0].Value - posCurveRaw[0].Key / Math.Max(0.3, kPos) : (posPeakDeg - posPeakTq / kPos);

            // Phase 3: Negative flank nonlinear curve & tooth-wall calibration (-PeakNm, no timeout, adaptive unrestricted speed)
            lock (gate)
            {
                progress.Message = string.Format("正弦堵转双向辨识 (2/2) · 校验负峰 -{0:F1} N·m（正向刚度 {1:F1} N·m/°）…", sp.PeakNm, kPos);
            }
            double negStart = clock.Elapsed.TotalSeconds;
            lastLoopT = negStart;
            bool hasNegLow = false;
            double negThetaLow = posContactDeg, negTqLow = 0;
            double negSlopeRefAng = posContactDeg, negSlopeRefTq = 0;
            bool hasNegSlopeRef = false;
            double localNegK = 0;
            double kNeg = kPos;
            double negPeakDeg = posContactDeg, negPeakTq = -sp.PeakNm;
            double minObservedNm = 0;
            bool crossedZeroNeg = false;
            double negSatStart = -1;
            double lastNegTableTq = 0;
            var negCurveRaw = new List<KeyValuePair<double, double>>();
            bool foundNeg = false;
            double posStrokeEst = Math.Max(5.0, posPeakDeg - anchorDeg);

            foreach (double now in TrialScheduler.Ticks(board,clock,token))
            {
                budget.CheckPreparation(now);
                double dt = SineStallCalibration.Clamp(now - lastLoopT, 0.002, 0.05);
                lastLoopT = now;
                double elapsed = now - start;

                var sample = board.Latest;
                bool hasSample = sample.HasValue;
                bool hasAngle = hasSample && sample.Value.AngleAgeMs <= 250;
                double tq = hasSample ? sample.Value.TorqueMilliNm / 1000.0 : 0;
                double measAngleDeg = hasAngle ? sample.Value.AngleMilliDegrees / 1000.0 : cmdAngleDeg;

                if (hasSample)
                {
                    if (!crossedZeroNeg && tq <= 0)
                    {
                        crossedZeroNeg = true;
                    }
                    if (tq < minObservedNm - progressStepNm)
                    {
                        minObservedNm = tq;
                        negSatStart = -1;
                    }
                    else if (tq < minObservedNm)
                    {
                        minObservedNm = tq;
                    }

                    if (Math.Abs(tq) > tripNm)
                        throw new InvalidOperationException(string.Format("正弦堵转负向辨识超矩保护（实测 {0:F2} N·m > 阈值 {1:F1} N·m），已立即停机。", tq, tripNm));

                    double phaseA = Math.Abs(sample.Value.MotorCurrentMilliA) / 1000.0;
                    double speedRpm = Math.Abs(sample.Value.SpeedMilliRpm) / 1000.0;
                    if (crossedZeroNeg && phaseA >= maxA * 0.95 && speedRpm < 0.3 && Math.Abs(minObservedNm) < sp.PeakNm * 0.94)
                    {
                        if (negSatStart < 0) negSatStart = now;
                        else if (now - negSatStart >= 3.5)
                            throw new InvalidOperationException(string.Format(
                                "正弦堵转负向寻峰受限：相电流已持续触及上限 {0:F1} A，最低实测 {1:F2} N·m（目标 -{2:F1} N·m），请提高相电流上限。",
                                maxA, minObservedNm, sp.PeakNm));
                    }
                    else negSatStart = -1;

                    // Online sliding local stiffness estimator + monotone negative curve recorder
                    if (hasAngle && tq < 0)
                    {
                        double absTq = -tq;
                        if (!hasNegSlopeRef && absTq >= sp.PeakNm * 0.04)
                        {
                            hasNegSlopeRef = true;
                            negSlopeRefAng = measAngleDeg;
                            negSlopeRefTq = absTq;
                        }
                        else if (hasNegSlopeRef && (negSlopeRefAng - measAngleDeg >= 0.35) && (absTq - negSlopeRefTq >= Math.Max(0.3, sp.PeakNm * 0.02)))
                        {
                            double slope = SineStallCalibration.Clamp((absTq - negSlopeRefTq) / (negSlopeRefAng - measAngleDeg), 0.3, 200.0);
                            localNegK = localNegK <= 0 ? slope : localNegK + 0.35 * (slope - localNegK);
                            negSlopeRefAng = measAngleDeg;
                            negSlopeRefTq = absTq;
                        }
                        if (absTq >= lastNegTableTq + sampleStepNm)
                        {
                            negCurveRaw.Add(new KeyValuePair<double, double>(absTq, measAngleDeg));
                            lastNegTableTq = absTq;
                        }
                    }

                    if (!hasNegLow && tq <= -sp.PeakNm * 0.25)
                    {
                        hasNegLow = true;
                        negThetaLow = measAngleDeg;
                        negTqLow = tq;
                    }

                    if (tq <= -sp.PeakNm * 0.96)
                    {
                        negPeakDeg = measAngleDeg;
                        negPeakTq = tq;
                        if (hasNegLow && (negThetaLow - measAngleDeg) > 0.12)
                            kNeg = SineStallCalibration.Clamp((negTqLow - tq) / (negThetaLow - measAngleDeg), 0.3, 200.0);
                        else if (localNegK > 0)
                            kNeg = SineStallCalibration.Clamp(localNegK, 0.3, 200.0);
                        foundNeg = true;
                        break;
                    }
                }

                double rateDegS;
                if (!hasSample || tq > -sp.PeakNm * 0.06)
                {
                    // Swiftly unwind positive peak across zero without wasting seek time
                    rateDegS = -SineStallCalibration.Clamp(Math.Max(24.0, posStrokeEst * 0.9) * speedScale, 18.0, 90.0);
                }
                else
                {
                    double remainFrac = SineStallCalibration.Clamp((sp.PeakNm + tq) / sp.PeakNm, 0.08, 1.0);
                    double targetRampNmS = sp.PeakNm * SineStallCalibration.Clamp(0.55 * remainFrac, 0.12, 0.55) * speedScale;
                    double effK = localNegK > 0.2 ? localNegK : kPos;
                    rateDegS = -SineStallCalibration.Clamp(targetRampNmS / effK, 0.5, 90.0);
                }

                cmdAngleDeg += rateDegS * dt;
                if (hasAngle)
                {
                    double maxLead = SineStallCalibration.Clamp(Math.Abs(rateDegS) * 0.28 + 1.8, 2.0, 15.0);
                    cmdAngleDeg = SineStallCalibration.Clamp(cmdAngleDeg, measAngleDeg - maxLead, measAngleDeg + maxLead);
                }

                board.Send(owner, new H723Setpoint
                {
                    Mode = H723Mode.Position,
                    AngleDegrees = cmdAngleDeg,
                    SpeedLimitRpm = SineStallCalibration.Clamp(Math.Abs(rateDegS) / 6.0 * 2.5 + 4.0, 4.0, 60.0),
                    CurrentA = maxA,
                    BrakeDirect = true,
                    BrakeDirectMv = sp.LockMv
                });
                if (hasSample)
                {
                    var dto = ModernRunJournal.ToSample(sample.Value, baseTime + elapsed, -sp.PeakNm, cmdAngleDeg - anchorDeg, stepIndex, round);
                    dto.stage = "AutoLoad";
                    journal.Publish(dto, true);
                }
                lock (gate)
                {
                    progress.LockElapsedS = elapsed;
                    progress.ElapsedS = baseTime + elapsed;
                    if (addToTotal && startingTotal >= 0) progress.TotalS = startingTotal + elapsed;
                }
            }

            if (!foundNeg)
                throw new InvalidOperationException("正弦堵转负向辨识失败，未达到目标负峰扭矩。");

            // Settle -PeakNm for 0.25 s, then glide smoothly to backlash midpoint before sine clock starts
            double negHoldStart = clock.Elapsed.TotalSeconds;
            foreach (double now in TrialScheduler.Ticks(board,clock,token))
            {
                if (now - negHoldStart >= HoldConfirmS) break;
                budget.CheckPreparation(now);
                double elapsed = now - start;
                board.Send(owner, new H723Setpoint
                {
                    Mode = H723Mode.Position,
                    AngleDegrees = cmdAngleDeg,
                    SpeedLimitRpm = 4.0,
                    CurrentA = maxA,
                    BrakeDirect = true,
                    BrakeDirectMv = sp.LockMv
                });
                var sample = board.Latest;
                if (sample.HasValue)
                {
                    double tq = sample.Value.TorqueMilliNm / 1000.0;
                    if (sample.Value.AngleAgeMs <= 250 && tq < -sp.PeakNm * 0.65)
                    {
                        negPeakDeg = sample.Value.AngleMilliDegrees / 1000.0;
                        negPeakTq = tq;
                        if (hasNegLow && (negThetaLow - negPeakDeg) > 0.12)
                            kNeg = SineStallCalibration.Clamp((negTqLow - negPeakTq) / (negThetaLow - negPeakDeg), 0.3, 200.0);
                    }
                    var dto = ModernRunJournal.ToSample(sample.Value, baseTime + elapsed, -sp.PeakNm, cmdAngleDeg - anchorDeg, stepIndex, round);
                    dto.stage = "AutoLoad";
                    journal.Publish(dto, true);
                }
                lock (gate)
                {
                    progress.LockElapsedS = elapsed;
                    progress.ElapsedS = baseTime + elapsed;
                    if (addToTotal && startingTotal >= 0) progress.TotalS = startingTotal + elapsed;
                }
            }

            double negContactDeg = negCurveRaw.Count > 0 ? negCurveRaw[0].Value + negCurveRaw[0].Key / Math.Max(0.3, kNeg) : (negPeakDeg - negPeakTq / kNeg);
            if (negContactDeg > posContactDeg)
            {
                double mid = 0.5 * (posContactDeg + negContactDeg);
                posContactDeg = negContactDeg = mid;
            }
            double centerDeg = 0.5 * (posContactDeg + negContactDeg);
            double returnStartDeg = cmdAngleDeg;
            double avgK = 0.5 * (kPos + kNeg);

            double[] posTqTable, posAngTable, negTqTable, negAngTable;
            SineStallCalibration.BuildMonotoneCurve(posCurveRaw, true, posContactDeg, posPeakTq, posPeakDeg, out posTqTable, out posAngTable);
            SineStallCalibration.BuildMonotoneCurve(negCurveRaw, false, negContactDeg, Math.Abs(negPeakTq), negPeakDeg, out negTqTable, out negAngTable);

            lock (gate)
            {
                progress.Message = string.Format("双向辨识完成（K+={0:F1} / K-={1:F1} N·m/° · 行程 +{2:F1}°/-{3:F1}°）· 回中启动正弦…",
                    kPos, kNeg, Math.Max(0, posPeakDeg - posContactDeg), Math.Max(0, negContactDeg - negPeakDeg));
            }

            double retStart = clock.Elapsed.TotalSeconds;
            double returnDist = Math.Abs(centerDeg - returnStartDeg);
            double centerGlideS = SineStallCalibration.Clamp(returnDist / 40.0, 0.55, 2.5);
            double centerSpeedRpm = SineStallCalibration.Clamp(returnDist / centerGlideS / 6.0 * 2.2 + 4.0, 6.0, 45.0);
            foreach (double now in TrialScheduler.Ticks(board,clock,token))
            {
                budget.CheckPreparation(now);
                double phaseT = now - retStart;
                if (phaseT >= centerGlideS) break;
                double u = SineStallCalibration.Clamp(phaseT / centerGlideS, 0.0, 1.0);
                cmdAngleDeg = returnStartDeg + (centerDeg - returnStartDeg) * u;
                board.Send(owner, new H723Setpoint
                {
                    Mode = H723Mode.Position,
                    AngleDegrees = cmdAngleDeg,
                    SpeedLimitRpm = centerSpeedRpm,
                    CurrentA = maxA,
                    BrakeDirect = true,
                    BrakeDirectMv = sp.LockMv
                });
                var sample = board.Latest;
                double elapsed = now - start;
                if (sample.HasValue)
                {
                    var dto = ModernRunJournal.ToSample(sample.Value, baseTime + elapsed, -sp.PeakNm * (1.0 - u), cmdAngleDeg - anchorDeg, stepIndex, round);
                    dto.stage = "AutoLoad";
                    journal.Publish(dto, true);
                }
                lock (gate)
                {
                    progress.LockElapsedS = elapsed;
                    progress.ElapsedS = baseTime + elapsed;
                    if (addToTotal && startingTotal >= 0) progress.TotalS = startingTotal + elapsed;
                }
            }

            return new SineStallCalibration
            {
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
            double maxA = Math.Max(0.2, Math.Min(Math.Min(sp.MaxCurrentA, 409.5), settings.MotorLimitMilliA / 1000.0));
            double tripNm = sp.PeakNm * 1.35 + 5.0;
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
                board.Send(owner, new H723Setpoint
                {
                    Mode = H723Mode.Position,
                    AngleDegrees = cmdAngleDeg,
                    SpeedLimitRpm = spdRpm,
                    CurrentA = maxA,
                    BrakeDirect = true,
                    BrakeDirectMv = sp.LockMv
                });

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
