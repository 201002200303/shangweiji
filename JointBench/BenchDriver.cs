using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using MotorWorkbench;

namespace JointBench
{
    internal interface IBenchDriver : IDisposable
    {
        bool Simulated { get; }
        string Firmware { get; }
        void Begin(TrialPlan plan, ApprovalProfile profile);
        void RunRound(TrialPlan plan, ApprovalProfile profile, int round, Action<TrialSample> sample, CancellationToken stop);
        void Dwell(ApprovalProfile profile, int round, Action<TrialSample> sample, CancellationToken stop);
    }

    internal interface IConnectedBench : IBenchDriver
    {
        bool Authorized { get; }
        bool SupportsBothTrials { get; }
        bool SupportsOfflineRecipe { get; }
        bool SupportsLiveStream { get; }
        string Failure { get; }
        BoardSample? Latest { get; }
        OfflineRecipeState ReadOfflineRecipe();
        OfflineRecipeState SaveOfflineRecipe(OfflineRecipe recipe);
        void RequestOfflineStop(uint observedBoot);
        BoardV2Params ReadV2Params();
        BoardV2Params ApplyV2Params(BoardV2Params parameters, bool saveToFlash);
        void ZeroTorqueSensor();
        void ClearBoardFault();
        void EmergencyStopNow();
        void SendLiveCommand(BoardLiveCommand command, bool queueTelemetry = true);
        BoardTelemetry TakeTelemetry();
    }

    internal static class TrialRunner
    {
        public static void Run(IBenchDriver board, TrialRecord record, ApprovalProfile profile, CancellationToken stop)
        {
            int round = 0;
            try
            {
                stop.ThrowIfCancellationRequested();
                profile.Validate(record.Plan);
                board.Begin(record.Plan, profile);
                for (round = 1; round <= record.Plan.Rounds; round++)
                {
                    stop.ThrowIfCancellationRequested();
                    record.Event("round_start", round);
                    board.RunRound(record.Plan, profile, round, record.Add, stop);
                    stop.ThrowIfCancellationRequested();
                    if (record.Plan.Kind == TrialKind.Endurance)
                    {
                        record.Event("dwell_start", round);
                        board.Dwell(profile, round, record.Add, stop);
                    }
                    record.Event("round_complete", round);
                    if (round == record.Plan.Rounds) break;
                }
                record.Finish("completed", round);
            }
            catch (OperationCanceledException)
            {
                record.Finish("stopped_confirmed", round);
            }
            catch (Exception error)
            {
                record.Finish("aborted: " + error.Message, round);
            }
        }
    }

    internal static class WaveQueueRunner
    {
        private const uint CalibrationRunId = 99;
        private const uint CalibrationStableSpeedMs = 300, CalibrationSpeedLossMs = 300;
        private const uint CalibrationSpinUpTimeoutMs = 12000;

        public static void RunQueue(IConnectedBench realBoard, BoardV2Params simParams, WaveQueueDocument queue,
            TrialRecord record, int simDelayMs, CancellationToken stop)
        {
            var slices = queue.Compile();
            if (slices.Count == 0) throw new InvalidOperationException("队列中没有勾选的有效波形段。");
            int currentRound = 1;
            try
            {
                if (realBoard == null)
                {
                    RunSimulatedQueue(simParams ?? new BoardV2Params(), slices, record, simDelayMs, stop, out currentRound);
                }
                else
                {
                    RunHardwareQueue(realBoard, slices, record, stop, out currentRound);
                }
                record.Finish("completed", currentRound);
            }
            catch (OperationCanceledException)
            {
                if (realBoard != null)
                {
                    try { realBoard.SendLiveCommand(new BoardLiveCommand { Mode = BoardLiveMode.Idle }); }
                    catch { }
                }
                record.Finish("stopped_confirmed", currentRound);
            }
            catch (Exception error)
            {
                if (realBoard != null)
                {
                    try { realBoard.SendLiveCommand(new BoardLiveCommand { Mode = BoardLiveMode.Idle }); }
                    catch { }
                }
                record.Finish("aborted: " + error.Message, currentRound);
            }
        }

