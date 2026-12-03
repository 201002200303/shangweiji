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
            public int StepIndex, Round = 1;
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

        sealed class SineStallCalibration
        {
            public double StiffnessNmPerDeg;
            public double PosStiffnessNmPerDeg;
            public double NegStiffnessNmPerDeg;
            public double PosContactDeg;
            public double NegContactDeg;
            public double AnchorAngleDeg;
            public double CmdAngleDeg;
            public double TrimPosDeg;
            public double TrimNegDeg;
            public double[] PosTqTable;
            public double[] PosAngTable;
            public double[] NegTqTable;
            public double[] NegAngTable;

            public double LookupPosAngle(double torqueNm)
            {
                if (PosTqTable == null || PosTqTable.Length < 2)
                    return PosContactDeg + torqueNm / PosStiffnessNmPerDeg;
                double t = Math.Max(0.0, torqueNm);
                int n = PosTqTable.Length;
                if (t <= PosTqTable[0])
                {
                    double k0 = (PosTqTable[1] - PosTqTable[0]) / Math.Max(1e-4, PosAngTable[1] - PosAngTable[0]);
                    return PosAngTable[0] - (PosTqTable[0] - t) / Clamp(k0, 0.3, 200.0);
                }
                if (t >= PosTqTable[n - 1])
                {
                    int lo = Math.Max(0, n - 4);
                    double dt = PosTqTable[n - 1] - PosTqTable[lo];
                    double da = PosAngTable[n - 1] - PosAngTable[lo];
                    double kTop = (dt > 0.2 && da > 0.05) ? Clamp(dt / da, 0.3, 200.0) : PosStiffnessNmPerDeg;
                    return PosAngTable[n - 1] + (t - PosTqTable[n - 1]) / kTop;
                }
                int idx = Array.BinarySearch(PosTqTable, t);
                if (idx >= 0) return PosAngTable[idx];
                int hi = ~idx;
                int low = hi - 1;
                double frac = (t - PosTqTable[low]) / Math.Max(1e-6, PosTqTable[hi] - PosTqTable[low]);
                return PosAngTable[low] + frac * (PosAngTable[hi] - PosAngTable[low]);
            }

            public double LookupNegAngle(double absTorqueNm)
            {
                if (NegTqTable == null || NegTqTable.Length < 2)
                    return NegContactDeg - absTorqueNm / NegStiffnessNmPerDeg;
                double t = Math.Max(0.0, absTorqueNm);
                int n = NegTqTable.Length;
                if (t <= NegTqTable[0])
                {
                    double k0 = (NegTqTable[1] - NegTqTable[0]) / Math.Max(1e-4, NegAngTable[0] - NegAngTable[1]);
                    return NegAngTable[0] + (NegTqTable[0] - t) / Clamp(k0, 0.3, 200.0);
                }
                if (t >= NegTqTable[n - 1])
                {
                    int lo = Math.Max(0, n - 4);
                    double dt = NegTqTable[n - 1] - NegTqTable[lo];
                    double da = NegAngTable[lo] - NegAngTable[n - 1];
                    double kTop = (dt > 0.2 && da > 0.05) ? Clamp(dt / da, 0.3, 200.0) : NegStiffnessNmPerDeg;
                    return NegAngTable[n - 1] - (t - NegTqTable[n - 1]) / kTop;
                }
                int idx = Array.BinarySearch(NegTqTable, t);
                if (idx >= 0) return NegAngTable[idx];
                int hi = ~idx;
                int low = hi - 1;
                double frac = (t - NegTqTable[low]) / Math.Max(1e-6, NegTqTable[hi] - NegTqTable[low]);
                return NegAngTable[low] + frac * (NegAngTable[hi] - NegAngTable[low]);
            }
        }

        static void BuildMonotoneCurve(List<KeyValuePair<double, double>> raw, bool positiveSide,
            double contactDeg, double peakTq, double peakDeg, out double[] tqOut, out double[] angOut)
        {
            var tqs = new List<double>();
            var angs = new List<double>();
            tqs.Add(0.0);
            angs.Add(contactDeg);
            if (raw != null && raw.Count > 0)
            {
                double lastT = 0.0;
                double lastA = contactDeg;
                for (int i = 0; i < raw.Count; i++)
                {
                    double t = raw[i].Key;
                    double a = raw[i].Value;
                    if (t <= lastT + 1e-4) continue;
                    if (positiveSide)
                    {
                        if (a < lastA) a = lastA;
                    }
                    else
                    {
                        if (a > lastA) a = lastA;
                    }
                    tqs.Add(t);
                    angs.Add(a);
                    lastT = t;
                    lastA = a;
                }
            }
            if (peakTq > tqs[tqs.Count - 1] + 1e-4)
            {
                double a = peakDeg;
                if (positiveSide && a < angs[angs.Count - 1]) a = angs[angs.Count - 1];
                if (!positiveSide && a > angs[angs.Count - 1]) a = angs[angs.Count - 1];
                tqs.Add(peakTq);
                angs.Add(a);
            }
            else if (tqs.Count > 1)
            {
                tqs[tqs.Count - 1] = Math.Max(peakTq, tqs[tqs.Count - 2] + 1e-3);
                angs[angs.Count - 1] = peakDeg;
            }
            tqOut = tqs.ToArray();
            angOut = angs.ToArray();
        }

        static double Clamp(double value, double min, double max)
        {
            return value < min ? min : (value > max ? max : value);
        }

        public string Execute(BoardActivityCoordinator.Lease lease, H723Connection board)
        {
            var settings = board.ReadParams();
            if (plan.HasAutoLoad && settings.DacSlewMilliVPerS != 0 && new Version(board.Features.Version) < new Version(2, 4, 3))
                throw new InvalidOperationException("配置了 OUT1 斜率限制的自动定载需要 H723 v2.4.3 或更新固件。");
            plan.ValidateBoard(board, settings);
            uint owner = lease.BeginRun(board);
            var token = lease.Token;
            var clock = Stopwatch.StartNew();
            int maxTorqueAgeMs = Math.Min(300, Math.Max(60, settings.DynPollMs * 2));
            int stepIndex = 0;
            double baseTime = 0;

            for (int globalRound = 1; plan.HasGlobalRound(globalRound, clock.Elapsed.TotalSeconds); globalRound++)
            {
                foreach (var group in plan.Groups)
                {
                    if (!plan.HasGlobalRound(globalRound, clock.Elapsed.TotalSeconds)) break;
                    double groupStart = clock.Elapsed.TotalSeconds;
                    double? lastLockedTarget = null;
                    ushort lockedMv = 0;
                    double? lastSineStallPeakNm = null;
                    ushort lastSineStallLockMv = 0;
                    SineStallCalibration sineStallCal = null;
                    for (int round = 1; group.HasRound(round, clock.Elapsed.TotalSeconds - groupStart) &&
                                        plan.HasGlobalRound(globalRound, clock.Elapsed.TotalSeconds); round++)
                    {
                        foreach (var step in group.Steps)
                        {
                            token.ThrowIfCancellationRequested();
                            double duration = Math.Min(
                                group.StepDuration(step, clock.Elapsed.TotalSeconds - groupStart),
                                plan.RemainingGlobalS(clock.Elapsed.TotalSeconds));
                            if (duration <= TrialGroupPlan.MinimumRemainingS) break;
                            lock (gate)
                            {
                                progress.StepIndex = stepIndex;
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
                                    sineStallCal = AcquireSineStallStiffness(board, owner, sineStall, settings,
                                        clock, start, baseTime,
                                        group.RepeatPolicy != TrialRepeatPolicy.Duration && plan.GlobalRepeatPolicy != TrialRepeatPolicy.Duration,
                                        stepIndex, round, token);
                                    baseTime += clock.Elapsed.TotalSeconds - start;
                                    duration = Math.Min(
                                        group.StepDuration(step, clock.Elapsed.TotalSeconds - groupStart),
                                        plan.RemainingGlobalS(clock.Elapsed.TotalSeconds));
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
                                ExecuteSineStallStep(board, owner, sineStall, sineStallCal, settings, duration,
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
                                double capRem = Math.Min(group.RemainingDurationS(start - groupStart), plan.RemainingGlobalS(start)) - .005;
                                double timeout = Math.Min(load.TimeoutS, capRem);
                                if (timeout < .8)
                                    throw new InvalidOperationException("组合或全局剩余时长不足以完成自动定载，请增加运行时长。");
                                lockedMv = Seek(board, owner, load, settings, clock, start, baseTime, timeout, maxTorqueAgeMs,
                                    group.RepeatPolicy != TrialRepeatPolicy.Duration && plan.GlobalRepeatPolicy != TrialRepeatPolicy.Duration,
                                    stepIndex, round, token);
                                baseTime += clock.Elapsed.TotalSeconds - start;
                                duration = Math.Min(
                                    group.StepDuration(step, clock.Elapsed.TotalSeconds - groupStart),
                                    plan.RemainingGlobalS(clock.Elapsed.TotalSeconds));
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
            return BrakeCalibrationRunner.AcquireLoad(board, owner, load, current, clock, start, baseTime, timeout,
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

        static double ReadInitialAngleDeg(H723Connection board)
        {
            var latest = board.Latest;
            if (latest.HasValue && latest.Value.AngleAgeMs <= 250)
                return latest.Value.AngleMilliDegrees / 1000.0;
            return board.ReadAngleMilliDegrees() / 1000.0;
        }

        SineStallCalibration AcquireSineStallStiffness(H723Connection board, uint owner, TrialSineStallPlan sp, BoardV2Params settings,
            Stopwatch clock, double start, double baseTime, bool addToTotal, int stepIndex, int round, CancellationToken token)
        {
            double startingTotal;
            double maxA = Math.Max(0.2, Math.Min(Math.Min(sp.MaxCurrentA, 409.5), settings.MotorLimitMilliA / 1000.0));
            const double PreLockS = 0.60;
            const double HoldConfirmS = 0.25;
            double speedScale = Clamp(sp.RampAps / 1.5, 0.5, 4.0);
            double sampleStepNm = Math.Max(0.15, sp.PeakNm * 0.015);
            double progressStepNm = Math.Max(0.4, sp.PeakNm * 0.008);

            double anchorDeg = ReadInitialAngleDeg(board);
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
            while (true)
            {
                token.ThrowIfCancellationRequested();
                double elapsed = clock.Elapsed.TotalSeconds - start;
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
                token.WaitHandle.WaitOne(board.PeriodMs);
            }

            // Phase 2: Positive flank nonlinear curve & tooth-wall calibration (+PeakNm, no timeout, adaptive unrestricted speed)
            double seekStart = clock.Elapsed.TotalSeconds;
            double lastLoopT = seekStart;
            double maxObservedNm = 0;
            double posBestAngleDeg = anchorDeg;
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

            while (true)
            {
                token.ThrowIfCancellationRequested();
                double now = clock.Elapsed.TotalSeconds;
                double dt = Clamp(now - lastLoopT, 0.002, 0.05);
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
                        posBestAngleDeg = measAngleDeg;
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

                    // True brake-slip protection: only trips if torque stops climbing for >60 deg of continuous rotation or >360 deg total twist
                    if ((measAngleDeg - posBestAngleDeg > 60.0 && maxObservedNm < sp.PeakNm * 0.90) ||
                        (measAngleDeg - anchorDeg > 360.0 && maxObservedNm < sp.PeakNm * 0.90))
                        throw new InvalidOperationException(string.Format(
                            "正弦堵转正向寻峰中止：电机已持续转过 {0:F1}° 且扭矩停滞（最高仅 {1:F2} N·m，目标 +{2:F1} N·m），制动器疑似打滑，请提高抱死电压。",
                            measAngleDeg - anchorDeg, maxObservedNm, sp.PeakNm));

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
                            double slope = Clamp((tq - posSlopeRefTq) / (measAngleDeg - posSlopeRefAng), 0.3, 200.0);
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
                            kPos = Clamp((tq - posTqLow) / (measAngleDeg - posThetaLow), 0.3, 200.0);
                        else if (localPosK > 0)
                            kPos = Clamp(localPosK, 0.3, 200.0);
                        foundPos = true;
                        break;
                    }
                }

                double rateDegS;
                if (!hasSample || tq < sp.PeakNm * 0.06)
                {
                    rateDegS = Clamp(18.0 * speedScale, 12.0, 90.0);
                }
                else
                {
                    double remainFrac = Clamp((sp.PeakNm - tq) / sp.PeakNm, 0.08, 1.0);
                    double targetRampNmS = sp.PeakNm * Clamp(0.55 * remainFrac, 0.12, 0.55) * speedScale;
                    double effK = localPosK > 0.2 ? localPosK : Math.Max(1.0, sp.PeakNm / 25.0);
                    rateDegS = Clamp(targetRampNmS / effK, 0.5, 90.0);
                }

                cmdAngleDeg += rateDegS * dt;
                if (hasAngle)
                {
                    double maxLead = Clamp(rateDegS * 0.28 + 1.8, 2.0, 15.0);
                    cmdAngleDeg = Clamp(cmdAngleDeg, measAngleDeg - maxLead, measAngleDeg + maxLead);
                }

                board.Send(owner, new H723Setpoint
                {
                    Mode = H723Mode.Position,
                    AngleDegrees = cmdAngleDeg,
                    SpeedLimitRpm = Clamp(rateDegS / 6.0 * 2.5 + 4.0, 4.0, 60.0),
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
                token.WaitHandle.WaitOne(board.PeriodMs);
            }

            if (!foundPos)
                throw new InvalidOperationException("正弦堵转正向辨识失败，未达到目标峰值扭矩。");

            // Settle +PeakNm for 0.25 s to capture exact static posPeakDeg & posPeakTq
            double posHoldStart = clock.Elapsed.TotalSeconds;
            while (clock.Elapsed.TotalSeconds - posHoldStart < HoldConfirmS)
            {
                token.ThrowIfCancellationRequested();
                double elapsed = clock.Elapsed.TotalSeconds - start;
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
                            kPos = Clamp((posPeakTq - posTqLow) / (posPeakDeg - posThetaLow), 0.3, 200.0);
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
                token.WaitHandle.WaitOne(board.PeriodMs);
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
            double negBestAngleDeg = posPeakDeg;
            double negZeroCrossAngleDeg = anchorDeg;
            bool crossedZeroNeg = false;
            double negSatStart = -1;
            double lastNegTableTq = 0;
            var negCurveRaw = new List<KeyValuePair<double, double>>();
            bool foundNeg = false;
            double posStrokeEst = Math.Max(5.0, posPeakDeg - anchorDeg);

            while (true)
            {
                token.ThrowIfCancellationRequested();
                double now = clock.Elapsed.TotalSeconds;
                double dt = Clamp(now - lastLoopT, 0.002, 0.05);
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
                        negZeroCrossAngleDeg = measAngleDeg;
                        negBestAngleDeg = measAngleDeg;
                    }
                    if (tq < minObservedNm - progressStepNm)
                    {
                        minObservedNm = tq;
                        negBestAngleDeg = measAngleDeg;
                        negSatStart = -1;
                    }
                    else if (tq < minObservedNm)
                    {
                        minObservedNm = tq;
                    }

                    if (Math.Abs(tq) > tripNm)
                        throw new InvalidOperationException(string.Format("正弦堵转负向辨识超矩保护（实测 {0:F2} N·m > 阈值 {1:F1} N·m），已立即停机。", tq, tripNm));

                    if (crossedZeroNeg &&
                        ((negBestAngleDeg - measAngleDeg > 60.0 && Math.Abs(minObservedNm) < sp.PeakNm * 0.90) ||
                         (negZeroCrossAngleDeg - measAngleDeg > 360.0 && Math.Abs(minObservedNm) < sp.PeakNm * 0.90)))
                        throw new InvalidOperationException(string.Format(
                            "正弦堵转负向寻峰中止：过零后反转已持续 {0:F1}° 且扭矩停滞（最低仅 {1:F2} N·m，目标 -{2:F1} N·m），制动器疑似打滑，请提高抱死电压。",
                            negZeroCrossAngleDeg - measAngleDeg, minObservedNm, sp.PeakNm));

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
                            double slope = Clamp((absTq - negSlopeRefTq) / (negSlopeRefAng - measAngleDeg), 0.3, 200.0);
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
                            kNeg = Clamp((negTqLow - tq) / (negThetaLow - measAngleDeg), 0.3, 200.0);
                        else if (localNegK > 0)
                            kNeg = Clamp(localNegK, 0.3, 200.0);
                        foundNeg = true;
                        break;
                    }
                }

                double rateDegS;
                if (!hasSample || tq > -sp.PeakNm * 0.06)
                {
                    // Swiftly unwind positive peak across zero without wasting seek time
                    rateDegS = -Clamp(Math.Max(24.0, posStrokeEst * 0.9) * speedScale, 18.0, 90.0);
                }
                else
                {
                    double remainFrac = Clamp((sp.PeakNm + tq) / sp.PeakNm, 0.08, 1.0);
                    double targetRampNmS = sp.PeakNm * Clamp(0.55 * remainFrac, 0.12, 0.55) * speedScale;
                    double effK = localNegK > 0.2 ? localNegK : kPos;
                    rateDegS = -Clamp(targetRampNmS / effK, 0.5, 90.0);
                }

                cmdAngleDeg += rateDegS * dt;
                if (hasAngle)
                {
                    double maxLead = Clamp(Math.Abs(rateDegS) * 0.28 + 1.8, 2.0, 15.0);
                    cmdAngleDeg = Clamp(cmdAngleDeg, measAngleDeg - maxLead, measAngleDeg + maxLead);
                }

                board.Send(owner, new H723Setpoint
                {
                    Mode = H723Mode.Position,
                    AngleDegrees = cmdAngleDeg,
                    SpeedLimitRpm = Clamp(Math.Abs(rateDegS) / 6.0 * 2.5 + 4.0, 4.0, 60.0),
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
                token.WaitHandle.WaitOne(board.PeriodMs);
            }

            if (!foundNeg)
                throw new InvalidOperationException("正弦堵转负向辨识失败，未达到目标负峰扭矩。");

            // Settle -PeakNm for 0.25 s, then glide smoothly to backlash midpoint before sine clock starts
            double negHoldStart = clock.Elapsed.TotalSeconds;
            while (clock.Elapsed.TotalSeconds - negHoldStart < HoldConfirmS)
            {
                token.ThrowIfCancellationRequested();
                double elapsed = clock.Elapsed.TotalSeconds - start;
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
                            kNeg = Clamp((negTqLow - negPeakTq) / (negThetaLow - negPeakDeg), 0.3, 200.0);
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
                token.WaitHandle.WaitOne(board.PeriodMs);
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
            BuildMonotoneCurve(posCurveRaw, true, posContactDeg, posPeakTq, posPeakDeg, out posTqTable, out posAngTable);
            BuildMonotoneCurve(negCurveRaw, false, negContactDeg, Math.Abs(negPeakTq), negPeakDeg, out negTqTable, out negAngTable);

            lock (gate)
            {
                progress.Message = string.Format("双向辨识完成（K+={0:F1} / K-={1:F1} N·m/° · 行程 +{2:F1}°/-{3:F1}°）· 回中启动正弦…",
                    kPos, kNeg, Math.Max(0, posPeakDeg - posContactDeg), Math.Max(0, negContactDeg - negPeakDeg));
            }

            double retStart = clock.Elapsed.TotalSeconds;
            double returnDist = Math.Abs(centerDeg - returnStartDeg);
            double centerGlideS = Clamp(returnDist / 40.0, 0.55, 2.5);
            double centerSpeedRpm = Clamp(returnDist / centerGlideS / 6.0 * 2.2 + 4.0, 6.0, 45.0);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                double now = clock.Elapsed.TotalSeconds;
                double phaseT = now - retStart;
                if (phaseT >= centerGlideS) break;
                double u = Clamp(phaseT / centerGlideS, 0.0, 1.0);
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
                token.WaitHandle.WaitOne(board.PeriodMs);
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

        void ExecuteSineStallStep(H723Connection board, uint owner, TrialSineStallPlan sp, SineStallCalibration cal,
            BoardV2Params settings, double duration, Stopwatch clock, double baseTime, int stepIndex, int round, CancellationToken token)
        {
            double start = clock.Elapsed.TotalSeconds;
            double lastLoopT = start;
            double maxA = Math.Max(0.2, Math.Min(Math.Min(sp.MaxCurrentA, 409.5), settings.MotorLimitMilliA / 1000.0));
            double kPos = Clamp(cal.PosStiffnessNmPerDeg, 0.3, 200.0);
            double kNeg = Clamp(cal.NegStiffnessNmPerDeg, 0.3, 200.0);
            double posContact = cal.PosContactDeg;
            double negContact = cal.NegContactDeg;
            double trimPos = cal.TrimPosDeg;
            double trimNeg = cal.TrimNegDeg;
            double backlashDeg = Math.Max(0.0, posContact - negContact);
            double omega = 2.0 * Math.PI / sp.PeriodS;
            // Lead ENCOS internal position-servo lag (~160 ms) for zero phase lag from 0.1 Hz up to 0.5+ Hz!
            double servoLeadS = Math.Min(0.16, sp.PeriodS * 0.10);
            double sensorDelayS = Math.Min(0.11, sp.PeriodS * 0.08);
            double blendW = sp.PeakNm * 0.06;
            double tripNm = sp.PeakNm * 1.35 + 5.0;
            double cmdAngleDeg = cal.CmdAngleDeg;

            double posStrokeDeg = Math.Max(0.5, cal.LookupPosAngle(sp.PeakNm) - posContact);
            double negStrokeDeg = Math.Max(0.5, negContact - cal.LookupNegAngle(sp.PeakNm));
            double maxTravelDeg = Math.Max(posStrokeDeg, negStrokeDeg);
            double maxTrimDeg = Math.Max(5.0, maxTravelDeg * 0.25);

            double flankPeakDegS = maxTravelDeg * omega;
            double flankSpeedRpm = Clamp(flankPeakDegS / 6.0 * 2.5 + 4.0, 6.0, 80.0);
            double backlashSpeedRpm = Clamp(Math.Max(flankSpeedRpm, (backlashDeg / Math.Max(0.10, sp.PeriodS * 0.08)) / 6.0 * 1.6 + 4.0), 12.0, 90.0);

            while (true)
            {
                token.ThrowIfCancellationRequested();
                double now = clock.Elapsed.TotalSeconds;
                double elapsed = now - start;
                if (elapsed >= duration) break;
                double dt = Clamp(now - lastLoopT, 0.002, 0.05);
                lastLoopT = now;

                double targetNm = sp.PeakNm * Math.Sin(omega * elapsed);
                double leadTargetNm = sp.PeakNm * Math.Sin(omega * (elapsed + servoLeadS));

                var sample = board.Latest;
                double tq = sample.HasValue ? sample.Value.TorqueMilliNm / 1000.0 : targetNm;

                if (sample.HasValue)
                {
                    if (Math.Abs(tq) > tripNm)
                        throw new InvalidOperationException(string.Format("正弦堵转运行超矩保护（实测 {0:F2} N·m > 阈值 {1:F1} N·m），已立即停机。", tq, tripNm));
                    if (sp.LockMv > 0 && sample.Value.DacCommandMilliV == 0)
                        throw new InvalidOperationException("正弦堵转期间 OUT1 抱死电压意外归零，已停止试验。");
                }

                // Gentle peak-crown closed-loop trim (updated only near peak >=70% where dtau/dt~0 -> exact +-PeakNm without mid-slope bias!)
                if (sample.HasValue && elapsed > 0.25)
                {
                    double refAligned = sp.PeakNm * Math.Sin(omega * Math.Max(0.0, elapsed - sensorDelayS));
                    double err = refAligned - tq;
                    if (refAligned >= sp.PeakNm * 0.70 && tq > sp.PeakNm * 0.30)
                        trimPos = Clamp(trimPos + (1.2 / kPos) * err * dt, -maxTrimDeg, maxTrimDeg);
                    else if (refAligned <= -sp.PeakNm * 0.70 && tq < -sp.PeakNm * 0.30)
                        trimNeg = Clamp(trimNeg + (1.2 / kNeg) * err * dt, -maxTrimDeg, maxTrimDeg);
                }

                // Exact dual-flank nonlinear physical angle map + smooth backlash bridge
                if (leadTargetNm >= blendW)
                {
                    cmdAngleDeg = cal.LookupPosAngle(leadTargetNm) + trimPos;
                }
                else if (leadTargetNm <= -blendW)
                {
                    cmdAngleDeg = cal.LookupNegAngle(-leadTargetNm) + trimNeg;
                }
                else
                {
                    double u = (leadTargetNm + blendW) / (2.0 * blendW); // 0..1
                    double thLo = cal.LookupNegAngle(blendW) + trimNeg;
                    double thHi = cal.LookupPosAngle(blendW) + trimPos;
                    cmdAngleDeg = thLo + u * (thHi - thLo);
                }

                double spdRpm = Math.Abs(leadTargetNm) < sp.PeakNm * 0.20 ? backlashSpeedRpm : flankSpeedRpm;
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
                token.WaitHandle.WaitOne(board.PeriodMs);
            }

            cal.CmdAngleDeg = cmdAngleDeg;
            cal.TrimPosDeg = trimPos;
            cal.TrimNegDeg = trimNeg;
        }

        void ExecuteStep(H723Connection board, uint owner, TrialStepPlan step, double duration, ushort lockedMv,
            bool awaitingLock, uint slewPerS, Stopwatch clock, double baseTime, int stepIndex, int round, CancellationToken token)
        {
            double start = clock.Elapsed.TotalSeconds;
            var baseline = board.Latest;
            uint? lastTick = baseline.HasValue ? baseline.Value.TickMs : (uint?)null;
            double? positionAnchorDeg = step.MotorMode == H723Mode.Position ? ReadInitialAngleDeg(board) : (double?)null;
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