        private static void RunSimulatedQueue(BoardV2Params prm, List<ScheduledQueueSlice> slices,
            TrialRecord record, int delayMs, CancellationToken stop, out int lastRound)
        {
            lastRound = 1;
            uint tick = 1000;
            uint runId = 1;
            const uint stepMs = 40;
            double totalS = slices[slices.Count - 1].EndTimeS;
            double actualNm = 0.0;
            double actualRpm = 0.0;
            double integrator = 0.0;
            int prevRound = 0;

            for (double t = 0.0; t <= totalS + 1e-6; t += stepMs / 1000.0)
            {
                stop.ThrowIfCancellationRequested();
                if (delayMs > 0 && stop.WaitHandle.WaitOne(delayMs)) stop.ThrowIfCancellationRequested();

                ScheduledQueueSlice slice = slices[slices.Count - 1];
                for (int i = 0; i < slices.Count; i++)
                {
                    if (t <= slices[i].EndTimeS || i == slices.Count - 1)
                    {
                        slice = slices[i];
                        break;
                    }
                }
                lastRound = slice.Round;
                if (slice.Round != prevRound)
                {
                    if (prevRound > 0) record.Event("round_complete", prevRound);
                    record.Event("round_start", slice.Round);
                    prevRound = slice.Round;
                }

                double localT = Math.Max(0.0, t - slice.StartTimeS);
                double targetNm = slice.Step.EvaluateTorqueNm(localT);
                double targetRpm = slice.Step.EffectiveSpeedRpm;
                bool rest = slice.Step.Kind == WaveKind.Rest || Math.Abs(targetRpm) < 1e-3;

                double dt = stepMs / 1000.0;
                actualRpm += (targetRpm - actualRpm) * Math.Min(1.0, dt * 8.0);
                if (!rest) actualRpm += 0.12 * Math.Sin(tick / 240.0);

                double outV = 0.0;
                if (rest || targetNm <= 0)
                {
                    integrator = 0;
                    actualNm += (0.0 - actualNm) * Math.Min(1.0, dt * 10.0);
                    outV = 0.0;
                }
                else
                {
                    double err = targetNm - actualNm;
                    integrator = Math.Max(-5.0, Math.Min(10.0, integrator + err * dt * 1.8));
                    outV = Math.Max(0.0, Math.Min(10.0, targetNm * 0.18 + err * 0.35 + integrator * 0.15));
                    double alpha = Math.Min(1.0, dt * 12.0);
                    actualNm += (targetNm - actualNm) * alpha + 0.06 * Math.Sin(tick / 310.0);
                    actualNm = Math.Max(0.0, actualNm);
                }

                record.Add(new TrialSample
                {
                    BootId = 1,
                    RunId = runId,
                    BoardTick = tick,
                    Round = slice.Round,
                    CurveMs = (uint)Math.Round(t * 1000.0),
                    Segment = slice.StepIndex,
                    Stage = rest ? "Dwell" : "RunningCurve",
                    Fault = "",
                    TargetNm = targetNm,
                    ActualNm = targetRpm < 0 ? -actualNm : actualNm,
                    TargetRpm = targetRpm,
                    ActualRpm = actualRpm,
                    MotorA = rest ? 0.0 : 0.6 + actualNm * 0.32,
                    OutCommandV = outV,
                    OutReadV = outV + 0.02,
                    BusV = 48.0,
                    BusA = rest ? 0.06 : 0.45 + actualNm * 0.08,
                    MotorC = 31.0 + slice.Round * 0.2,
                    BoardC = 35.5
                });
                tick += stepMs;
            }
            if (prevRound > 0) record.Event("round_complete", prevRound);
        }

        private static void RunHardwareQueue(IConnectedBench board, List<ScheduledQueueSlice> slices,
            TrialRecord record, CancellationToken stop, out int lastRound)
        {
            lastRound = 1;
            double totalS = slices[slices.Count - 1].EndTimeS;
            uint runId = unchecked((uint)Environment.TickCount);
            if (runId == 0) runId = 1;
            var clock = Stopwatch.StartNew();
            uint? observedTick = null;
            int prevRound = 0;
            long nextCommandMs = 0;

            try
            {
                while (true)
                {
                    stop.ThrowIfCancellationRequested();
                    if (board.Failure != null) throw new IOException(board.Failure);
                    double elapsedS = clock.Elapsed.TotalSeconds;
                    if (elapsedS > totalS) break;

                    ScheduledQueueSlice slice = slices[slices.Count - 1];
                    for (int i = 0; i < slices.Count; i++)
                    {
                        if (elapsedS <= slices[i].EndTimeS || i == slices.Count - 1)
                        {
                            slice = slices[i];
                            break;
                        }
                    }
                    lastRound = slice.Round;
                    if (slice.Round != prevRound)
                    {
                        if (prevRound > 0) record.Event("round_complete", prevRound);
                        record.Event("round_start", slice.Round);
                        prevRound = slice.Round;
                    }

                    double localT = Math.Max(0.0, elapsedS - slice.StartTimeS);
                    double targetNm = slice.Step.EvaluateTorqueNm(localT);
                    double targetRpm = slice.Step.EffectiveSpeedRpm;
                    bool rest = slice.Step.Kind == WaveKind.Rest || (Math.Abs(targetRpm) < 1e-3 && targetNm <= 1e-4);

                    long nowMs = clock.ElapsedMilliseconds;
                    if (nowMs >= nextCommandMs)
                    {
                        nextCommandMs = nowMs + 25;
                        board.SendLiveCommand(new BoardLiveCommand
                        {
                            RunId = runId,
                            Mode = rest ? BoardLiveMode.Idle : BoardLiveMode.Torque,
                            MotorMilliRpm = (int)Math.Round(targetRpm * 1000.0),
                            MotorLimitMilliA = (uint)Math.Max(100, Math.Round(slice.Step.CurrentLimitA * 1000.0)),
                            TargetTorqueMilliNm = (uint)Math.Max(0, Math.Round(targetNm * 1000.0)),
                            DirectDacMilliV = 0,
                            Flags = 0
                        });
                    }

                    var batch = board.TakeTelemetry();
                    if (batch != null)
                    {
                        foreach (var pt in batch.Samples)
                        {
                            if (observedTick.HasValue && unchecked(pt.TickMs - observedTick.Value) > int.MaxValue) continue;
                            observedTick = pt.TickMs;
                            if (pt.Stage == BoardStage.FaultLatched)
                                throw new IOException("板端故障锁存 · " + pt.Fault);
                            if (!rest && pt.Stage == BoardStage.Complete)
                                throw new OperationCanceledException("板端 K2 实体停止键已触发停机。");
                            record.Add(new TrialSample
                            {
                                BootId = batch.BootId,
                                RunId = runId,
                                BoardTick = pt.TickMs,
                                Round = slice.Round,
                                CurveMs = (uint)Math.Round(elapsedS * 1000.0),
                                Segment = slice.StepIndex,
                                Stage = rest ? "Dwell" : "RunningCurve",
                                Fault = pt.Fault == BoardFault.None ? "" : pt.Fault.ToString(),
                                TargetNm = targetNm,
                                ActualNm = pt.TorqueAgeMs < 1000 ? pt.TorqueMilliNm / 1000.0 : (double?)0.0,
                                TargetRpm = targetRpm,
                                ActualRpm = pt.MotorAgeMs < 1000 ? pt.SpeedMilliRpm / 1000.0 : (double?)0.0,
                                MotorA = pt.MotorAgeMs < 1000 ? pt.MotorCurrentMilliA / 1000.0 : (double?)0.0,
                                OutCommandV = pt.DacCommandMilliV / 1000.0,
                                OutReadV = pt.DacAgeMs <= 100 ? pt.DacMeasuredMilliV / 1000.0 : (double?)null,
                                BusV = pt.PowerAgeMs <= 200 ? pt.BusMilliV / 1000.0 : (double?)null,
                                BusA = pt.PowerAgeMs <= 200 ? pt.BusCurrentMilliA / 1000.0 : (double?)null,
                                MotorC = pt.MotorAgeMs < 1000 ? pt.MotorCentiC / 100.0 : (double?)null,
                                BoardC = pt.NtcAgeMs <= 200 ? pt.NtcCentiC / 100.0 : (double?)null
                            });
                        }
                    }
                }
                if (prevRound > 0) record.Event("round_complete", prevRound);
            }
            finally
            {
                try { board.SendLiveCommand(new BoardLiveCommand { Mode = BoardLiveMode.Idle }); }
                catch { }
            }
        }

        public static FeedforwardPoint[] RunAutoCalibration(IConnectedBench realBoard, double speedRpm, double currentA,
            ushort maxSweepMv, int pointCount, double stepHoldSeconds, Action<string, ushort, double> onProgress,
            CancellationToken stop, out ushort detectedBiasMv)
        {
            pointCount = Math.Max(3, Math.Min(BoardV2Params.MaxFeedforwardPoints, pointCount));
            maxSweepMv = Math.Max((ushort)500, Math.Min((ushort)10000, maxSweepMv));
            var rawPoints = new List<FeedforwardPoint>();
            detectedBiasMv = 0;
            uint observedTick = 0;
            uint observedTorqueTick = 0;
            ushort torqueMaxAgeMs = 0;
            BoardLiveCommand command = new BoardLiveCommand();
            CalibrationSpeedGuard speedGuard = null;
            if (realBoard != null)
            {
                var parameters = realBoard.ReadV2Params();
                if (parameters.K2StopPressed)
                    throw new OperationCanceledException("板载 K2 实体停止键已按下。");
                ushort limitMv = parameters.DacLimitMilliV == 0 ? parameters.DacRangeMilliV : parameters.DacLimitMilliV;
                if (maxSweepMv > limitMv)
                    throw new InvalidOperationException("最大扫点电压超过板端 OUT1 上限（" + limitMv + " mV）。");
                torqueMaxAgeMs = parameters.TorqueMaxAgeMs == 0 ? (ushort)300 : parameters.TorqueMaxAgeMs;
                var ready = WaitForCalibrationIdle(realBoard, null, stop);
                RequireFreshCalibrationTorque(ready, torqueMaxAgeMs);
                observedTick = ready.TickMs;
                observedTorqueTick = unchecked(ready.TickMs - ready.TorqueAgeMs);
                command = new BoardLiveCommand
                {
                    RunId = CalibrationRunId,
                    Mode = BoardLiveMode.Debug,
                    MotorMilliRpm = (int)Math.Round(speedRpm * 1000.0),
                    MotorLimitMilliA = (uint)Math.Max(100, Math.Round(currentA * 1000.0)),
                    DirectDacMilliV = 0
                };
                ushort motorMaxAgeMs = parameters.MotorMaxAgeMs == 0 ? (ushort)200 : parameters.MotorMaxAgeMs;
                speedGuard = new CalibrationSpeedGuard(command.MotorMilliRpm, observedTick,
                    Math.Min((ushort)200, motorMaxAgeMs));
            }

            bool stopped = false;
            try
            {
                if (realBoard != null)
                    RunCalibrationStage(realBoard, command, CalibrationSpinUpTimeoutMs, torqueMaxAgeMs,
                        speedGuard, ref observedTick, ref observedTorqueTick, stop);

                for (int i = 0; i < pointCount; i++)
                {
                    stop.ThrowIfCancellationRequested();
                    ushort mv = (ushort)Math.Round((i + 1) * (double)maxSweepMv / pointCount);
                    double measuredTorqueNm;
                    if (realBoard == null)
                    {
                        int waitMs = (int)Math.Max(150, stepHoldSeconds * 250);
                        if (stop.WaitHandle.WaitOne(waitMs)) stop.ThrowIfCancellationRequested();
                        double effMv = Math.Max(0.0, mv - 250.0);
                        measuredTorqueNm = Math.Round(effMv * 0.0055, 3);
                    }
                    else
                    {
                        command.DirectDacMilliV = mv;
                        measuredTorqueNm = RunCalibrationStage(realBoard, command, (uint)Math.Round(stepHoldSeconds * 1000),
                            torqueMaxAgeMs, speedGuard, ref observedTick, ref observedTorqueTick, stop);
                    }

                    uint tqMnm = (uint)Math.Round(measuredTorqueNm * 1000.0);
                    if (realBoard == null)
                    {
                        tqMnm = Math.Max(10u, tqMnm);
                        if (rawPoints.Count > 0 && tqMnm <= rawPoints[rawPoints.Count - 1].TorqueMilliNm)
                            tqMnm = rawPoints[rawPoints.Count - 1].TorqueMilliNm + 50;
                    }
                    if (detectedBiasMv == 0 && tqMnm >= 100)
                        detectedBiasMv = (ushort)Math.Max(0, mv - 150);
                    if (onProgress != null) onProgress("标定点 " + (i + 1) + "/" + pointCount, mv, tqMnm / 1000.0);
                    if (tqMnm > 0 && (rawPoints.Count == 0 || tqMnm > rawPoints[rawPoints.Count - 1].TorqueMilliNm))
                        rawPoints.Add(new FeedforwardPoint(tqMnm, mv));
                }

                stop.ThrowIfCancellationRequested();
                if (realBoard != null)
                {
                    realBoard.SendLiveCommand(new BoardLiveCommand { Mode = BoardLiveMode.Idle });
                    WaitForCalibrationIdle(realBoard, observedTick, stop);
                    stopped = true;
                    if (rawPoints.Count < 2)
                        throw new IOException("DYN-200 未测到足够的递增扭矩点，无法生成前馈表。");
                }
            }
            finally
            {
                if (realBoard != null && !stopped)
                {
                    try { realBoard.SendLiveCommand(new BoardLiveCommand { Mode = BoardLiveMode.Idle }); }
                    catch { }
                }
            }
            return rawPoints.ToArray();
        }

        private static double RunCalibrationStage(IConnectedBench board, BoardLiveCommand command, uint holdMs,
            ushort torqueMaxAgeMs, CalibrationSpeedGuard speedGuard, ref uint observedTick, ref uint observedTorqueTick,
            CancellationToken stop)
        {
            bool warmingUp = command.DirectDacMilliV == 0;
            uint stepStartedAfter = observedTick;
            uint? outputReachedAt = null;
            var clock = Stopwatch.StartNew();
            long nextCommandAt = 0, lastTelemetryAt = 0;
            double sumMilliNm = 0;
            int count = 0;
            while (clock.ElapsedMilliseconds < holdMs)
            {
                stop.ThrowIfCancellationRequested();
                if (board.Failure != null) throw new IOException(board.Failure);
                long now = clock.ElapsedMilliseconds;
                if (now - lastTelemetryAt >= BoardProtocol.HeartbeatTimeoutMs)
                    throw new IOException("自动标定期间板端遥测中断。");
                if (now >= nextCommandAt)
                {
                    board.SendLiveCommand(command);
                    nextCommandAt = now + 40;
                }

                var batch = board.TakeTelemetry();
                if (batch == null || batch.RunId != CalibrationRunId)
                {
                    stop.WaitHandle.WaitOne(5);
                    continue;
                }
                foreach (var sample in batch.Samples)
                {
                    if (!IsNewerCalibrationTick(sample.TickMs, observedTick)) continue;
                    observedTick = sample.TickMs;
                    lastTelemetryAt = clock.ElapsedMilliseconds;
                    if (sample.Stage == BoardStage.FaultLatched || sample.Fault != BoardFault.None)
                        throw new IOException("板端故障锁存 · " + sample.Fault);
                    if (sample.Stage == BoardStage.Complete)
                        throw new OperationCanceledException("板载 K2 实体停止键已触发停机。");
                    if (sample.Stage != BoardStage.DebugOpen)
                        throw new IOException("自动标定期间板端退出单步开环调试状态。");
                    RequireFreshCalibrationTorque(sample, torqueMaxAgeMs);
                    if (warmingUp && sample.DacCommandMilliV != 0)
                        throw new IOException("电机稳速阶段 OUT1 指令未归零，自动标定已中止。");
                    if (!speedGuard.Observe(sample, !warmingUp))
                    {
                        sumMilliNm = 0;
                        count = 0;
                        continue;
                    }
                    if (warmingUp) continue;

                    uint torqueTick = unchecked(sample.TickMs - sample.TorqueAgeMs);
                    if (!IsNewerCalibrationTick(torqueTick, observedTorqueTick)) continue;
                    observedTorqueTick = torqueTick;

                    if (sample.DacCommandMilliV != command.DirectDacMilliV) continue;
                    if (!outputReachedAt.HasValue) outputReachedAt = sample.TickMs;
                    uint elapsed = unchecked(torqueTick - stepStartedAfter);
                    if (elapsed < holdMs / 2 || elapsed > int.MaxValue ||
                        unchecked(torqueTick - outputReachedAt.Value) > int.MaxValue ||
                        unchecked(torqueTick - speedGuard.StableSinceTick) > int.MaxValue) continue;

                    sumMilliNm += Math.Abs((double)sample.TorqueMilliNm);
                    count++;
                }
                if (warmingUp && speedGuard.Stable) return 0;
            }
            if (warmingUp)
                throw new IOException("OUT1 保持 0 mV 时电机未能在 12 秒内达到并稳定在设定转速，自动标定已中止。");
            if (!speedGuard.Stable)
                throw new IOException("实际转速在本档结束时仍未达标，自动标定已中止。");
            if (count < 2)
                throw new IOException("OUT1 " + command.DirectDacMilliV + " mV 的稳定阶段有效 DYN-200 扭矩样本不足。");
            return sumMilliNm / count / 1000.0;
        }

        private sealed class CalibrationSpeedGuard
        {
            private readonly int targetMilliRpm;
            private readonly uint startedAfter;
            private readonly long toleranceMilliRpm;
            private readonly ushort maxAgeMs;
            private uint? lastMotorTick, inBandSince, outsideBandSince;

            public CalibrationSpeedGuard(int targetMilliRpm, uint startedAfter, ushort maxAgeMs)
            {
                if (targetMilliRpm <= 0) throw new ArgumentOutOfRangeException("targetMilliRpm", "标定需要正转转速。");
                this.targetMilliRpm = targetMilliRpm;
                this.startedAfter = startedAfter;
                this.maxAgeMs = maxAgeMs;
                long target = targetMilliRpm;
                // Use the existing 1 rpm band at 30 rpm while excluding near-zero speed at low setpoints.
                toleranceMilliRpm = Math.Min(target / 10, Math.Max(1000, target * 3 / 100));
            }

            public bool Stable { get; private set; }
            public uint StableSinceTick { get { return unchecked(inBandSince.Value + CalibrationStableSpeedMs); } }

            public bool Observe(BoardSample sample, bool underLoad)
            {
                if (sample.MotorAgeMs == BoardSample.UnknownAge || sample.MotorAgeMs > maxAgeMs)
                    throw new IOException("电机转速反馈缺失或超时，自动标定已中止。");

                uint tick = unchecked(sample.TickMs - sample.MotorAgeMs);
                if (!IsNewerCalibrationTick(tick, startedAfter)) return false;
                if (lastMotorTick.HasValue && !IsNewerCalibrationTick(tick, lastMotorTick.Value)) return Stable;
                if (lastMotorTick.HasValue && unchecked(tick - lastMotorTick.Value) > maxAgeMs)
                    throw new IOException("电机转速反馈缺失或超时，自动标定已中止。");
                lastMotorTick = tick;

                if (Math.Abs((long)sample.SpeedMilliRpm - targetMilliRpm) <= toleranceMilliRpm)
                {
                    outsideBandSince = null;
                    if (!inBandSince.HasValue) inBandSince = tick;
                    Stable = unchecked(tick - inBandSince.Value) >= CalibrationStableSpeedMs;
                }
                else
                {
                    inBandSince = null;
                    Stable = false;
                    if (!outsideBandSince.HasValue) outsideBandSince = tick;
                    if (underLoad && unchecked(tick - outsideBandSince.Value) >= CalibrationSpeedLossMs)
                        throw new IOException("实际转速偏离设定或堵转持续达到 300 ms，自动标定已中止。");
                }
                return Stable;
            }
        }

        private static BoardSample WaitForCalibrationIdle(IConnectedBench board, uint? previousTick, CancellationToken stop)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < BoardProtocol.HeartbeatTimeoutMs)
            {
                stop.ThrowIfCancellationRequested();
                if (board.Failure != null) throw new IOException(board.Failure);
                var latest = board.Latest;
                if (latest.HasValue && (!previousTick.HasValue || IsNewerCalibrationTick(latest.Value.TickMs, previousTick.Value)))
                {
                    var sample = latest.Value;
                    if (sample.Stage == BoardStage.FaultLatched || sample.Fault != BoardFault.None)
                        throw new IOException("板端故障锁存 · " + sample.Fault);
                    if (previousTick.HasValue && sample.Stage == BoardStage.Complete)
                        throw new OperationCanceledException("板载 K2 实体停止键已触发停机。");
                    if ((sample.Stage == BoardStage.Idle || (!previousTick.HasValue && sample.Stage == BoardStage.Complete)) &&
                        sample.DacCommandMilliV == 0) return sample;
                }
                stop.WaitHandle.WaitOne(15);
            }
            throw new IOException("自动标定无法确认板端待机和 OUT1 指令归零。");
        }

        private static void RequireFreshCalibrationTorque(BoardSample sample, ushort torqueMaxAgeMs)
        {
            if (sample.TorqueAgeMs == BoardSample.UnknownAge || sample.TorqueAgeMs > torqueMaxAgeMs)
                throw new IOException("DYN-200 扭矩反馈缺失或超时，自动标定已中止。");
        }

        private static bool IsNewerCalibrationTick(uint current, uint previous)
        {
            uint advance = unchecked(current - previous);
            return advance != 0 && advance <= int.MaxValue;
        }
    }

    internal sealed partial class SerialBench : IPositionBench
    {
        private const ushort MaxZeroOutMilliV = 180;
        private readonly BoardSession session;
        private uint planCounter = unchecked((uint)Environment.TickCount);
        private uint completedTick;
        private uint lastRun;
        private BoardFeatures features;

        public string Firmware { get { return features.Version; } }
        public bool Authorized { get { return features.IsV1 && features.Authorized; } }
        public bool SupportsBothTrials { get { return features.IsV1 && features.SupportsCurve; } }
        public bool SupportsOfflineRecipe { get { return features.IsV1 && features.SupportsOfflineRecipe; } }
        public bool SupportsLiveStream { get { return features.IsV1 && features.SupportsLiveStream; } }
        public bool Simulated { get { return false; } }
        public uint BootId { get { return session.Identity.BootId; } }
        public string Failure { get { return session.Failure; } }
        public BoardSample? Latest { get { return session.LatestSampleAgeMs <= 400 ? session.Latest : null; } }

        public SerialBench(string port) : this(new BoardSerialLink(port)) { }

        internal SerialBench(IBoardStreamLink link)
        {
            session = new BoardSession(link);
            try { features = session.QueryFeatures(); }
            catch { session.Dispose(); throw; }
        }

        public BoardCaps Probe()
        {
            var caps = session.QueryCaps();
            features = session.QueryFeatures();
            return caps;
        }

        public BoardV2Params ReadV2Params()
        {
            if (!SupportsLiveStream) return new BoardV2Params();
            return session.QueryParams();
        }

        public BoardV2Params ApplyV2Params(BoardV2Params parameters, bool saveToFlash)
        {
            if (!SupportsLiveStream) throw new IOException("当前固件不支持 v2 在线参数配置。");
            return session.ApplyParams(parameters, saveToFlash);
        }

        public void ZeroTorqueSensor()
        {
            if (!SupportsLiveStream) throw new IOException("当前固件不支持一键扭矩调零。");
            session.ZeroTorque();
        }

        public void ClearBoardFault()
        {
            session.ClearFault();
        }

        public void EmergencyStopNow()
        {
            try { session.SendLive(new BoardLiveCommand { Mode = BoardLiveMode.Idle }); }
            catch { }
            try { session.Control(BoardAction.EmergencyStop, session.Identity.RunId); }
            catch { }
        }

        public void SendLiveCommand(BoardLiveCommand command, bool queueTelemetry = true)
        {
            session.SendLive(command, queueTelemetry);
        }

        public BoardTelemetry TakeTelemetry()
        {
            return session.Take();
        }

        public OfflineRecipeState ReadOfflineRecipe()
        {
            if (!SupportsOfflineRecipe) throw new IOException("此固件不支持板端离线配方。");
            return session.ReadOfflineRecipe();
        }

        public OfflineRecipeState SaveOfflineRecipe(OfflineRecipe recipe)
        {
            if (ReadOfflineRecipe().Active) throw new IOException("本地离线试验正在运行。");
            var written = session.SaveOfflineRecipe(recipe);
            return written;
        }

        public void RequestOfflineStop(uint observedBoot)
        {
            var before = session.QueryCaps();
            var state = ReadOfflineRecipe();
            var current = session.QueryCaps();
            if (!state.Active || before.RunId == 0 || before.RunId != current.RunId ||
                current.BootId != observedBoot || state.BootId != observedBoot ||
                current.Fault != BoardFault.None)
                throw new IOException("脱机运行标识或状态已变化，请刷新后确认。");
            session.Control(BoardAction.Stop, current.RunId);
        }

        public void Begin(TrialPlan plan, ApprovalProfile profile)
        {
            CheckReady(Probe());
            if (SupportsOfflineRecipe && ReadOfflineRecipe().Active) throw new IOException("本地离线试验正在运行。");
            session.Configure(profile.Config(BootId));
            features = session.QueryFeatures();
            if (!Authorized || !features.Configured) throw new IOException("板端未确认运行配置。");
        }

        private void CheckReady(BoardCaps caps)
        {
            if (!SupportsBothTrials) throw new IOException("请选择支持两种首版工况的 V1 固件。");
            if (!Authorized) throw new IOException("板端档案未核验或未授权。");
            if (caps.Fault != BoardFault.None || (caps.Stage != BoardStage.Idle && caps.Stage != BoardStage.Complete))
                throw new IOException("板卡当前阶段不能运行 · " + caps.Stage + " " + caps.Fault);
        }

        public void RunRound(TrialPlan plan, ApprovalProfile profile, int round, Action<TrialSample> sample, CancellationToken stop)
        {
            CheckReady(session.QueryCaps());
            if (++planCounter == 0) ++planCounter;
            var header = profile.Step(plan, BootId, planCounter);
            bool curve = plan.Kind == TrialKind.Continuous;
            if (curve) session.PlanCurve(header, plan.Segments);
            else session.Plan(header);
            stop.ThrowIfCancellationRequested();

            uint run = 0;
            bool terminal = false;
            try
            {
                run = session.Control(BoardAction.Start, header.PlanId);
                bool requestedStop = false;
                uint? observedTick = null;
                while (true)
                {
                    if (stop.IsCancellationRequested && !requestedStop)
                    {
                        try { session.Control(BoardAction.Stop, run); }
                        catch (IOException)
                        {
                            var state = session.QueryCaps();
                            if (state.RunId != run || state.Stage != BoardStage.Complete) throw;
                        }
                        requestedStop = true;
                    }
                    var frames = session.Take();
                    if (frames == null || frames.RunId != run) continue;
                    foreach (BoardSample point in frames.Samples)
                    {
                        if (observedTick.HasValue && unchecked(point.TickMs - observedTick.Value) > int.MaxValue) continue;
                        observedTick = point.TickMs;
                        if (curve && point.Stage != BoardStage.FaultLatched && !frames.IsCurve)
                            throw new IOException("曲线运行缺少板端目标及曲线时钟。");
                        if (frames.IsCurve && point.CurveIndex != byte.MaxValue &&
                            (point.CurveIndex >= plan.Segments.Length || point.CurveMs > plan.DurationMs))
                            throw new IOException("曲线遥测段号或时间无效。");
                        sample(Convert(point, frames.IsCurve, run, round, profile, header.SpeedMilliRpm, header.TorqueMilliNm));
                        if (point.Stage == BoardStage.FaultLatched)
                        {
                            terminal = true;
                            throw new IOException("板端故障锁存 · " + point.Fault);
                        }
                        if (point.Stage == BoardStage.Complete)
                        {
                            completedTick = point.TickMs;
                            lastRun = run;
                            session.FinishRun(run);
                            run = 0;
                            stop.ThrowIfCancellationRequested();
                            return;
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                if (run != 0 && !terminal && session.Failure == null)
                {
                    try { session.Control(BoardAction.EmergencyStop, run); }
                    catch (IOException) { }
                }
                throw;
            }
            finally
            {
                if (run != 0) session.FinishRun(run);
            }
        }

        public void Dwell(ApprovalProfile profile, int round, Action<TrialSample> sample, CancellationToken stop)
        {
            var watchdog = Stopwatch.StartNew();
            uint observedTick = completedTick;
            long nextPoll = 0;
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                long elapsed = watchdog.ElapsedMilliseconds;
                if (session.Failure != null) throw new IOException(session.Failure);
                if (elapsed >= nextPoll)
                {
                    BoardCaps caps = session.QueryCaps();
                    if (caps.RunId != lastRun || caps.Stage != BoardStage.Complete || caps.Fault != BoardFault.None)
                        throw new IOException("零输出停留期间板端退出已停稳状态 · " + caps.Stage + " " + caps.Fault);
                    nextPoll = elapsed + BoardProtocol.HeartbeatMs;
                }
                var fresh = session.Latest;
                if (session.LatestSampleAgeMs > BoardProtocol.HeartbeatTimeoutMs)
                    throw new IOException("零输出停留期间板端遥测中断。");
                if (fresh.HasValue)
                {
                    BoardSample point = fresh.Value;
                    uint advance = unchecked(point.TickMs - observedTick);
                    if (advance > 0 && advance <= int.MaxValue)
                    {
                        observedTick = point.TickMs;
                        if (point.Stage != BoardStage.Complete || point.Fault != BoardFault.None || point.DacCommandMilliV != 0 ||
                            point.DacAgeMs > 50 || point.DacMeasuredMilliV > MaxZeroOutMilliV)
                            throw new IOException("零输出停留状态异常。");
                        TrialSample observation = Convert(point, false, lastRun, round, profile, 0, 0);
                        observation.Stage = "Dwell";
                        sample(observation);
                        if (unchecked(point.TickMs - completedTick) >= TrialPlan.EnduranceDwellMs) return;
                    }
                }
                if (elapsed > TrialPlan.EnduranceDwellMs + 2000)
                    throw new IOException("无法确认连续 30 秒的板端停留遥测。");
                stop.WaitHandle.WaitOne(20);
            }
        }

        private TrialSample Convert(BoardSample point, bool curve, uint run, int round, ApprovalProfile profile, int speed, uint target)
        {
            BoardConfig cfg = profile.Config(BootId);
            bool executingCurve = curve && point.CurveIndex != byte.MaxValue;
            bool spinning = point.Stage >= BoardStage.SpinUp && point.Stage <= BoardStage.Unloading;
            return new TrialSample {
                BootId = cfg.BootId, RunId = run, BoardTick = point.TickMs, Round = round,
                CurveMs = executingCurve ? (uint?)point.CurveMs : null, Segment = executingCurve ? (int?)point.CurveIndex : null,
                Stage = executingCurve ? "RunningCurve" : point.Stage.ToString(),
                Fault = point.Fault == BoardFault.None ? "" : point.Fault.ToString(),
                TargetNm = curve ? point.TargetMilliNm / 1000d : point.Stage == BoardStage.Loading ? (double?)null :
                    point.Stage == BoardStage.Holding ? target / 1000d : 0,
                TargetRpm = spinning ? speed / 1000d : 0,
                ActualNm = point.TorqueAgeMs <= cfg.TorqueMaxAgeMs ? point.TorqueMilliNm / 1000d : (double?)null,
                ActualRpm = point.MotorAgeMs <= cfg.MotorMaxAgeMs ? point.SpeedMilliRpm / 1000d : (double?)null,
                MotorA = point.MotorAgeMs <= cfg.MotorMaxAgeMs ? point.MotorCurrentMilliA / 1000d : (double?)null,
                OutCommandV = point.DacCommandMilliV / 1000d,
                OutReadV = point.DacAgeMs <= 50 ? point.DacMeasuredMilliV / 1000d : (double?)null,
                BusV = point.PowerAgeMs <= 100 ? point.BusMilliV / 1000d : (double?)null,
                BusA = point.PowerAgeMs <= 100 ? point.BusCurrentMilliA / 1000d : (double?)null,
                MotorC = point.MotorAgeMs <= cfg.MotorMaxAgeMs ? point.MotorCentiC / 100d : (double?)null,
                BoardC = point.NtcAgeMs <= 100 ? point.NtcCentiC / 100d : (double?)null
            };
        }

        public void Dispose() { session.Dispose(); }
    }

    internal sealed class SimulatedBench : IBenchDriver
    {
        private const uint StepMs = 100;
        private readonly int sampleDelay;
        private uint tick, run;
        private double speed, torque;
        public bool ForceToleranceReset, DisconnectInDwell;
        public Action<int, string, uint> AfterPoint;
        public bool Simulated { get { return true; } }
        public string Firmware { get { return "模拟板 2.0.0"; } }

        public SimulatedBench(bool accelerated) { sampleDelay = accelerated ? 0 : 17; }
        internal SimulatedBench(int sampleDelay) { this.sampleDelay = sampleDelay; }

        public void Begin(TrialPlan plan, ApprovalProfile profile)
        {
            tick = 1000; run = 0; speed = torque = 0;
        }

        public void RunRound(TrialPlan plan, ApprovalProfile profile, int round, Action<TrialSample> sample, CancellationToken stop)
        {
            run++;
            speed = plan.SpeedMilliRpm / 1000d;
            torque = plan.FirstMilliNm / 1000d;
            try
            {
                for (uint t = 0; t < 700; t += StepMs)
                    Point(round, "Stabilizing", 0, speed, null, null, t, sample, stop, t / 700d * speed, 0);
                for (uint t = 0; t < 600; t += StepMs)
                    Point(round, "Loading", t / 600d * torque, speed, null, null, t, sample, stop);
                if (plan.Kind == TrialKind.Continuous)
                {
                    for (uint t = 0; t <= plan.DurationMs; t = Math.Min(t + StepMs, plan.DurationMs))
                    {
                        int index;
                        double target = plan.Target(t, out index) / 1000d;
                        Point(round, "RunningCurve", target, speed, t, index, t, sample, stop);
                        if (t == plan.DurationMs) break;
                    }
                }
                else
                {
                    if (ForceToleranceReset && round == 1)
                    {
                        Hold(round, 1500, sample, stop);
                        Point(round, "Loading", torque, speed, null, null, 0, sample, stop, speed * 0.8, torque * 0.8);
                    }
                    Hold(round, TrialPlan.EnduranceHoldMs, sample, stop);
                }
            }
            catch (OperationCanceledException)
            {
                StopRound(round, sample, CancellationToken.None);
                throw;
            }
            StopRound(round, sample, CancellationToken.None);
            stop.ThrowIfCancellationRequested();
        }

        private void Hold(int round, uint length, Action<TrialSample> sample, CancellationToken stop)
        {
            for (uint t = 0; t < length; t += StepMs)
                Point(round, "Holding", torque, speed, null, null, t, sample, stop);
        }

        private void StopRound(int round, Action<TrialSample> sample, CancellationToken stop)
        {
            for (uint t = 0; t < 400; t += StepMs)
                Point(round, "Unloading", 0, speed, null, null, t, sample, stop, speed, torque * (1 - t / 400d));
            for (uint t = 0; t < 400; t += StepMs)
                Point(round, "Stopping", 0, 0, null, null, t, sample, stop, speed * (1 - t / 400d), 0);
            Point(round, "Complete", 0, 0, null, null, 0, sample, stop, 0, 0);
        }

        public void Dwell(ApprovalProfile profile, int round, Action<TrialSample> sample, CancellationToken stop)
        {
            for (uint t = 0; t < TrialPlan.EnduranceDwellMs; t += StepMs)
            {
                if (DisconnectInDwell && t == 2000) throw new IOException("模拟断连");
                Point(round, "Dwell", 0, 0, null, null, t, sample, stop, 0, 0);
            }
        }

        private void Point(int round, string phase, double targetNm, double targetRpm, uint? curveMs, int? segment,
            uint phaseMs, Action<TrialSample> sample, CancellationToken stop, double? rpm = null, double? nm = null)
        {
            stop.ThrowIfCancellationRequested();
            if (sampleDelay > 0 && stop.WaitHandle.WaitOne(sampleDelay)) stop.ThrowIfCancellationRequested();
            bool rotating = Math.Abs(targetRpm) > 0;
            double measured = nm ?? Math.Max(0, targetNm + 0.14 * Math.Sin(tick / 330d));
            sample(new TrialSample {
                BootId = 1, RunId = run, BoardTick = tick, Round = round, CurveMs = curveMs, Segment = segment,
                Stage = phase, TargetNm = targetNm, TargetRpm = targetRpm,
                ActualNm = rotating && targetRpm < 0 ? -measured : measured,
                ActualRpm = rpm ?? (rotating ? targetRpm + 0.24 * Math.Sin(tick / 260d) : 0),
                MotorA = rotating ? 0.55 + measured * 0.02 : 0, OutCommandV = targetNm * 0.1, OutReadV = targetNm * 0.1,
                BusV = 48, BusA = rotating ? 0.6 : 0.03, MotorC = 29 + run, BoardC = 27
            });
            tick += StepMs;
            if (AfterPoint != null) AfterPoint(round, phase, phaseMs);
        }

        public void Dispose() { }
    }
}
